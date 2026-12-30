using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using GenOnlineService.Contracts;

namespace GenOnlineService;

// Capabilities belong to a connection, not to the user across reconnects.
internal static class MatchRefereeCapabilities
{
    private sealed class Capability { internal int Version; internal byte[]? Key; }
    private static readonly ConditionalWeakTable<RealtimeConnection, Capability> s_versions = new();

    internal static void Set(RealtimeConnection connection, int version) =>
        Volatile.Write(ref s_versions.GetValue(connection, static _ => new Capability()).Version, version);

    internal static int VersionOf(RealtimeConnection connection) =>
        s_versions.TryGetValue(connection, out Capability? value) ? Volatile.Read(ref value.Version) : 0;

    internal static void SetKey(RealtimeConnection connection, byte[]? key) =>
        Volatile.Write(ref s_versions.GetValue(connection, static _ => new Capability()).Key, key);

    internal static byte[]? KeyOf(RealtimeConnection connection) =>
        s_versions.TryGetValue(connection, out Capability? value) ? Volatile.Read(ref value.Key) : null;

    // A key of the wrong length or encoding counts as no key.
    internal static byte[]? ParseKey(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        byte[] key = new byte[MatchFrameProof.PublicKeySize];
        return Convert.TryFromBase64String(text, key, out int written) && written == key.Length ? key : null;
    }
}

internal sealed record MatchRefereeNotice(UserSession Session, MatchRefereeEvent Event);
internal sealed record MatchRefereeDelivery(IReadOnlyList<MatchRefereeNotice> Notices);

public partial class Lobby
{
    internal static HashSet<long> BridgeCapableUsers(IEnumerable<long> users, IReadOnlyDictionary<long, int> versions) =>
        users.Where(id => versions.TryGetValue(id, out int version) && version >= 2).ToHashSet();

    internal static bool SuppressBridgeSignallingRequest(int bridgeAttempt, int? failedAttempt, int step) =>
        bridgeAttempt != 0 && failedAttempt != null && step == ConnectionOrder.RelayStep;

    private MatchRefereeBoard? m_matchReferee;
    // Every match start and restore bases the counters on Clock.
    private MatchBridgeTable m_matchBridges = new();
    // Stored state of a restored match, taken over by the first referee use under this copy's clock.
    private MatchRefereeLive? m_restoredReferee;
    private readonly Dictionary<(long Low, long High), MatchBridgeRelay> m_bridgeRelays = new();
    private long m_refereeMatchId;
    private long m_refereeStartTimestamp;
    private DateTimeOffset m_refereeEpoch;
    private readonly Dictionary<long, int> m_refereeVersions = new();
    // Match public keys fixed at the start, a player without one has no bridge evidence.
    private readonly Dictionary<long, byte[]> m_refereeKeys = new();
    // Game slots of the roster at the start, a player keeps its slot when the lobby drops its seat.
    private readonly Dictionary<long, int> m_refereeSlots = new();
    // The lobby can drop a seat while its player still participates in the running match.
    private readonly HashSet<long> m_refereeRoster = new();
    // The missing version warning is logged once per match.
    private bool m_refereeVersionLogged;

    internal Task<IReadOnlyDictionary<string, string>> InitializeMatchRefereeAsync() => RunExclusiveAsync(() =>
    {
        EnsureMatchRefereeLocked();
        return Task.FromResult(MatchKeysLocked());
    });

