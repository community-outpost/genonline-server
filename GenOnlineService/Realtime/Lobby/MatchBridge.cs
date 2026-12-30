using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace GenOnlineService.Realtime;

public sealed record MatchBridgePeer(
    [property: JsonPropertyName("peerId")] long PeerId,
    [property: JsonPropertyName("attempt")] int Attempt);

public sealed record MatchBridgeChange(long Low, long High, int Attempt, bool Opened);

// All table operations are serialized by the owning lobby gate.
public sealed class MatchBridgeTable
{
    private sealed class Bridge(int attempt)
    {
        internal readonly int Attempt = attempt;
        internal DateTimeOffset? LowReady;
        internal DateTimeOffset? HighReady;
    }

    private static readonly TimeSpan ReadyLifetime = TimeSpan.FromSeconds(5);
    public const int BridgeSilenceMs = 3000;
    private static readonly DateTimeOffset AttemptEpoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<(long Low, long High), Bridge> m_open = new();
    private int m_nextAttempt;
    // Attempts up to this value were issued before this table, a client still holding one asks for a new bridge.
    private readonly int m_firstAttempt;
    public long Revision { get; private set; }
    public int NextAttempt => m_nextAttempt;

    public MatchBridgeTable(long revision = 0, int nextAttempt = 0)
    {
        Revision = revision;
        m_nextAttempt = m_firstAttempt = nextAttempt;
    }

    // Counters start at a time based value, so a copy without the stored table never reissues an attempt or revision.
    public static MatchBridgeTable StartingAt(DateTimeOffset now, long revision = 0, int nextAttempt = 0) => new(
        Math.Max(revision, now.ToUnixTimeMilliseconds() * 1000),
        Math.Max(nextAttempt, (int)Math.Clamp((now - AttemptEpoch).Ticks / TimeSpan.TicksPerSecond * 4, 0, Int32.MaxValue / 2)));

    public void Restore(long a, long b, int attempt) => m_open[Key(a, b)] = new Bridge(attempt);

    public IEnumerable<MatchBridgeChange> Open => m_open.OrderBy(pair => pair.Key)
        .Select(pair => new MatchBridgeChange(pair.Key.Low, pair.Key.High, pair.Value.Attempt, true));

    private static (long Low, long High) Key(long a, long b) => (Math.Min(a, b), Math.Max(a, b));

    public IReadOnlyList<MatchBridgeChange> Update(long reporter, IReadOnlyList<MatchPeerHealth> peers,
        IReadOnlySet<long> active, IReadOnlySet<long> connected, DateTimeOffset now, IReadOnlySet<long>? observers = null)
    {
        if (!active.Contains(reporter) || !connected.Contains(reporter)) return [];
        List<MatchBridgeChange> changes = new();
        foreach ((long low, long high) in m_open.Keys.ToArray())
        {
            if (!active.Contains(low) || !active.Contains(high) || !connected.Contains(low) || !connected.Contains(high))
                Close((low, high), changes);
        }

        HashSet<long> observed = peers.Where(p => active.Contains(p.UserId)).Select(p => p.UserId).ToHashSet();
        foreach (var (key, bridge) in m_open)
        {
            if (key.Low == reporter && !observed.Contains(key.High)) bridge.LowReady = null;
            if (key.High == reporter && !observed.Contains(key.Low)) bridge.HighReady = null;
        }

        foreach (MatchPeerHealth peer in peers)
        {
            if (peer.UserId == reporter || !active.Contains(peer.UserId) || !connected.Contains(peer.UserId)) continue;
            (long Low, long High) key = Key(reporter, peer.UserId);
            if (m_open.TryGetValue(key, out Bridge? bridge))
            {
                DateTimeOffset? ready = peer.BridgeAttempt == bridge.Attempt && peer.RouteReady ? now : null;
                if (reporter == key.Low) bridge.LowReady = ready;
                else bridge.HighReady = ready;
                if (bridge.LowReady is DateTimeOffset low && bridge.HighReady is DateTimeOffset high
                    && now >= low && now >= high && now - low <= ReadyLifetime && now - high <= ReadyLifetime)
                    Close(key, changes);
                continue;
            }

            // A bridge opens when gameplay stops arriving, a link reported down that still delivers over a relay or router needs none.
            // Silence on every link is ambiguous while the simulation is stalled.
            // An observer never decides whether two players get a bridge.
            bool playersOnly = observers != null && !observers.Contains(reporter) && !observers.Contains(peer.UserId);
            HashSet<long> judged = playersOnly ? active.Where(id => !observers!.Contains(id)).ToHashSet() : active.ToHashSet();
            bool distinctLoss = peer.SilentMs >= BridgeSilenceMs && (judged.Count == 2 || peers.Any(other =>
                other.UserId != peer.UserId && judged.Contains(other.UserId) && other.SilentMs < MatchRefereeBoard.SilenceThresholdMs));
            if (!distinctLoss || peer.BridgeAttempt > m_firstAttempt || m_nextAttempt == Int32.MaxValue) continue;
            OpenBridge(key, changes);
        }
        return changes;
    }

