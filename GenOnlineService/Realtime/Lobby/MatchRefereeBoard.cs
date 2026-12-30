using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using GenOnlineService.Failover;

namespace GenOnlineService.Realtime;

public sealed record MatchPeerHealth
{
    [JsonPropertyName("userId")]
    public long UserId { get; init; }
    [JsonPropertyName("silentMs")]
    public int SilentMs { get; init; }
    [JsonPropertyName("linkDown")]
    public bool LinkDown { get; init; }
    [JsonPropertyName("bridgeAttempt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BridgeAttempt { get; init; }
    [JsonPropertyName("routeReady")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RouteReady { get; init; }
    // The reporter voted to remove this silent player.
    [JsonPropertyName("voted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Voted { get; init; }


}

public sealed record MatchRefereeReport(long Reporter, uint Frame, DateTimeOffset At, IReadOnlyList<MatchPeerHealth> Peers)
{
    // Peers this report calls silent although the reporter kept advancing frames, which lockstep cannot do without their commands.
    public IReadOnlySet<long> Refuted { get; init; } = new HashSet<long>();
    // The reporter's previous report still in effect, a silence never started before it.
    public DateTimeOffset? Previous { get; init; }
}

public sealed record MatchRefereeDecision(long Removed, long Seed, DateTimeOffset At, IReadOnlySet<long> Connected,
    IReadOnlyList<MatchRefereeReport> Reports);

// Access is serialized by the owning lobby gate.
public sealed class MatchRefereeBoard(long seed)
{
    public const int SilenceThresholdMs = 1000;
    // A condition held for the budget within the window removes a player however the time is split.
    public static readonly TimeSpan LossBudget = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan LossWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReportLifetime = TimeSpan.FromSeconds(5);
    // A connected player is removed only after a bridge to its accusers was watched this long without its signed frames advancing.
    public static readonly TimeSpan ConfirmPeriod = TimeSpan.FromSeconds(10);
    public const int ConfirmFrames = 30;
    // A bridge that carries nothing this long after it opened starts the confirmation anyway.
    public static readonly TimeSpan BridgeSetup = TimeSpan.FromSeconds(10);
    // A player cleared this often within the window cannot be cleared again, repeated stalls end the match for it.
    public const int MaxClears = 2;
    public static readonly TimeSpan ClearWindow = TimeSpan.FromMinutes(10);
    // Nobody runs further ahead of a player than this without that player's commands, the client cap of 128 plus a margin.
    public const int MaxRunAheadFrames = 128 + 8;
    public const int LogicFramesPerSecond = 60;
    // The client keeps its last 129 frames, a request further back than this cannot be answered with its own frame.
    public const int KeptFrames = 120;
    // A report this far below a signed frame of its own that arrived before it is a lie, the run ahead cap plus the kept frames.
    public const int CounterSlack = 128 + KeptFrames;
    // Answered requests that move the accuser short of the clear span end in the draw after this many rounds.
    public const int MaxProofRounds = 3;
    private static readonly TimeSpan ProveResend = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(1);
    // Restored timers outlive the reports lost with the earlier copy while the players reconnect.
    private static readonly TimeSpan RestoreHold = TimeSpan.FromSeconds(30);
    private readonly Dictionary<long, MatchRefereeReport> m_reports = new();
    private readonly Dictionary<(long A, long? B), LossTrack> m_loss = new();
    private readonly Dictionary<long, (DateTimeOffset At, HashSet<long> Targets)> m_observerVotes = new();
    private readonly SortedSet<long> m_removed = new();
    private readonly List<MatchRefereeDecision> m_decisions = new();
    // The highest signed frame each sender delivered over its bridge to each peer, a lower or equal one is a replay.
    private readonly Dictionary<(long From, long To), uint> m_verified = new();
    // The floor last marked for storing per pair.
    private readonly Dictionary<(long From, long To), uint> m_stored = new();
    private readonly Dictionary<long, Confirmation> m_confirming = new();
    private readonly List<(long Accused, DateTimeOffset At)> m_cleared = new();
    // Clears won by a relayed frame, a repeat for the same pair cannot tell who lied and draws.
    private readonly List<(long Accused, long Accuser, DateTimeOffset At)> m_proofCleared = new();
    // Reported frames never go back within a match.
    private readonly Dictionary<long, uint> m_highest = new();

    private sealed class Confirmation
    {
        public DateTimeOffset? Opened;
        // The period runs from the first bridge traffic, a bridge is not up at the accusation.
        public DateTimeOffset? Start;
        public readonly HashSet<long> Accusers = new();
        // The frame each accuser reported when the period started.
        public readonly Dictionary<long, uint> StartFrames = new();
        // The first and last signed frame each accuser got over the bridge since the start.
        public readonly Dictionary<long, (uint First, uint Last)> Delivered = new();
        // The frame the accused must sign for one accuser, the frame that accuser waits on.
        public (long Accuser, uint Frame)? Requested;
        public DateTimeOffset? RelayedAt;
        public DateTimeOffset? SentAt;
        // The last time the accused reported a frame below the request, it answers once it gets there.
        public DateTimeOffset? BehindAt;
        // Accusers that reported a lower frame than before, their silence claims no longer count here.
        public readonly HashSet<long> Discredited = new();
        public int Rounds;
        // A signed frame of the accuser that the accused holds, the later reports below it and when the last of them counted.
        public (uint Frame, DateTimeOffset At, int Below, DateTimeOffset? LastBelow)? Counter;
    }
    private HashSet<long> m_accused = new();
    private DateTimeOffset m_holdUntil = DateTimeOffset.MinValue;
    // Reports of the earlier copy are evidence but never end the hold, each player reports to this copy first.
    private DateTimeOffset m_restoredAt = DateTimeOffset.MinValue;
    private bool m_holding;

    public long Seed => seed;
    // Counts changes of the removed list and the loss intervals, the state that survives a restart.
    public int Changes { get; private set; }
    public IEnumerable<LossInterval> Timers => m_loss.OrderBy(track => track.Key.A).ThenBy(track => track.Key.B)
        .SelectMany(track => track.Value.Intervals(track.Key.A, track.Key.B));
    public IReadOnlyList<MatchRefereeDecision> Decisions => m_decisions;
    public IEnumerable<(long Accused, long Accuser)> Confirming =>
        m_confirming.OrderBy(entry => entry.Key).SelectMany(entry => entry.Value.Accusers.Order().Select(accuser => (entry.Key, accuser)));
    public IReadOnlyList<(long Accused, DateTimeOffset At)> Cleared =>
        m_cleared.Concat(m_proofCleared.Select(entry => (entry.Accused, entry.At))).OrderBy(entry => entry.At).ToList();
    // The players the last report put in or kept in confirmation.
    public IReadOnlySet<long> Accused => m_accused;

    public void BridgeOpened(long accused, DateTimeOffset now)
    {
        if (!m_confirming.TryGetValue(accused, out Confirmation? confirm)) return;
        confirm.Opened ??= now;
        long accuser = confirm.Accusers.Where(m_reports.ContainsKey).Order().FirstOrDefault();
        if (confirm.Requested != null || accuser == 0) return;
        // The reported frame is the one the accuser is stuck on, waiting for the commands of the accused.
        confirm.Requested = (accuser, m_reports[accuser].Frame);
    }

    // The frame the accused still has to sign for its accuser.
    public (long Accuser, uint Frame)? ProveFrame(long accused) =>
        m_confirming.TryGetValue(accused, out Confirmation? confirm) && confirm.RelayedAt == null ? confirm.Requested : null;

    // The request when it is due to be sent, once and again after the resend delay without an answer.
    public (long Accuser, uint Frame)? TakeProveFrame(long accused, DateTimeOffset now)
    {
        if (ProveFrame(accused) is not (long, uint) request || m_confirming[accused] is not Confirmation confirm
            || (confirm.SentAt is DateTimeOffset sent && now - sent < ProveResend)) return null;
        confirm.SentAt = now;
        return request;
    }

    public bool IsRequested(long accused, long accuser, uint frame) => ProveFrame(accused) == (accuser, frame);

    // The answer reached the accuser, its next reports show whether the frame moved it.
    public void Relayed(long accused, long accuser, uint frame, DateTimeOffset now)
    {
        if (!m_confirming.TryGetValue(accused, out Confirmation? confirm) || confirm.Requested != (accuser, frame)) return;
        confirm.RelayedAt ??= now;
        StartConfirmation(confirm, now);
    }

    // A signed frame of the accuser that the accused holds while the accuser still claims to wait on the request.
    public bool CounterProof(long accused, long accuser, uint frame, DateTimeOffset now)
    {
        if (!m_confirming.TryGetValue(accused, out Confirmation? confirm) || confirm.Requested is not (long asker, uint wanted) || asker != accuser
            || confirm.RelayedAt != null || !m_highest.TryGetValue(accuser, out uint reported) || reported > wanted
            || (confirm.Counter is (uint held, _, _, _) && held >= frame)) return false;
        // A refreshed proof keeps the reports already counted against the accuser.
        confirm.Counter = (frame, now, confirm.Counter?.Below ?? 0, confirm.Counter?.LastBelow);
        return true;
    }

    public bool IsBackwards(long reporter, uint frame) => m_highest.TryGetValue(reporter, out uint highest) && frame < highest;

    public DateTimeOffset? RelayedAt(long accused) => m_confirming.TryGetValue(accused, out Confirmation? confirm) ? confirm.RelayedAt : null;

    // Traffic in either direction shows the bridge is up for both ends.
    public void BridgeTraffic(long a, long b, DateTimeOffset now)
    {
        if (m_confirming.TryGetValue(a, out Confirmation? first) && first.Accusers.Contains(b)) StartConfirmation(first, now);
        if (m_confirming.TryGetValue(b, out Confirmation? second) && second.Accusers.Contains(a)) StartConfirmation(second, now);
    }

    private void StartConfirmation(Confirmation confirm, DateTimeOffset at)
    {
        if (confirm.Start != null) return;
        confirm.Start = at;
        foreach (long accuser in confirm.Accusers)
            if (m_reports.TryGetValue(accuser, out MatchRefereeReport? report)) confirm.StartFrames.TryAdd(accuser, report.Frame);
    }

    // Delivery counts only when the accuser's own game advanced with it, a valid signature alone proves the sender is alive.
    // A frame beyond the run ahead of the accuser cannot have been computed with its commands.
    private bool Delivered(Confirmation confirm) => confirm.Delivered.Any(entry => confirm.Accusers.Contains(entry.Key) && confirm.StartFrames.TryGetValue(entry.Key, out uint from)
        && m_reports.TryGetValue(entry.Key, out MatchRefereeReport? accuser) && (long)accuser.Frame - from >= ConfirmFrames
        && Math.Min(entry.Value.Last, (long)accuser.Frame + MaxRunAheadFrames) - Math.Min(entry.Value.First, (long)accuser.Frame + MaxRunAheadFrames) >= ConfirmFrames);

    // An accuser that got advancing signed frames, its own frame decides whether they moved it.
    private static long? Proved(Confirmation confirm) => confirm.Delivered.Where(entry => confirm.Accusers.Contains(entry.Key) && (long)entry.Value.Last - entry.Value.First >= ConfirmFrames)
        .Select(entry => (long?)entry.Key).Order().FirstOrDefault();
    public IEnumerable<(long From, long To, uint Frame)> VerifiedFrames =>
        m_verified.OrderBy(entry => entry.Key).Select(entry => (entry.Key.From, entry.Key.To, entry.Value));

    public bool IsNewFrame(long from, long to, uint frame) => !m_verified.TryGetValue((from, to), out uint last) || frame > last;

    // Takes a frame whose signature the caller checked against the sender's match key, returns true when the floor needs storing.
    public bool NoteVerifiedFrame(long from, long to, uint frame, DateTimeOffset now)
    {
        if (!IsNewFrame(from, to, frame)) return false;
        m_verified[(from, to)] = frame;
        if (m_confirming.TryGetValue(from, out Confirmation? confirm) && confirm.Accusers.Contains(to) && confirm.Start is DateTimeOffset start
            && now >= start)
            confirm.Delivered[to] = confirm.Delivered.TryGetValue(to, out (uint First, uint Last) frames) ? (frames.First, frame) : (frame, frame);
        // A stored floor that lags by less than the confirmation frames cannot turn replays after a restart into a clear.
        if (m_stored.TryGetValue((from, to), out uint stored) && (long)frame - stored < ConfirmFrames) return false;
        m_stored[(from, to)] = frame;
        Changes++;
        return true;
    }
    public IReadOnlyList<long> Removed => m_removed.ToArray();
    public bool IsRemoved(long user) => m_removed.Contains(user);

    public static MatchRefereeBoard Restore(long seed, IEnumerable<long> removed, IEnumerable<LossInterval> timers, DateTimeOffset now,
        IEnumerable<(long From, long To, uint Frame)>? verified = null, RefereeBoardLive? state = null)
    {
        MatchRefereeBoard board = new(seed);
        board.m_removed.UnionWith(removed);
        board.RestoreBoard(state);
        foreach ((long from, long to, uint frame) in verified ?? []) board.m_verified[(from, to)] = board.m_stored[(from, to)] = frame;
        foreach (LossInterval interval in timers.Where(interval => interval.End >= interval.Start).OrderBy(interval => interval.Start))
        {
            LossTrack track = board.Track((interval.A, interval.B));
            if (track.Current is (DateTimeOffset start, DateTimeOffset seen)) track.Closed.Add((start, seen));
            if (interval.Open) track.Current = (interval.Start, interval.End);
            else track.Closed.Add((interval.Start, interval.End));
        }
        board.m_holdUntil = now + RestoreHold;
        board.m_restoredAt = now;
        return board;
    }

    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();

    private static DateTimeOffset? At(long? ms) => ms is long value ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null;

    // The state a restored copy needs to reach the same verdicts, times in UTC milliseconds like the loss timers.
    public RefereeBoardLive Capture() => new()
    {
        Reports = m_reports.OrderBy(entry => entry.Key).Select(entry => new RefereeReportLive
        {
            Reporter = entry.Key, Frame = entry.Value.Frame, AtMs = entry.Value.At.ToUnixTimeMilliseconds(), Peers = entry.Value.Peers.ToList(),
            Refuted = entry.Value.Refuted.Order().ToList(), PreviousMs = Ms(entry.Value.Previous)
        }).ToList(),
        Highest = m_highest.OrderBy(entry => entry.Key).Select(entry => new RefereeFrameLive { User = entry.Key, Frame = entry.Value }).ToList(),
        Cleared = m_cleared.Select(entry => new RefereeClearLive { Accused = entry.Accused, AtMs = entry.At.ToUnixTimeMilliseconds() })
            .Concat(m_proofCleared.Select(entry => new RefereeClearLive { Accused = entry.Accused, Accuser = entry.Accuser, AtMs = entry.At.ToUnixTimeMilliseconds() }))
            .ToList(),
        Confirmations = m_confirming.OrderBy(entry => entry.Key).Select(entry => new RefereeConfirmationLive
        {
            Accused = entry.Key,
            OpenedMs = Ms(entry.Value.Opened),
            StartMs = Ms(entry.Value.Start),
            Accusers = entry.Value.Accusers.Order().ToList(),
            StartFrames = entry.Value.StartFrames.OrderBy(frame => frame.Key).Select(frame => new RefereeFrameLive { User = frame.Key, Frame = frame.Value }).ToList(),
            Delivered = entry.Value.Delivered.OrderBy(frame => frame.Key)
                .Select(frame => new RefereeDeliveredLive { Accuser = frame.Key, First = frame.Value.First, Last = frame.Value.Last }).ToList(),
            RequestedAccuser = entry.Value.Requested?.Accuser,
            RequestedFrame = entry.Value.Requested?.Frame ?? 0,
            RelayedMs = Ms(entry.Value.RelayedAt),
            SentMs = Ms(entry.Value.SentAt),
            BehindMs = Ms(entry.Value.BehindAt),
            Discredited = entry.Value.Discredited.Order().ToList(),
            Rounds = entry.Value.Rounds,
            Counter = entry.Value.Counter is (uint frame, DateTimeOffset at, int below, var last)
                ? new RefereeCounterLive { Frame = frame, AtMs = at.ToUnixTimeMilliseconds(), Below = below, LastBelowMs = Ms(last) } : null
        }).ToList()
    };

    // A capture of an older copy has no board state and restores with none.
    private void RestoreBoard(RefereeBoardLive? live)
    {
        if (live == null) return;
        foreach (RefereeReportLive report in live.Reports.Where(report => !m_removed.Contains(report.Reporter)))
            m_reports[report.Reporter] = new MatchRefereeReport(report.Reporter, report.Frame, DateTimeOffset.FromUnixTimeMilliseconds(report.AtMs), report.Peers)
            {
                Refuted = report.Refuted.ToHashSet(), Previous = At(report.PreviousMs)
            };
        foreach (RefereeFrameLive frame in live.Highest) m_highest[frame.User] = frame.Frame;
        foreach (RefereeClearLive clear in live.Cleared)
        {
            if (clear.Accuser is long accuser) m_proofCleared.Add((clear.Accused, accuser, DateTimeOffset.FromUnixTimeMilliseconds(clear.AtMs)));
            else m_cleared.Add((clear.Accused, DateTimeOffset.FromUnixTimeMilliseconds(clear.AtMs)));
        }
        foreach (RefereeConfirmationLive entry in live.Confirmations.Where(entry => !m_removed.Contains(entry.Accused)))
        {
            Confirmation confirm = new()
            {
                Opened = At(entry.OpenedMs),
                Start = At(entry.StartMs),
                Requested = entry.RequestedAccuser is long accuser ? (accuser, entry.RequestedFrame) : null,
                RelayedAt = At(entry.RelayedMs),
                SentAt = At(entry.SentMs),
                BehindAt = At(entry.BehindMs),
                Rounds = entry.Rounds,
                Counter = entry.Counter is RefereeCounterLive counter
                    ? (counter.Frame, DateTimeOffset.FromUnixTimeMilliseconds(counter.AtMs), counter.Below, At(counter.LastBelowMs)) : null
            };
            confirm.Accusers.UnionWith(entry.Accusers);
            foreach (RefereeFrameLive frame in entry.StartFrames) confirm.StartFrames[frame.User] = frame.Frame;
            foreach (RefereeDeliveredLive frame in entry.Delivered) confirm.Delivered[frame.Accuser] = (frame.First, frame.Last);
            confirm.Discredited.UnionWith(entry.Discredited);
            m_confirming[entry.Accused] = confirm;
        }
    }

    public bool Leave(long user)
    {
        if (!m_removed.Add(user)) return false;
        Changes++;
        m_reports.Remove(user);
        ForgetLoss(user);
        ForgetConfirmation(user);
        return true;
    }

    // An observer gives no evidence, its vote only completes the vote of the players.
    public void ObserverVotes(long observer, IReadOnlyList<MatchPeerHealth>? peers, DateTimeOffset now) =>
        m_observerVotes[observer] = (now, (peers ?? []).Where(peer => peer != null && peer.Voted && !IsHealthy(peer)).Select(peer => peer.UserId).ToHashSet());

    // A vote removes a player gone from the service at once when every connected player reports it silent and votes, and every connected observer votes too.
    private long[] VotedOut(HashSet<long> active, IReadOnlySet<long> connected, IReadOnlySet<long> observers, DateTimeOffset now)
    {
        long[] voters = active.Where(connected.Contains).ToArray();
        return active.Where(target => !connected.Contains(target) && voters.Length > 0
            && voters.All(voter => IsSilent(voter, target, active) && m_reports[voter].Peers.Any(peer => peer.UserId == target && peer.Voted))
            && observers.All(observer => m_observerVotes.TryGetValue(observer, out var vote) && now - vote.At <= ReportLifetime && vote.Targets.Contains(target)))
            .Order().ToArray();
    }

    public void ResetEvidence()
    {
        m_reports.Clear();
        m_observerVotes.Clear();
        if (m_loss.Count != 0) Changes++;
        m_loss.Clear();
        m_confirming.Clear();
    }

    // Unkeyed players advertised bridges but have no match key, they have no confirmation and lose at the budget.
    // A confirmation between two bridged players waits for their bridge, any other starts at the accusation.
    public IReadOnlyList<long>? Report(long reporter, uint frame, IReadOnlyList<MatchPeerHealth>? peers,
        IReadOnlySet<long> members, IReadOnlySet<long> connected, DateTimeOffset now, IReadOnlySet<long>? unkeyed = null,
        IReadOnlySet<long>? bridged = null, IReadOnlySet<long>? observers = null)
    {
        HashSet<long> active = members.Where(id => !m_removed.Contains(id)).ToHashSet();
        if (!active.Contains(reporter) || !connected.Contains(reporter) || peers == null || peers.Count > 16)
        {
            return null;
        }

        HashSet<long> seen = new();
        foreach (MatchPeerHealth peer in peers)
        {
            if (peer == null || peer.UserId == reporter || !members.Contains(peer.UserId)
                || peer.SilentMs < 0 || peer.BridgeAttempt < 0 || (peer.RouteReady && peer.BridgeAttempt == 0) || !seen.Add(peer.UserId))
            {
                return null;
            }
        }

        if (IsBackwards(reporter, frame))
        {
            // The game frame never goes back, the claims of a player that reports one lower are void in its confirmations.
            foreach (Confirmation confirm in m_confirming.Values.Where(confirm => confirm.Accusers.Contains(reporter))) confirm.Discredited.Add(reporter);
            return null;
        }
        m_highest[reporter] = frame;

        ExpireReports(active, connected, now);
        HashSet<long> refuted = new();
        if (m_reports.TryGetValue(reporter, out MatchRefereeReport? previous) && frame > previous.Frame)
        {
            refuted.UnionWith(peers.Where(peer => peer.SilentMs >= SilenceThresholdMs
                && previous.Peers.Any(old => old.UserId == peer.UserId && old.SilentMs >= SilenceThresholdMs)).Select(peer => peer.UserId));
        }
        m_reports[reporter] = new MatchRefereeReport(reporter, frame, now, peers.ToArray()) { Refuted = refuted, Previous = previous?.At };
        foreach (Confirmation confirm in m_confirming.Values.Where(confirm => confirm.Requested?.Accuser == reporter && confirm.Counter != null).ToArray())
        {
            // Two reports in a row far below a signed frame of the accuser are a lie, one report may have been sent before the frame.
            (uint signed, DateTimeOffset at, int below, DateTimeOffset? last) = confirm.Counter!.Value;
            if (now <= at) continue;
            if ((long)frame >= (long)signed - CounterSlack)
            {
                confirm.Counter = null;
                continue;
            }
            // Reports delivered together were sent before the frame alike, the next one counts a report interval later.
            if (last is DateTimeOffset counted && now - counted < ReportInterval) continue;
            confirm.Counter = (signed, at, below + 1, now);
            if (below + 1 < 2) continue;
            RemovePlayer(reporter, connected, now);
            return Removed;
        }
        HashSet<(long A, long? B)> conditions = UpdateConditions(active, connected, now);
        // Evidence is incomplete while restored timers wait for the players to report again.
        if (m_holding) return Removed;
        long[] voted = VotedOut(active, connected, observers ?? new HashSet<long>(), now);
        foreach (long user in voted) RemovePlayer(user, connected, now);
        if (voted.Length > 0) return Removed;
        HashSet<long> accused = m_accused = new();
        foreach ((long user, Confirmation confirm) in m_confirming.ToArray())
        {
            if (confirm.RelayedAt is not DateTimeOffset relayed || confirm.Requested is not (long asked, uint wanted)) continue;
            bool moved = m_reports.TryGetValue(asked, out MatchRefereeReport? answer) && answer.At >= relayed && answer.Frame > wanted;
            if (!moved && now - relayed >= ReportLifetime)
            {
                // The accuser got the frame it waited on and did not move, its silence claim is false.
                RemovePlayer(asked, connected, now);
                return Removed;
            }
            if (!moved) continue;
            if (answer!.Frame < (long)wanted + ConfirmFrames)
            {
                // A short move leaves the accuser waiting again, the accused signs its new frame until the rounds run out.
                if (!answer.Peers.Any(peer => peer.UserId == user && IsSilent(answer, peer, active))) continue;
                if (++confirm.Rounds >= MaxProofRounds)
                {
                    // Neither a starving accused nor a stepping accuser can be told apart from the frames, the pair draws.
                    RemovePlayer(SelectLoser(seed, user, asked, connected, new Dictionary<long, int>(), m_reports.Keys.ToHashSet()), connected, now);
                    return Removed;
                }
                confirm.Requested = (asked, answer.Frame);
                confirm.RelayedAt = confirm.SentAt = null;
                confirm.Counter = null;
                confirm.Start = now;
                continue;
            }
            m_confirming.Remove(user);
            m_proofCleared.RemoveAll(entry => now - entry.At >= ClearWindow);
            m_proofCleared.Add((user, asked, now));
            ForgetLoss(user);
            Changes++;
            if (m_proofCleared.Count(entry => entry.Accused == user && entry.Accuser == asked) >= MaxClears)
            {
                // A relayed frame cannot tell a stalling accused from a lying accuser, a repeat in the same pair draws.
                RemovePlayer(SelectLoser(seed, user, asked, connected, new Dictionary<long, int>(), m_reports.Keys.ToHashSet()), connected, now);
                return Removed;
            }
        }
        foreach ((long user, Confirmation confirm) in m_confirming.ToArray())
        {
            if (confirm.Start == null || !Delivered(confirm) || Exhausted(user, now)) continue;
            // Signed frames that moved the accuser forward prove delivery, the accusation is false and nobody is removed.
            m_confirming.Remove(user);
            m_cleared.Add((user, now));
            ForgetLoss(user);
            Changes++;
        }
        bool complete = true;
        foreach (long blamed in Blamed(conditions, active).Order())
        {
            // The budget belongs to the blamed player, time another player was blamed in the same pair never counts against it.
            if (HeldOf(blamed, now) < LossBudget)
            {
                continue;
            }

            long candidate = blamed;
            long? accuser = null;
            if (!conditions.Contains((blamed, null)))
            {
                (long a, long? b) = conditions.Where(c => c.B is long && (c.A == blamed || c.B == blamed)).OrderBy(c => c.A).ThenBy(c => c.B).First();
                long other = a == blamed ? b!.Value : a;
                // One sided silence names the accused, mutual silence falls to the tie rule.
                if (IsSilent(blamed, other, active))
                    candidate = SelectLoser(seed, blamed, other, connected, HealthyCounts(active), m_reports.Keys.ToHashSet());
                accuser = candidate == blamed ? other : blamed;
            }
            if (!connected.Contains(candidate))
            {
                RemovePlayer(candidate, connected, now);
                complete = false;
                break;
            }

            if (unkeyed != null && unkeyed.Contains(candidate))
            {
                RemovePlayer(candidate, connected, now);
                complete = false;
                break;
            }

            accused.Add(candidate);
            if (!m_confirming.TryGetValue(candidate, out Confirmation? confirm)) m_confirming[candidate] = confirm = new Confirmation();
            if (accuser is long by && confirm.Accusers.Add(by) && confirm.Start != null && m_reports.TryGetValue(by, out MatchRefereeReport? accusing))
                confirm.StartFrames.TryAdd(by, accusing.Frame);
            if (bridged == null || !bridged.Contains(candidate) || !confirm.Accusers.Any(bridged.Contains)) StartConfirmation(confirm, now);
            if (confirm.Start == null && confirm.Opened is DateTimeOffset opened && now - opened >= BridgeSetup) StartConfirmation(confirm, opened + BridgeSetup);
            if (confirm.Requested is (long, uint wanted) && m_reports.TryGetValue(candidate, out MatchRefereeReport? own) && own.Frame < wanted)
                confirm.BehindAt = now;
            if (confirm.Start is DateTimeOffset start && now - start >= ConfirmPeriod)
            {
                // The accuser still has a report lifetime to move after the answer arrived.
                if (confirm.Requested != null && confirm.RelayedAt is DateTimeOffset relayed && now - relayed < ReportLifetime) continue;
                // An accused that has not reached the requested frame answers later, up to one more period and a report lifetime after it got there.
                if (confirm.Requested != null && confirm.RelayedAt == null && now - start < ConfirmPeriod * 2
                    && confirm.BehindAt is DateTimeOffset behind && now - behind < ReportLifetime) continue;
                // A request goes stale once the accuser moved past it without an answer.
                bool waiting = confirm.Requested is (long waiter, uint waited) && !(m_highest.TryGetValue(waiter, out uint latest) && latest > waited);
                // A request older than the accused keeps is no evidence either way without a counter proof, the pair draws.
                if (waiting && confirm.Requested is (long asker, uint asked) && confirm.RelayedAt == null && m_highest.TryGetValue(candidate, out uint reached)
                    && (long)reached - asked > KeptFrames)
                    candidate = SelectLoser(seed, candidate, asker, connected, new Dictionary<long, int>(), m_reports.Keys.ToHashSet());
                // Advancing signed frames that never moved the accuser leave a junk sender and a frozen liar alike, the pair draws.
                else if (!waiting && !Delivered(confirm) && Proved(confirm) is long witness)
                    candidate = SelectLoser(seed, candidate, witness, connected, new Dictionary<long, int>(), m_reports.Keys.ToHashSet());
                RemovePlayer(candidate, connected, now);
                complete = false;
                break;
            }
        }
        // A confirmation ends without a removal once the loss of its player falls below the budget, a short delivery does not end it.
        if (complete)
        {
            foreach (long user in m_confirming.Keys.Where(user => !accused.Contains(user)
                && HeldOf(user, now) < LossBudget).ToArray())
                m_confirming.Remove(user);
        }
        return Removed;
    }

    private void RemovePlayer(long removed, IReadOnlySet<long> connected, DateTimeOffset now)
    {
        if (!m_removed.Add(removed)) return;
        Changes++;
        m_decisions.Add(new MatchRefereeDecision(removed, seed, now, connected.ToHashSet(), m_reports.Values.ToArray()));
        m_reports.Remove(removed);
        ForgetLoss(removed);
        ForgetConfirmation(removed);
    }

    // A confirmation that loses an accuser starts again from the evidence of those still in the match.
    private void ForgetConfirmation(long user)
    {
        m_confirming.Remove(user);
        foreach (long accused in m_confirming.Where(entry => entry.Value.Accusers.Contains(user)).Select(entry => entry.Key).ToArray())
            m_confirming.Remove(accused);
    }

    private void ExpireReports(HashSet<long> active, IReadOnlySet<long> connected, DateTimeOffset now)
    {
        foreach (long reporter in m_reports.Keys.ToArray())
        {
            MatchRefereeReport report = m_reports[reporter];
            if (!active.Contains(reporter) || !connected.Contains(reporter) || now < report.At || now - report.At > ReportLifetime)
            {
                m_reports.Remove(reporter);
            }
        }
    }

    private HashSet<(long A, long? B)> UpdateConditions(HashSet<long> active, IReadOnlySet<long> connected, DateTimeOffset now)
    {
        ExpireReports(active, connected, now);

        HashSet<(long A, long? B)> conditions = new();
        foreach (long target in active)
        {
            int silent = 0;
            int healthy = 0;
            foreach (long reporter in active)
            {
                if (reporter == target || !m_reports.TryGetValue(reporter, out MatchRefereeReport? report))
                {
                    continue;
                }
                MatchPeerHealth? peer = report.Peers.FirstOrDefault(p => p.UserId == target);
                if (peer != null)
                {
                    if (Accuses(report, peer, active)) silent++;
                    else if (IsHealthy(peer)) healthy++;
                }
            }

            // Only a player gone from the service can lose to silence reports alone, a two player match has no second witness.
            if (healthy == 0 && !connected.Contains(target) && (silent >= 2 || (active.Count == 2 && silent == 1)))
            {
                conditions.Add((target, null));
            }
        }

        long[] ids = active.Order().ToArray();
        for (int i = 0; i < ids.Length; i++)
        {
            for (int j = i + 1; j < ids.Length; j++)
            {
                (long A, long? B) pair = (ids[i], ids[j]);
                bool firstSilent = IsSilent(ids[i], ids[j], active);
                bool secondSilent = IsSilent(ids[j], ids[i], active);
                // A previously corroborated pair remains impaired while its disconnected endpoint cannot report.
                bool lostEndpoint = (!connected.Contains(ids[i]) && secondSilent && Blamed(ids[i]))
                    || (!connected.Contains(ids[j]) && firstSilent && Blamed(ids[j]));
                // Silence on one side only falls to the tie rule when more bystanders see the accused peer silent than delivering, or none report it.
                bool oneSided = firstSilent != secondSilent
                    && (firstSilent ? Uncontested(ids[j], ids[i], active) : Uncontested(ids[i], ids[j], active));
                if ((firstSilent && secondSilent) || lostEndpoint || oneSided)
                {
                    conditions.Add(pair);
                }
            }
        }

        // Until every connected player has reported to this copy a restored interval is not taken as ended.
        m_holding = now < m_holdUntil && active.Any(id => connected.Contains(id) && !(m_reports.TryGetValue(id, out MatchRefereeReport? report) && report.At >= m_restoredAt));
        HashSet<long> blamed = Blamed(conditions, active);
        foreach (((long a, long? b), LossTrack track) in m_loss.ToArray())
        {
            bool participants = active.Contains(a);
            // A fresh report of delivery from the player ends its interval even while held.
            bool delivered = active.Any(id => id != a && IsHealthy(id, a));
            if (!blamed.Contains(a) && (!m_holding || !participants || delivered) && track.Current is (DateTimeOffset start, DateTimeOffset seen))
            {
                // The silence lasted until the delivery a fresh report saw.
                DateTimeOffset end = m_reports.Values.Where(report => report.Reporter != a)
                    .SelectMany(report => report.Peers.Where(peer => peer.UserId == a && IsHealthy(peer)).Select(peer => report.At.AddMilliseconds(-peer.SilentMs)))
                    .Where(at => at > seen && at <= now).DefaultIfEmpty(seen).Max();
                track.Closed.Add((start, end));
                track.Current = null;
                Changes++;
            }
            if (track.Prune(now)) Changes++;
            if (track.Current == null && track.Closed.Count == 0) m_loss.Remove((a, b));
        }
        foreach (long user in blamed)
        {
            if (Track((user, null)).See(now, Onset(user, active, now))) Changes++;
        }
        return conditions;
    }

    // The players a condition blames: the silent player, each side of a pair that reports the other silent, or the endpoint gone from the service.
    private HashSet<long> Blamed(HashSet<(long A, long? B)> conditions, HashSet<long> active)
    {
        HashSet<long> blamed = new();
        foreach ((long a, long? b) in conditions)
        {
            if (b is not long other)
            {
                blamed.Add(a);
                continue;
            }
            if (IsSilent(a, other, active)) blamed.Add(other);
            if (IsSilent(other, a, active)) blamed.Add(a);
        }
        return blamed;
    }

    // A silence started when the reporter last heard the player, never before its previous report.
    private DateTimeOffset Onset(long user, HashSet<long> active, DateTimeOffset now) => m_reports.Values
        .SelectMany(report => report.Peers.Where(peer => peer.UserId == user && Accuses(report, peer, active))
            .Select(peer => Max(report.At.AddMilliseconds(-peer.SilentMs), report.Previous ?? report.At)))
        .DefaultIfEmpty(now).Min();

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private bool Exhausted(long user, DateTimeOffset now) => m_cleared.Count(entry => entry.Accused == user && now - entry.At < ClearWindow) >= MaxClears;

    private TimeSpan HeldOf(long user, DateTimeOffset now) => m_loss.TryGetValue((user, null), out LossTrack? track) ? track.Held(now) : TimeSpan.Zero;

    private bool Blamed(long user) => m_loss.TryGetValue((user, null), out LossTrack? track) && track.Current != null;

    private LossTrack Track((long A, long? B) key)
    {
        if (!m_loss.TryGetValue(key, out LossTrack? track)) m_loss[key] = track = new LossTrack();
        return track;
    }

    private void ForgetLoss(long user)
    {
        foreach ((long a, long? b) in m_loss.Keys.ToArray())
        {
            if (a == user || b == user) m_loss.Remove((a, b));
        }
    }

    public sealed record LossInterval(long A, long? B, DateTimeOffset Start, DateTimeOffset End, bool Open);

    private sealed class LossTrack
    {
        public readonly List<(DateTimeOffset Start, DateTimeOffset End)> Closed = new();
        // The running interval ends at its last observation, so a gap in reports never counts as held time.
        public (DateTimeOffset Start, DateTimeOffset Seen)? Current;

        // Returns true when a new interval starts, an extension of the running one is no change worth storing.
        public bool See(DateTimeOffset now, DateTimeOffset onset)
        {
            if (Current is (DateTimeOffset start, DateTimeOffset seen) && now >= seen && now - seen <= ReportLifetime)
            {
                Current = (start, now);
                return false;
            }
            if (Current is (DateTimeOffset oldStart, DateTimeOffset oldSeen)) Closed.Add((oldStart, oldSeen));
            // An interval never reaches back into one already counted.
            DateTimeOffset begin = onset < now ? onset : now;
            foreach ((DateTimeOffset _, DateTimeOffset end) in Closed) if (end > begin) begin = end < now ? end : now;
            Current = (begin, now);
            return true;
        }

        public bool Prune(DateTimeOffset now) => Closed.RemoveAll(interval => interval.End < now - LossWindow) != 0;

        public TimeSpan Held(DateTimeOffset now)
        {
            DateTimeOffset from = now - LossWindow;
            TimeSpan held = TimeSpan.Zero;
            foreach ((DateTimeOffset start, DateTimeOffset end) in Current is (DateTimeOffset s, DateTimeOffset e) ? Closed.Append((s, e)) : Closed)
            {
                DateTimeOffset begin = start > from ? start : from;
                DateTimeOffset finish = end < now ? end : now;
                if (finish > begin) held += finish - begin;
            }
            return held;
        }

        public IEnumerable<LossInterval> Intervals(long a, long? b) => Closed.Select(interval => new LossInterval(a, b, interval.Start, interval.End, false))
            .Concat(Current is (DateTimeOffset start, DateTimeOffset seen) ? [new LossInterval(a, b, start, seen, true)] : []);
    }

    // Delivery alone decides health, a link reported down while gameplay still arrives over a bridge or router is healthy.
    private static bool IsHealthy(MatchPeerHealth peer) => peer.SilentMs < SilenceThresholdMs;

    // A common lockstep stall makes silence alone ambiguous unless another peer is demonstrably healthy.
    private static bool IsSilent(MatchRefereeReport report, MatchPeerHealth peer, HashSet<long> active) =>
        peer.SilentMs >= SilenceThresholdMs && !report.Refuted.Contains(peer.UserId) && (active.Count == 2
            || report.Peers.Any(other => other.UserId != peer.UserId && active.Contains(other.UserId) && IsHealthy(other)));

    private bool IsSilent(long reporter, long target, HashSet<long> active) =>
        m_reports.TryGetValue(reporter, out MatchRefereeReport? report)
        && report.Peers.FirstOrDefault(peer => peer.UserId == target) is MatchPeerHealth peer
        && Accuses(report, peer, active);

    // Blame follows the stall to its cause: a peer stuck on an earlier frame waiting for someone else is not the cause of this silence.
    private bool Accuses(MatchRefereeReport report, MatchPeerHealth peer, HashSet<long> active) =>
        IsSilent(report, peer, active) && !Trails(report)
        && !(m_confirming.TryGetValue(peer.UserId, out Confirmation? confirm) && confirm.Discredited.Contains(report.Reporter)) && !(m_reports.TryGetValue(peer.UserId, out MatchRefereeReport? target)
            && target.Frame < report.Frame && IsStuck(target, active));

    // A reporter whose frame trails the match by more than the run ahead is not stuck in it, its silence claims are false.
    // The lead counts only when two reporters nobody reports silent show it, an accused or lone inflated frame never does.
    private bool Trails(MatchRefereeReport report) => m_reports.Values.Count(other => other.Reporter != report.Reporter
        && !ReportedSilent(other.Reporter)
        && (long)other.Frame - report.Frame > MaxRunAheadFrames + LogicFramesPerSecond * Math.Abs((other.At - report.At).TotalSeconds)) >= 2;

    private bool ReportedSilent(long user) =>
        m_reports.Values.Any(report => report.Peers.Any(peer => peer.UserId == user && peer.SilentMs >= SilenceThresholdMs));

    private static bool IsStuck(MatchRefereeReport report, HashSet<long> active) =>
        report.Peers.Any(peer => active.Contains(peer.UserId) && IsSilent(report, peer, active));

    private bool Uncontested(long target, long accuser, HashSet<long> active)
    {
        int silent = 0;
        int healthy = 0;
        foreach (long reporter in active)
        {
            if (reporter == target || reporter == accuser) continue;
            if (IsSilent(reporter, target, active)) silent++;
            // A bystander stuck on a later frame waits on the accuser and cannot see what the accuser waits on.
            else if (IsHealthy(reporter, target) && !(m_reports.TryGetValue(reporter, out MatchRefereeReport? bystander)
                && m_reports.TryGetValue(accuser, out MatchRefereeReport? accusing) && bystander.Frame > accusing.Frame && IsStuck(bystander, active)))
                healthy++;
        }
        return silent > healthy || (silent == 0 && healthy == 0);
    }

    private Dictionary<long, int> HealthyCounts(HashSet<long> active) => active.ToDictionary(id => id,
        id => active.Count(peer => peer != id && IsHealthy(id, peer) && IsHealthy(peer, id)));

    private bool IsHealthy(long reporter, long target) =>
        m_reports.TryGetValue(reporter, out MatchRefereeReport? report)
        && report.Peers.Any(p => p.UserId == target && IsHealthy(p));

    public static long SelectLoser(long matchSeed, long a, long b, IReadOnlySet<long> connected,
        IReadOnlyDictionary<long, int> healthyLinks, IReadOnlySet<long>? reporting = null)
    {
        if (connected.Contains(a) != connected.Contains(b)) return connected.Contains(a) ? b : a;
        // A connected player that sends no reports loses to one that does.
        if (reporting != null && reporting.Contains(a) != reporting.Contains(b)) return reporting.Contains(a) ? b : a;
        int aLinks = healthyLinks.GetValueOrDefault(a);
        int bLinks = healthyLinks.GetValueOrDefault(b);
        if (aLinks != bLinks) return aLinks < bLinks ? a : b;

        // The match seed produces a stable draw independent of slot and report order.
        long low = Math.Min(a, b);
        long high = Math.Max(a, b);
        Span<byte> seed = stackalloc byte[24];
        BinaryPrimitives.WriteInt64LittleEndian(seed, matchSeed);
        BinaryPrimitives.WriteInt64LittleEndian(seed[8..], low);
        BinaryPrimitives.WriteInt64LittleEndian(seed[16..], high);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(seed, hash);
        return (hash[0] & 1) == 0 ? low : high;
    }
}
