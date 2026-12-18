using GenOnlineService.Realtime;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace GenOnlineService;

// Capabilities belong to a connection, not to the user across reconnects.
internal static class MatchRefereeCapabilities
{
    private sealed class Capability { internal int Version; }
    private static readonly ConditionalWeakTable<RealtimeConnection, Capability> s_versions = new();

    internal static void Set(RealtimeConnection connection, int version) =>
        Volatile.Write(ref s_versions.GetValue(connection, static _ => new Capability()).Version, version);

    internal static int VersionOf(RealtimeConnection connection) =>
        s_versions.TryGetValue(connection, out Capability? value) ? Volatile.Read(ref value.Version) : 0;
}

internal sealed record MatchRefereeDelivery(MatchRefereeEvent Event, IReadOnlyList<UserSession> Recipients);

public partial class Lobby
{
    private MatchRefereeBoard? m_matchReferee;
    private long m_refereeMatchId;
    private long m_refereeStartTimestamp;
    private DateTimeOffset m_refereeEpoch;
    private readonly Dictionary<long, int> m_refereeVersions = new();
    // The lobby can drop a seat while its player still participates in the running match.
    private readonly HashSet<long> m_refereeRoster = new();

    internal Task InitializeMatchRefereeAsync() => RunExclusiveAsync(() =>
    {
        EnsureMatchRefereeLocked();
        return Task.CompletedTask;
    });

    private void EnsureMatchRefereeLocked()
    {
        long matchId = (long)MatchID;
        if (m_matchReferee != null && m_refereeMatchId == matchId) return;

        m_refereeMatchId = matchId;
        m_matchReferee = new MatchRefereeBoard(System.Security.Cryptography.RandomNumberGenerator.GetInt32(Int32.MaxValue));
        m_refereeStartTimestamp = Clock.GetTimestamp();
        m_refereeEpoch = Clock.GetUtcNow();
        m_refereeVersions.Clear();
        m_refereeRoster.Clear();
        m_refereeRoster.UnionWith(Members.Where(member => member.IsHuman()).Select(member => member.UserID));
        RefreshRefereeVersionsLocked();
    }

    private void RefreshRefereeVersionsLocked()
    {
        foreach (LobbyMember member in Members.Where(member => member.IsHuman() && m_refereeRoster.Contains(member.UserID)))
        {
            if (!member.GetSession().TryGetTarget(out UserSession? session) || session == null) continue;
            RealtimeConnection? connection = WebSocketManager.GetWebSocketForSession(session);
            // Preserve a disconnected member's last advertised capability for this match.
            connection ??= session.PeerTransportsConnection as RealtimeConnection;
            if (connection != null)
            {
                m_refereeVersions[member.UserID] = MatchRefereeCapabilities.VersionOf(connection);
            }
        }
    }

    internal Task<MatchRefereeDelivery?> ReportMatchHealthAsync(UserSession session, RealtimeConnection connection,
        ReportMatchHealthRequest request) => RunExclusiveAsync(() =>
    {
        if (State != ELobbyState.INGAME || IsMovingAway || request.MatchId <= 0 || (ulong)request.MatchId != MatchID
            || session.currentLobbyID != LobbyID || GetMemberFromUserID(session.m_UserID) is not LobbyMember reporter
            || !reporter.GetSession().TryGetTarget(out UserSession? seated) || !ReferenceEquals(seated, session)
            || session.IsRetired || !ReferenceEquals(WebSocketManager.GetWebSocketForSession(session), connection))
        {
            return Task.FromResult<MatchRefereeDelivery?>(null);
        }

        EnsureMatchRefereeLocked();
        RefreshRefereeVersionsLocked();
        if (!m_refereeRoster.Contains(session.m_UserID)) return Task.FromResult<MatchRefereeDelivery?>(null);

        LobbyMember[] players = Members.Where(member => member.IsHuman() && m_refereeRoster.Contains(member.UserID)).ToArray();
        if (m_refereeRoster.Any(id => !m_refereeVersions.TryGetValue(id, out int version) || version != 1))
        {
            m_matchReferee!.ResetEvidence();
            return Task.FromResult<MatchRefereeDelivery?>(null);
        }

        IReadOnlySet<long> members = m_refereeRoster;
        Dictionary<long, UserSession> live = new();
        foreach (LobbyMember member in players)
        {
            if (member.GetSession().TryGetTarget(out UserSession? target) && target != null && !target.IsRetired
                && WebSocketManager.GetWebSocketForSession(target) != null)
            {
                live[member.UserID] = target;
            }
        }

        MatchRefereeBoard board = m_matchReferee!;
        int previous = board.Removed.Count;
        IReadOnlyList<long>? removed = board.Report(session.m_UserID, request.Frame, request.Peers, members,
            live.Keys.ToHashSet(), m_refereeEpoch + Clock.GetElapsedTime(m_refereeStartTimestamp));
        if (removed == null) return Task.FromResult<MatchRefereeDelivery?>(null);
        bool changed = previous != removed.Count;
        if (changed)
        {
            MatchRefereeDecision decision = board.Decisions[^1];
            s_log.LogInformation("Match {MatchId} referee removed {UserId} with evidence {Evidence}",
                request.MatchId, decision.Removed, System.Text.Json.JsonSerializer.Serialize(decision, RealtimeJson.Create()));
        }

        UserSession[] recipients = changed
            ? live.Where(pair => !removed.Contains(pair.Key)).Select(pair => pair.Value).ToArray()
            : removed.Contains(session.m_UserID) ? [] : [session];
        return Task.FromResult<MatchRefereeDelivery?>(new MatchRefereeDelivery(
            new MatchRefereeEvent { MatchId = request.MatchId, Removed = removed }, recipients));
    });
}