    private IReadOnlyDictionary<string, string> MatchKeysLocked() =>
        m_refereeKeys.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => Convert.ToBase64String(entry.Value));

    // After the start only the key taken at the start is accepted again, on a reconnect of the same match.
    internal bool AcceptsMatchKey(long user, byte[] key)
    {
        LobbyStartData? start = m_StartData;
        if (start == null || (State != ELobbyState.INGAME && State != ELobbyState.COMPLETE)) return true;
        return start.MatchKeys != null && start.MatchKeys.TryGetValue(Id(user), out string? known) && known == Convert.ToBase64String(key);
    }

    private void TakeMatchKeysLocked(long matchId, IReadOnlyDictionary<string, string>? stored = null)
    {
        m_refereeKeys.Clear();
        // Keys of a started match come from the stored state or its start data, never again from the connections.
        stored ??= m_StartData is LobbyStartData start && start.MatchId == matchId ? start.MatchKeys ?? new Dictionary<string, string>() : null;
        if (stored != null)
        {
            foreach ((string user, string key) in stored)
                if (MatchRefereeCapabilities.ParseKey(key) is byte[] bytes && m_refereeRoster.Contains(ParseID(user))) m_refereeKeys[ParseID(user)] = bytes;
            return;
        }
        foreach (LobbyMember member in Members.Where(member => m_refereeRoster.Contains(member.UserID)))
        {
            if (member.GetSession().TryGetTarget(out UserSession? session) && session != null
                && (m_sessions.GetWebSocketForSession(session) ?? session.PeerTransportsConnection as RealtimeConnection) is RealtimeConnection connection
                && MatchRefereeCapabilities.KeyOf(connection) is byte[] key)
                m_refereeKeys[member.UserID] = key;
        }
    }

    private void EnsureMatchRefereeLocked()
    {
        long matchId = (long)MatchID;
        if (m_matchReferee != null && m_refereeMatchId == matchId) return;

        MatchRefereeLive? restored = m_restoredReferee;
        m_restoredReferee = null;
        m_refereeStartTimestamp = Clock.GetTimestamp();
        m_refereeEpoch = Clock.GetUtcNow();
        MarkLiveDirty();
        if (restored != null && restored.MatchId == matchId)
        {
            RestoreMatchRefereeLocked(restored);
            return;
        }

        ClearMatchBridgesLocked();
        m_matchBridges = MatchBridgeTable.StartingAt(Clock.GetUtcNow(), m_matchBridges.Revision, m_matchBridges.NextAttempt);
        m_refereeMatchId = matchId;
        m_refereeVersionLogged = false;
        m_matchReferee = new MatchRefereeBoard(System.Security.Cryptography.RandomNumberGenerator.GetInt32(Int32.MaxValue));
        m_refereeVersions.Clear();
        m_refereeRoster.Clear();
        // Observers never witness or lose a removal.
        m_refereeRoster.UnionWith(Members.Where(member => member.IsHuman() && member.Side != ClientFeatures.ObserverSide)
            .Select(member => member.UserID));
        m_refereeSlots.Clear();
        foreach (LobbyMember member in Members.Where(member => m_refereeRoster.Contains(member.UserID))) m_refereeSlots[member.UserID] = member.SlotIndex;
        TakeMatchKeysLocked(matchId);
        RefreshRefereeVersionsLocked();
    }

    private void RestoreMatchRefereeLocked(MatchRefereeLive live)
    {
        m_refereeMatchId = live.MatchId;
        m_refereeVersionLogged = false;
        m_refereeRoster.Clear();
        m_refereeRoster.UnionWith(live.Roster);
        m_refereeVersions.Clear();
        foreach ((string user, int version) in live.Versions) m_refereeVersions[ParseID(user)] = version;
        m_refereeSlots.Clear();
        foreach ((string user, int slot) in live.Slots ?? new Dictionary<string, int>()) m_refereeSlots[ParseID(user)] = slot;
        foreach (LobbyMember member in Members.Where(member => m_refereeRoster.Contains(member.UserID))) m_refereeSlots.TryAdd(member.UserID, member.SlotIndex);
        TakeMatchKeysLocked(live.MatchId, live.Keys ?? (m_StartData?.MatchId == live.MatchId ? null : new Dictionary<string, string>()));
        m_matchReferee = MatchRefereeBoard.Restore(live.Seed, live.Removed,
            live.Timers.Select(timer => new MatchRefereeBoard.LossInterval(timer.A, timer.B, DateTimeOffset.FromUnixTimeMilliseconds(timer.SinceMs),
                DateTimeOffset.FromUnixTimeMilliseconds(timer.UntilMs), timer.Open)), RefereeNow,
            live.Verified.Select(frame => (frame.From, frame.To, frame.Frame)), live.Board);
        foreach (MatchBridgeRelay relay in m_bridgeRelays.Values) relay.Close();
        m_bridgeRelays.Clear();
        m_matchBridges = MatchBridgeTable.StartingAt(Clock.GetUtcNow(), live.Revision, live.NextAttempt);
        foreach (MatchBridgeLive bridge in live.Bridges)
        {
            m_matchBridges.Restore(bridge.Low, bridge.High, bridge.Attempt);
            m_bridgeRelays[PairKey(bridge.Low, bridge.High)] = new MatchBridgeRelay();
        }
        RefreshRefereeVersionsLocked();
    }

    private MatchRefereeLive? CaptureRefereeLocked() => m_matchReferee is not MatchRefereeBoard board ? m_restoredReferee : new MatchRefereeLive
    {
        MatchId = m_refereeMatchId,
        Seed = board.Seed,
        Roster = m_refereeRoster.Order().ToList(),
        Versions = m_refereeVersions.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
        Keys = MatchKeysLocked().ToDictionary(),
        Slots = m_refereeSlots.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
        Verified = board.VerifiedFrames.Select(frame => new VerifiedFrameLive { From = frame.From, To = frame.To, Frame = frame.Frame }).ToList(),
        Removed = board.Removed.ToList(),
        Timers = board.Timers.Select(timer => new RefereeTimerLive
        {
            A = timer.A, B = timer.B, SinceMs = timer.Start.ToUnixTimeMilliseconds(), UntilMs = timer.End.ToUnixTimeMilliseconds(), Open = timer.Open
        }).ToList(),
        Bridges = m_matchBridges.Open.Select(bridge => new MatchBridgeLive { Low = bridge.Low, High = bridge.High, Attempt = bridge.Attempt }).ToList(),
        NextAttempt = m_matchBridges.NextAttempt,
        Revision = m_matchBridges.Revision,
        Board = board.Capture()
    };

    private DateTimeOffset RefereeNow => m_refereeEpoch + Clock.GetElapsedTime(m_refereeStartTimestamp);

    // A later lower or missing version never takes back what a player advertised in this match.
    private void RefreshRefereeVersionsLocked()
    {
        foreach (LobbyMember member in Members.Where(member => member.IsHuman() && m_refereeRoster.Contains(member.UserID)))
        {
            if (!member.GetSession().TryGetTarget(out UserSession? session) || session == null) continue;
            RealtimeConnection? connection = m_sessions.GetWebSocketForSession(session);
            // Preserve a disconnected member's last advertised capability for this match.
            connection ??= session.PeerTransportsConnection as RealtimeConnection;
            if (connection != null && (!m_refereeVersions.TryGetValue(member.UserID, out int known) || MatchRefereeCapabilities.VersionOf(connection) > known))
            {
                m_refereeVersions[member.UserID] = MatchRefereeCapabilities.VersionOf(connection);
                MarkLiveDirty();
            }
        }
    }

    // A player who left on its own is out at once, the order lets the acting referee remove it at a shared frame even when its client stays in the lockstep.
    internal void NoteRefereeLeaverLocked(long user)
    {
        if (State != ELobbyState.INGAME) return;
        EnsureMatchRefereeLocked();
        if (!m_refereeRoster.Contains(user) || !m_matchReferee!.Leave(user)) return;
        MarkLiveDirty();
        s_log.LogInformation("Match {MatchId} referee removed {UserId} who left the lobby", m_refereeMatchId, user);
        // Removed players that are still connected keep receiving orders so they can act for one removed with them.
        foreach (LobbyMember member in Members.Where(member => member.IsHuman() && m_refereeRoster.Contains(member.UserID)))
            RealtimeOut.Fire(GameClientOf(member).MatchReferee(RefereeEventLocked(member.UserID)));
    }

    private MatchRefereeEvent RefereeEventLocked(long user, (long Accuser, uint Frame)? prove = null) => new()
    {
        MatchId = m_refereeMatchId,
        Removed = m_matchReferee?.Removed ?? [],
        Bridges = m_matchBridges.For(user),
        BridgeRevision = m_matchBridges.Revision,
        ProveFrame = prove is (long accuser, uint frame) ? new MatchProveFrame { Accuser = accuser, Frame = frame } : null
    };

    private void ApplyBridgeChangesLocked(IEnumerable<MatchBridgeChange> changes)
    {
        foreach (MatchBridgeChange change in changes)
        {
            MarkLiveDirty();
            (long Low, long High) key = (change.Low, change.High);
            if (!change.Opened)
            {
                if (m_bridgeRelays.Remove(key, out MatchBridgeRelay? relay)) relay.Close();
                continue;
            }

            LobbyMember? low = GetMemberFromUserID(change.Low);
            LobbyMember? high = GetMemberFromUserID(change.High);
            m_bridgeRelays[key] = new MatchBridgeRelay();
            if (low == null || high == null) continue;
            IReadOnlyList<string>? lowTransports = TransportsOf(low);
            IReadOnlyList<string>? highTransports = TransportsOf(high);
            bool shared = ConnectionOrder.SharedTransport(lowTransports, highTransports, LinkedAccountProviderNames()) != null;
            m_PeerPairs.RestartFresh(change.Low, change.High, shared, NowMs);
            PeerStepValues values = PairValuesLocked(low, high, lowTransports, highTransports);
            ForgetConnection(change.Low, change.High);
            RealtimeOut.Fire(GameClientOf(low).StartSignalling(StartSignallingFor(high, values) with { BridgeAttempt = change.Attempt }));
            RealtimeOut.Fire(GameClientOf(high).StartSignalling(StartSignallingFor(low, values) with { BridgeAttempt = change.Attempt }));
        }
    }

    private void NotifyBridgeChangesLocked(IEnumerable<MatchBridgeChange> changes)
    {
        foreach (long user in changes.SelectMany(change => new[] { change.Low, change.High }).Distinct())
        {
            LobbyMember? member = GetMemberFromUserID(user);
            if (member != null) RealtimeOut.Fire(GameClientOf(member).MatchReferee(RefereeEventLocked(user)));
        }
    }

    private void CloseMatchBridgesForLocked(long user)
    {
        IReadOnlyList<MatchBridgeChange> changes = m_matchBridges.Remove(user);
        ApplyBridgeChangesLocked(changes);
        if (State == ELobbyState.INGAME) NotifyBridgeChangesLocked(changes);
    }

    private void ClearMatchBridgesLocked()
    {
        ApplyBridgeChangesLocked(m_matchBridges.Clear());
    }

    internal Task<MatchRefereeDelivery?> ReportMatchHealthAsync(UserSession session, RealtimeConnection connection,
        ReportMatchHealthRequest request) => RunExclusiveAsync(() =>
    {
        // A player takes part until it leaves the match, a seat the lobby dropped does not end that.
        if (State != ELobbyState.INGAME || IsMovingAway || request.MatchId <= 0 || (ulong)request.MatchId != MatchID)
            return Task.FromResult<MatchRefereeDelivery?>(null);
        EnsureMatchRefereeLocked();
        if (!m_refereeRoster.Contains(session.m_UserID))
            return Task.FromResult(ObserverOrdersLocked(session, connection, request));
        if (RefereeSessionLocked(session.m_UserID) is not UserSession current || !ReferenceEquals(current, session)
            || !ReferenceEquals(m_sessions.GetWebSocketForSession(session), connection))
            return Task.FromResult<MatchRefereeDelivery?>(null);
        RefreshRefereeVersionsLocked();
        // A player this copy never saw connected does not hold back the referee, a restore may come without stored versions.
        if (m_refereeVersions.FirstOrDefault(entry => m_refereeRoster.Contains(entry.Key) && entry.Value < 1) is { Key: not 0 } versionless)
        {
            if (!m_refereeVersionLogged)
                s_log.LogWarning("Match {MatchId} referee holds no evidence while {UserId} has no referee version", m_refereeMatchId, versionless.Key);
            m_refereeVersionLogged = true;
            m_matchReferee!.ResetEvidence();
            ClearMatchBridgesLocked();
            MarkLiveDirty();
            return Task.FromResult<MatchRefereeDelivery?>(null);
        }

        Dictionary<long, UserSession> live = LiveRefereeSessionsLocked();
        Dictionary<long, UserSession> observers = BridgeObserversLocked();
        MatchRefereeBoard board = m_matchReferee!;
        int previous = board.Removed.Count;
        int decided = board.Decisions.Count;
        int cleared = board.Cleared.Count;
        int changes = board.Changes;
        bool confirming = board.Confirming.Any();
        DateTimeOffset now = RefereeNow;
        // Reports name every connected slot, entries for observers and former members carry no evidence.
        MatchPeerHealth[]? peers = request.Peers?.Where(peer => peer == null || m_refereeRoster.Contains(peer.UserId) || !WasEverMember(peer.UserId)).ToArray();
        HashSet<long> capable = BridgeCapableUsers(m_refereeRoster, m_refereeVersions);
        HashSet<long> unkeyed = capable.Where(id => !m_refereeKeys.ContainsKey(id)).ToHashSet();
        HashSet<long> bridged = capable.Where(id => m_refereeKeys.ContainsKey(id) && live.ContainsKey(id)).ToHashSet();
        IReadOnlyList<long>? removed = board.Report(session.m_UserID, request.Frame, peers, m_refereeRoster,
            live.Keys.ToHashSet(), now, unkeyed, bridged, ConnectedObserversLocked().Keys.ToHashSet());
        // An open confirmation changes with most reports, the publisher writes only a capture that differs.
        if (board.Changes != changes || confirming || board.Confirming.Any()) MarkLiveDirty();
        if (removed == null)
        {
            if (board.IsBackwards(session.m_UserID, request.Frame))
                s_log.LogWarning("Match {MatchId} referee dropped a report of {UserId} whose frame {Frame} went back", request.MatchId, session.m_UserID, request.Frame);
            return Task.FromResult<MatchRefereeDelivery?>(null);
        }

        bool changed = previous != removed.Count;
        foreach (MatchRefereeDecision decision in board.Decisions.Skip(decided))
            s_log.LogInformation("Match {MatchId} referee removed {UserId} with evidence {Evidence}",
                request.MatchId, decision.Removed, System.Text.Json.JsonSerializer.Serialize(decision, RealtimeJson.Create()));

        List<MatchBridgeChange> bridgeChanges = new();
        foreach (long id in removed) bridgeChanges.AddRange(m_matchBridges.Remove(id));
        HashSet<long> bridgeConnected = BridgeConnectedLocked(live);
        bridgeChanges.AddRange(UpdateBridgesLocked(session.m_UserID, request.Peers, bridgeConnected, observers, now));
        HashSet<(long Low, long High)> routeReady = bridgeChanges.Where(change => !change.Opened).Select(change => (change.Low, change.High)).ToHashSet();
        // An accused player gets a bridge to each accuser, its signed frames over the bridge decide the accusation.
        foreach ((long accused, long accuser) in board.Confirming.ToArray())
        {
            if (!bridgeConnected.Contains(accused) || !bridgeConnected.Contains(accuser) || !m_refereeKeys.ContainsKey(accused)) continue;
            if (board.Accused.Contains(accused) && !routeReady.Contains(PairKey(accused, accuser)))
                bridgeChanges.AddRange(m_matchBridges.Ensure(accused, accuser));
            if (m_matchBridges.IsOpen(accused, accuser)) board.BridgeOpened(accused, now);
        }
        foreach ((long accused, DateTimeOffset _) in board.Cleared.Skip(cleared))
            s_log.LogInformation("Match {MatchId} referee kept {UserId} whose signed frames arrived over the bridge", request.MatchId, accused);
        ApplyBridgeChangesLocked(bridgeChanges);

        HashSet<long> notify = changed ? live.Keys.ToHashSet() : [session.m_UserID];
        foreach (MatchBridgeChange change in bridgeChanges)
        {
            notify.Add(change.Low);
            notify.Add(change.High);
        }
        // An accused hears its request once and again while it stays unanswered.
        Dictionary<long, (long Accuser, uint Frame)> proves = new();
        foreach (long accused in board.Confirming.Select(pair => pair.Accused).Distinct().Where(live.ContainsKey))
            if (board.TakeProveFrame(accused, now) is (long, uint) prove) proves[accused] = prove;
        notify.UnionWith(proves.Keys);
        foreach ((long id, UserSession observer) in observers) live[id] = observer;
        MatchRefereeNotice[] notices = notify.Where(live.ContainsKey)
            .Select(id => new MatchRefereeNotice(live[id], RefereeEventLocked(id, proves.TryGetValue(id, out var prove) ? prove : null))).ToArray();
        return Task.FromResult<MatchRefereeDelivery?>(new MatchRefereeDelivery(notices));
    });

    private Dictionary<long, UserSession> LiveRefereeSessionsLocked()
    {
        Dictionary<long, UserSession> live = new();
        foreach (long user in m_refereeRoster)
        {
            if (RefereeSessionLocked(user) is UserSession target && m_sessions.GetWebSocketForSession(target) != null)
                live[user] = target;
        }
        return live;
    }

    // Observers have no say in a removal but run the match in lockstep, so they need the frames of every player.
    private Dictionary<long, UserSession> BridgeObserversLocked()
    {
        Dictionary<long, UserSession> observers = ConnectedObserversLocked();
        foreach ((long user, UserSession session) in observers)
            if (m_sessions.GetWebSocketForSession(session) is not RealtimeConnection connection || MatchRefereeCapabilities.VersionOf(connection) < 2) observers.Remove(user);
        return observers;
    }

    private Dictionary<long, UserSession> ConnectedObserversLocked()
    {
        Dictionary<long, UserSession> observers = new();
        foreach (LobbyMember member in Members)
            if (ObserverSessionLocked(member.UserID) is UserSession session && m_sessions.GetWebSocketForSession(session) != null) observers[member.UserID] = session;
        return observers;
    }

    private HashSet<long> BridgeConnectedLocked(Dictionary<long, UserSession> live) =>
        BridgeCapableUsers(live.Keys.Where(id => !m_matchReferee!.IsRemoved(id)), m_refereeVersions);

    private IReadOnlyList<MatchBridgeChange> UpdateBridgesLocked(long reporter, IEnumerable<MatchPeerHealth>? peers, HashSet<long> connected,
        Dictionary<long, UserSession> observers, DateTimeOffset now)
    {
        HashSet<long> active = m_refereeRoster.Where(id => !m_matchReferee!.IsRemoved(id)).Concat(observers.Keys).ToHashSet();
        return m_matchBridges.Update(reporter, peers?.Where(peer => peer != null).ToArray() ?? [], active,
            connected.Concat(observers.Keys).ToHashSet(), now, observers.Keys.ToHashSet());
    }

    // An observer never provides evidence, only its vote. It hears removals and bridge changes only while its report differs from them, so its own timers decide everything else.
    private MatchRefereeDelivery? ObserverOrdersLocked(UserSession session, RealtimeConnection connection, ReportMatchHealthRequest request)
    {
        if (!WasEverMember(session.m_UserID) || session.IsRetired || MatchRefereeCapabilities.VersionOf(connection) < 1
            || !ReferenceEquals(m_sessions.GetSessionFromUser(session.m_UserID, EUserSessionType.GameClient), session)
            || !ReferenceEquals(m_sessions.GetWebSocketForSession(session), connection))
            return null;
        if (ObserverSessionLocked(session.m_UserID) != null) m_matchReferee!.ObserverVotes(session.m_UserID, request.Peers, RefereeNow);
        Dictionary<long, UserSession> live = LiveRefereeSessionsLocked();
        Dictionary<long, UserSession> observers = BridgeObserversLocked();
        IReadOnlyList<MatchBridgeChange> changes = [];
        // Without a referee version of every player the match has no bridges.
        if (observers.ContainsKey(session.m_UserID) && !m_refereeVersions.Any(entry => m_refereeRoster.Contains(entry.Key) && entry.Value < 1))
            changes = UpdateBridgesLocked(session.m_UserID, request.Peers, BridgeConnectedLocked(live), observers, RefereeNow);
        ApplyBridgeChangesLocked(changes);

        HashSet<long> notify = changes.SelectMany(change => new[] { change.Low, change.High }).ToHashSet();
        if (request.Peers?.Any(peer => peer != null && (m_matchReferee!.IsRemoved(peer.UserId)
            || (observers.ContainsKey(session.m_UserID) && peer.BridgeAttempt != m_matchBridges.AttemptFor(session.m_UserID, peer.UserId)))) == true)
            notify.Add(session.m_UserID);
        if (notify.Count == 0) return null;
        foreach ((long id, UserSession observer) in observers) live[id] = observer;
        live[session.m_UserID] = session;
        return new MatchRefereeDelivery(notify.Where(live.ContainsKey).Select(id => new MatchRefereeNotice(live[id], RefereeEventLocked(id))).ToArray());
    }

    // The current game session of a roster player, seated or not.
    private UserSession? RefereeSessionLocked(long user) =>
        m_refereeRoster.Contains(user) && m_sessions.GetSessionFromUser(user, EUserSessionType.GameClient) is UserSession session
            && !session.IsRetired ? session : null;

    // The current game session of an observer that still has its seat.
    private UserSession? ObserverSessionLocked(long user) =>
        !m_refereeRoster.Contains(user) && GetMemberFromUserID(user) is LobbyMember member && member.IsHuman() && member.Side == ClientFeatures.ObserverSide
            && m_sessions.GetSessionFromUser(user, EUserSessionType.GameClient) is UserSession session && !session.IsRetired ? session : null;

    private bool BridgeEndpointLocked(long user, out RealtimeConnection? connection)
    {
        connection = null;
        if (m_matchReferee == null || m_matchReferee.IsRemoved(user) || (RefereeSessionLocked(user) ?? ObserverSessionLocked(user)) is not UserSession session)
            return false;
        connection = m_sessions.GetWebSocketForSession(session);
        return connection != null && MatchRefereeCapabilities.VersionOf(connection) >= 2;
    }

    private bool BridgeAuthorizedLocked(long match, long from, long to, int attempt, RealtimeConnection source,
        RealtimeConnection? expectedTarget, out RealtimeConnection? target)
    {
        target = null;
        return State == ELobbyState.INGAME && !IsMovingAway && match > 0 && (ulong)match == MatchID && match == m_refereeMatchId
            && from != to && m_matchBridges.IsOpen(from, to, attempt)
            && BridgeEndpointLocked(from, out RealtimeConnection? currentSource) && ReferenceEquals(currentSource, source)
            && BridgeEndpointLocked(to, out target) && (expectedTarget == null || ReferenceEquals(target, expectedTarget));
    }

    internal Task EnqueueBridgePacketAsync(RealtimeConnection source, BridgePacketRequest request) => RunExclusiveAsync(() =>
    {
        // Bridges of a restored match carry packets before the first health report reaches this copy.
        if (State == ELobbyState.INGAME && m_restoredReferee != null) EnsureMatchRefereeLocked();
        if (request.Payload is not byte[] payload || payload.Length == 0 || payload.Length > MatchBridgeRelay.MaxPayload
            || !BridgeAuthorizedLocked(request.MatchId, source.m_UserID, request.To, request.Attempt, source, null, out RealtimeConnection? target))
            return Task.CompletedTask;

        (long Low, long High) key = PairKey(source.m_UserID, request.To);
        if (m_bridgeRelays.TryGetValue(key, out MatchBridgeRelay? relay))
        {
            RealtimeConnection destination = target!;
            // The accuser's own signed frame is judged against the later reports of the accuser.
            MatchFrameProofRequest? counter = request.CounterProof is MatchFrameProofRequest held && VerifiedLocked(request.To, held) ? held : null;
            if (counter != null && m_matchReferee?.CounterProof(source.m_UserID, request.To, counter.Frame, RefereeNow) == true) MarkLiveDirty();
            // The answer to a request travels with its proof, the accuser takes the accused's commands from the signed bytes.
            MatchFrameProofRequest? answer = request.FrameProof is MatchFrameProofRequest proof
                && m_matchReferee?.IsRequested(source.m_UserID, request.To, proof.Frame) == true && VerifiedLocked(source.m_UserID, proof) ? proof : null;
            if (relay.TryEnqueue(source.m_UserID, payload.Length, RefereeNow, () => ForwardBridgePacketAsync(source, destination, request, payload, answer, counter)))
            {
                m_matchReferee?.BridgeTraffic(source.m_UserID, request.To, RefereeNow);
                NoteFrameProofLocked(source.m_UserID, request.To, request.FrameProof);
            }
        }
        return Task.CompletedTask;
    });

    // A frame counts as delivered over the bridge only when the sender signed it for this match, user and slot and it is newer than the last one.
    private void NoteFrameProofLocked(long from, long to, MatchFrameProofRequest? proof)
    {
        if (proof == null || !m_refereeRoster.Contains(to) || m_matchReferee is not MatchRefereeBoard board || !board.IsNewFrame(from, to, proof.Frame) || !VerifiedLocked(from, proof))
            return;
        if (board.NoteVerifiedFrame(from, to, proof.Frame, RefereeNow)) MarkLiveDirty();
    }

    private bool VerifiedLocked(long from, MatchFrameProofRequest proof) =>
        m_refereeKeys.TryGetValue(from, out byte[]? key) && m_refereeSlots.TryGetValue(from, out int slot)
        && MatchFrameProof.Verify(key, m_refereeMatchId, from, slot, proof);

    private async Task ForwardBridgePacketAsync(RealtimeConnection source, RealtimeConnection destination,
        BridgePacketRequest request, byte[] payload, MatchFrameProofRequest? answer = null, MatchFrameProofRequest? counter = null)
    {
        bool authorized = await RunExclusiveAsync(() => Task.FromResult(
            BridgeAuthorizedLocked(request.MatchId, source.m_UserID, request.To, request.Attempt, source, destination, out _)));
        if (!authorized) return;
        await RealtimeOut.Session(destination.OwnerSession).BridgePacket(new BridgePacketEvent
        {
            MatchId = request.MatchId, From = source.m_UserID, Attempt = request.Attempt, Payload = payload, FrameProof = answer, CounterProof = counter
        });
        // The accuser has a report lifetime to move from the time the answer was sent.
        if (answer != null)
            await RunExclusiveAsync(() =>
            {
                if ((ulong)request.MatchId != MatchID) return Task.CompletedTask;
                m_matchReferee?.Relayed(source.m_UserID, request.To, answer.Frame, RefereeNow);
                MarkLiveDirty();
                return Task.CompletedTask;
            });
    }
}