    // Opens the pair for the referee to watch what an accused player delivers.
    public IReadOnlyList<MatchBridgeChange> Ensure(long a, long b)
    {
        List<MatchBridgeChange> changes = new();
        if (a != b && !m_open.ContainsKey(Key(a, b)) && m_nextAttempt != Int32.MaxValue) OpenBridge(Key(a, b), changes);
        return changes;
    }

    private void OpenBridge((long Low, long High) key, List<MatchBridgeChange> changes)
    {
        int attempt = ++m_nextAttempt;
        m_open.Add(key, new Bridge(attempt));
        Revision++;
        changes.Add(new MatchBridgeChange(key.Low, key.High, attempt, true));
    }

    private void Close((long Low, long High) key, List<MatchBridgeChange> changes)
    {
        if (!m_open.Remove(key, out Bridge? bridge)) return;
        Revision++;
        changes.Add(new MatchBridgeChange(key.Low, key.High, bridge.Attempt, false));
    }

    public IReadOnlyList<MatchBridgePeer> For(long user) => m_open
        .Where(pair => pair.Key.Low == user || pair.Key.High == user)
        .Select(pair => new MatchBridgePeer(pair.Key.Low == user ? pair.Key.High : pair.Key.Low, pair.Value.Attempt))
        .OrderBy(peer => peer.PeerId).ToArray();

    public bool IsOpen(long a, long b) => m_open.ContainsKey(Key(a, b));
    public int AttemptFor(long a, long b) => m_open.TryGetValue(Key(a, b), out Bridge? bridge) ? bridge.Attempt : 0;

    public bool IsOpen(long a, long b, int attempt) =>
        m_open.TryGetValue(Key(a, b), out Bridge? bridge) && bridge.Attempt == attempt;

    public IReadOnlyList<MatchBridgeChange> Remove(long user)
    {
        List<MatchBridgeChange> changes = new();
        foreach ((long low, long high) in m_open.Keys.Where(key => key.Low == user || key.High == user).ToArray())
            Close((low, high), changes);
        return changes;
    }

    public IReadOnlyList<MatchBridgeChange> Clear()
    {
        List<MatchBridgeChange> changes = new();
        foreach ((long low, long high) in m_open.Keys.ToArray()) Close((low, high), changes);
        return changes;
    }
}

public sealed class MatchBridgeRelay
{
    public const int MaxPayload = 16 * 1024;
    private const int ByteBurst = 512 * 1024;
    private const int BytesPerSecond = 256 * 1024;
    private const int PacketBurst = 256;
    private const int PacketsPerSecond = 128;

    private sealed class Budget(DateTimeOffset now)
    {
        internal DateTimeOffset At = now;
        internal double Bytes = ByteBurst;
        internal double Packets = PacketBurst;
    }

    private static readonly ILogger s_log = AppLog.For(typeof(MatchBridgeRelay));
    private readonly object m_gate = new();
    private readonly Dictionary<long, Budget> m_budgets = new();
    private readonly Channel<Func<Task>> m_queue = Channel.CreateBounded<Func<Task>>(new BoundedChannelOptions(64)
    {
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private int m_running;
    private int m_closed;

    public bool TryEnqueue(long from, int bytes, DateTimeOffset now, Func<Task> send)
    {
        if (bytes <= 0 || bytes > MaxPayload) return false;
        lock (m_gate)
        {
            if (Volatile.Read(ref m_closed) != 0) return false;
            if (!m_budgets.TryGetValue(from, out Budget? budget))
            {
                if (m_budgets.Count == 2) return false;
                m_budgets[from] = budget = new Budget(now);
            }
            if (now > budget.At)
            {
                double elapsed = (now - budget.At).TotalSeconds;
                budget.Bytes = Math.Min(ByteBurst, budget.Bytes + elapsed * BytesPerSecond);
                budget.Packets = Math.Min(PacketBurst, budget.Packets + elapsed * PacketsPerSecond);
                budget.At = now;
            }
            if (budget.Bytes < bytes || budget.Packets < 1 || !m_queue.Writer.TryWrite(send)) return false;
            budget.Bytes -= bytes;
            budget.Packets--;
            if (Interlocked.CompareExchange(ref m_running, 1, 0) == 0)
            {
                // The drain outlives the caller, so it must not inherit the lobby gate flag of the Debug reentrancy guard.
                using (ExecutionContext.SuppressFlow()) _ = Task.Run(DrainAsync);
            }
            return true;
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            while (m_queue.Reader.TryRead(out Func<Task>? send))
            {
                if (Volatile.Read(ref m_closed) != 0) continue;
                try { await send(); }
                catch (Exception ex) { s_log.LogWarning(ex, "Match bridge forwarding failed"); }
            }
            Interlocked.Exchange(ref m_running, 0);
            if (!m_queue.Reader.TryPeek(out _) || Interlocked.CompareExchange(ref m_running, 1, 0) != 0) return;
        }
    }

    public void Close()
    {
        lock (m_gate)
        {
            if (Interlocked.Exchange(ref m_closed, 1) != 0) return;
            m_queue.Writer.TryComplete();
            while (m_queue.Reader.TryRead(out _)) { }
        }
    }
}
