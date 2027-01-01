using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

// Drives the referee through the lobby, which owns the roster, the versions and the live state
[Collection(RestoredMatchMembershipCollection.Name)]
public class MatchRefereeLobbyTests : IDisposable
{
    private const long LobbyID = 98100;
    private const long MatchID = 1986594543617;
    private static readonly int Budget = (int)MatchRefereeBoard.LossBudget.TotalSeconds;
    // A connected player is removed only after the confirmation on top of the budget.
    private static readonly int Confirmed = Budget + (int)MatchRefereeBoard.ConfirmPeriod.TotalSeconds;
    // A bridge without traffic starts the confirmation after this delay.
    private static readonly int Setup = (int)MatchRefereeBoard.BridgeSetup.TotalSeconds;
    private const int ObserverSide = -2;

    private static readonly FieldInfo s_Sockets = typeof(SessionRegistry).GetField("m_dictWebsockets", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_Board = typeof(Lobby).GetField("m_matchReferee", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly ConcurrentDictionary<long, UserSession> m_sessions = SessionRegistry.Shared.GetUserDataCache().GetOrAdd(EUserSessionType.GameClient, _ => new ConcurrentDictionary<long, UserSession>());
    private readonly ConcurrentDictionary<long, RealtimeConnection> m_sockets = ((ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)s_Sockets.GetValue(SessionRegistry.Shared)!)[EUserSessionType.GameClient];
    private readonly HashSet<long> m_users = new();
    private readonly SteppedClock m_clock = new();
    // The match key pair of each test player, made from its user id.
    private static Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters PrivateKey(long user)
    {
        byte[] seed = new byte[32];
        BitConverter.GetBytes(user).CopyTo(seed, 0);
        return new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(seed, 0);
    }
    private static byte[] PublicKey(long user) => PrivateKey(user).GeneratePublicKey().GetEncoded();
    private static string PublicKeyText(long user) => Convert.ToBase64String(PublicKey(user));
    private uint m_frame;
    private readonly Dictionary<long, uint> m_frames = new();
    private readonly List<(long UserID, string Method)> m_events = new();

    public void Dispose()
    {
        foreach (long user in m_users)
        {
            m_sessions.TryRemove(user, out _);
            m_sockets.TryRemove(user, out _);
        }
    }

    private sealed class SteppedClock : TimeProvider
    {
        // Far enough ahead that the time based bridge counters follow this clock and not the wall clock
        private DateTimeOffset m_now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => m_now;
        public override long GetTimestamp() => m_now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan by) => m_now += by;
    }

    private static LobbyLive Live(params (long User, int Side)[] seats) => new()
    {
        Id = LobbyID,
        Owner = seats[0].User,
        State = (int)ELobbyState.INGAME,
        Type = (int)ELobbyType.CustomGame,
        MatchId = MatchID,
        AllowObservers = true,
        StartPhase = "none",
        EverMembers = seats.Select(seat => seat.User).ToList(),
        Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
        {
            SlotIndex = index,
            SlotState = (int)(index < seats.Length ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_CLOSED),
            UserId = index < seats.Length ? seats[index].User : -1,
            Side = index < seats.Length ? seats[index].Side : -1,
            Color = index,
            Team = index,
            StartPosition = index,
            JoinSequence = index < seats.Length ? index + 1 : 0
        }).ToList()
    };

    private Lobby Restore(LobbyLive live)
    {
        Lobby lobby = ProbeServices.LobbyOf(live);
        lobby.Clock = m_clock;
        lobby.GameClientOf = member => InGameDepartureTests.Recorder.For(member.UserID, m_events);
        return lobby;
    }

    private async Task<Lobby> StartAsync(int version, params (long User, int Side)[] seats)
    {
        Lobby lobby = Restore(Live(seats));
        foreach ((long user, _) in seats) Connect(lobby, user, version);
        await lobby.InitializeMatchRefereeAsync();
        return lobby;
    }

    private RealtimeConnection Connect(Lobby lobby, long user, int version)
    {
        m_users.Add(user);
        if (!m_sessions.TryGetValue(user, out UserSession? session))
        {
            session = new UserSession(user, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);
            m_sessions[user] = session;
        }
        lobby.SeatLocked(session);
        HubConnectionContext context = new(new DefaultConnectionContext($"referee-{user}-{Guid.NewGuid():N}"), new HubConnectionContextOptions(), NullLoggerFactory.Instance);
        RealtimeConnection connection = new(context, EUserSessionType.GameClient, user, session);
        m_sockets[user] = connection;
        MatchRefereeCapabilities.Set(connection, version);
        MatchRefereeCapabilities.SetKey(connection, PublicKey(user));
        return connection;
    }

    private void Disconnect(long user) => m_sockets.TryRemove(user, out _);

    // A reporter that waits on a silent peer stays on its frame like a lockstep client.
    private Task<MatchRefereeDelivery?> ReportAsync(Lobby lobby, long user, params MatchPeerHealth[] peers)
    {
        uint frame = peers.Any(peer => peer.SilentMs >= MatchRefereeBoard.SilenceThresholdMs) && m_frames.TryGetValue(user, out uint stuck) ? stuck : m_frame;
        m_frames[user] = frame;
        return ReportAtFrameAsync(lobby, user, frame, peers);
    }

    private async Task<MatchRefereeDelivery?> ReportAtFrameAsync(Lobby lobby, long user, uint frame, params MatchPeerHealth[] peers)
    {
        if (!m_sockets.TryGetValue(user, out RealtimeConnection? connection)) return null;
        return await lobby.ReportMatchHealthAsync(m_sessions[user], connection,
            new ReportMatchHealthRequest { MatchId = (long)MatchID, Frame = frame, Peers = peers });
    }

    private void Tick()
    {
        m_clock.Advance(TimeSpan.FromSeconds(1));
        m_frame++;
    }

    private static readonly FieldInfo s_Bridges = typeof(Lobby).GetField("m_matchBridges", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static MatchBridgeTable Bridges(Lobby lobby) => (MatchBridgeTable)s_Bridges.GetValue(lobby)!;

    private static IReadOnlyList<long> Removed(Lobby lobby) => ((MatchRefereeBoard?)s_Board.GetValue(lobby))?.Removed ?? [];

    private static MatchPeerHealth Ok(long user) => new() { UserId = user };

    // Gameplay from the peer stops long enough to open a bridge.
    private Task OpenBridgeAsync(Lobby lobby) => ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, SilentMs = MatchBridgeTable.BridgeSilenceMs }, Ok(98103));
    private static MatchPeerHealth Silent(long user) => new() { UserId = user, SilentMs = 5000, LinkDown = true };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task APairThatStillDeliversOverABridgeOrRouterIsNeverRemoved(int version)
    {
        Lobby lobby = await StartAsync(version, (98101, 0), (98102, 1), (98103, 2));
        int attempt = 0;
        for (int second = 0; second <= 90; second++)
        {
            MatchPeerHealth Routed(long user) => new() { UserId = user, LinkDown = true, BridgeAttempt = attempt };
            MatchRefereeDelivery? delivery = await ReportAsync(lobby, 98101, Routed(98102), Ok(98103));
            attempt = delivery?.Notices.SelectMany(notice => notice.Event.Bridges).FirstOrDefault()?.Attempt ?? attempt;
            await ReportAsync(lobby, 98102, Routed(98101), Ok(98103));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102));
            Tick();
        }
        Assert.Empty(Removed(lobby));
        Assert.Equal(0, attempt);
    }

    [Fact]
    public async Task AColludingPlayerAndObserverCannotRemoveAConnectedPlayer()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2), (98109, ObserverSide));
        for (int second = 0; second <= 90; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98109));
            await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
            await ReportAsync(lobby, 98102, Ok(98101), Ok(98103), Ok(98109));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Ok(98109));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ASplitBystanderVoteProtectsTheAccusedPlayer()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2), (98104, 3));
        for (int second = 0; second <= 90; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98104));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103), Ok(98104));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Ok(98104));
            await ReportAsync(lobby, 98104, Ok(98101), Ok(98102), Ok(98103));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task AnObserverIsNeverRemoved()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2), (98109, ObserverSide));
        Disconnect(98109);
        for (int second = 0; second <= 90; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Ok(98103), Silent(98109));
            await ReportAsync(lobby, 98102, Ok(98101), Ok(98103), Silent(98109));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Silent(98109));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    // Two players remove the third one while an observer watches.
    private async Task<Lobby> RemoveWatchedPlayerAsync(int observerVersion = 1)
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2), (98109, ObserverSide));
        MatchRefereeCapabilities.Set(m_sockets[98109], observerVersion);
        Disconnect(98103);
        for (int second = 0; second <= Budget; second++)
        {
            if (Removed(lobby).Count == 0)
                Assert.Null(await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103)));
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98109));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103), Ok(98109));
            Tick();
        }
        Assert.Equal([98103L], Removed(lobby));
        return lobby;
    }

    [Fact]
    public async Task AnObserverHearsARemovalUntilItDroppedThePlayer()
    {
        Lobby lobby = await RemoveWatchedPlayerAsync();
        MatchRefereeDelivery? delivery = await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
        MatchRefereeNotice notice = Assert.Single(delivery!.Notices);
        Assert.Equal(98109, notice.Session.m_UserID);
        Assert.Equal((long)MatchID, notice.Event.MatchId);
        Assert.Equal([98103L], notice.Event.Removed);
        Assert.Null(await ReportAsync(lobby, 98109, Ok(98101), Ok(98102)));
    }

    [Fact]
    public async Task AnObserverThatLosesOnlyThePlayersKeepsItsOwnTimers()
    {
        Lobby lobby = await RemoveWatchedPlayerAsync();
        Assert.Null(await ReportAsync(lobby, 98109, Silent(98101), Silent(98102)));
        Assert.Equal([98103L], Removed(lobby));
    }

    [Fact]
    public async Task AnObserverHearsARemovalAfterARestart()
    {
        Lobby restored = Restore(RoundTrip(await RemoveWatchedPlayerAsync()));
        Connect(restored, 98109, 1);
        MatchRefereeDelivery? delivery = await ReportAsync(restored, 98109, Ok(98101), Ok(98102), Silent(98103));
        Assert.Equal([98103L], Assert.Single(delivery!.Notices).Event.Removed);
    }

    [Fact]
    public async Task OnlyACurrentObserverOfTheMatchHearsARemoval()
    {
        Lobby lobby = await RemoveWatchedPlayerAsync();
        RealtimeConnection old = m_sockets[98109];
        Connect(lobby, 98109, 1);
        ReportMatchHealthRequest request = new() { MatchId = (long)MatchID, Frame = m_frame, Peers = [Silent(98103)] };
        Assert.Null(await lobby.ReportMatchHealthAsync(m_sessions[98109], old, request));
        Lobby other = Restore(Live((98110, 0)));
        Connect(other, 98110, 1);
        Assert.Null(await ReportAsync(lobby, 98110, Silent(98103)));
    }

    [Fact]
    public async Task AnObserverWithoutARefereeVersionHearsNothing()
    {
        Lobby lobby = await RemoveWatchedPlayerAsync(observerVersion: 0);
        Assert.Null(await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103)));
    }

    private Task<Lobby> StartWatchedAsync() => StartAsync(2, (98101, 0), (98102, 1), (98103, 2), (98109, ObserverSide));

    private static MatchPeerHealth OnBridge(Lobby lobby, long self, long peer, bool ready = false) =>
        new() { UserId = peer, BridgeAttempt = Bridges(lobby).AttemptFor(self, peer), RouteReady = ready };

    private static bool MayRelay(Lobby lobby, long from, long to, RealtimeConnection source) =>
        (bool)typeof(Lobby).GetMethod("BridgeAuthorizedLocked", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(lobby, [(long)MatchID, from, to, Bridges(lobby).AttemptFor(from, to), source, null, null])!;

    [Theory]
    [InlineData(98109, 98103)]
    [InlineData(98103, 98109)]
    public async Task AnObserverAndAPlayerThatLoseEachOtherGetABridge(long reporter, long lost)
    {
        Lobby lobby = await StartWatchedAsync();
        MatchRefereeDelivery? delivery = await ReportAsync(lobby, reporter, Ok(98101), Ok(98102), Silent(lost));
        int attempt = Bridges(lobby).AttemptFor(98103, 98109);
        Assert.True(attempt > 0);
        foreach (long user in new[] { reporter, lost })
            Assert.Equal(attempt, Assert.Single(EventFor(delivery, user)!.Bridges!).Attempt);
        Assert.Contains((98109L, "StartSignalling"), m_events);
        Assert.Contains((98103L, "StartSignalling"), m_events);
        Assert.True(MayRelay(lobby, 98103, 98109, m_sockets[98103]));
        Assert.True(MayRelay(lobby, 98109, 98103, m_sockets[98109]));

        // Reports of the others keep the bridge open.
        await ReportAsync(lobby, 98101, Ok(98102), Ok(98103), Ok(98109));
        Assert.Equal(attempt, Bridges(lobby).AttemptFor(98103, 98109));
    }

    [Fact]
    public async Task ABridgeToAnObserverClosesOnceBothHaveARoute()
    {
        Lobby lobby = await StartWatchedAsync();
        await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
        await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), OnBridge(lobby, 98109, 98103, ready: true));
        MatchRefereeDelivery? delivery = await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), OnBridge(lobby, 98103, 98109, ready: true));
        Assert.Empty(Bridges(lobby).Open);
        Assert.Empty(EventFor(delivery, 98109)!.Bridges!);
        Assert.Empty(EventFor(delivery, 98103)!.Bridges!);
    }

    [Fact]
    public async Task AnObserverThatMissedABridgeChangeHearsItAgain()
    {
        Lobby lobby = await StartWatchedAsync();
        await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Silent(98109));
        MatchRefereeDelivery? delivery = await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Ok(98103));
        Assert.Single(EventFor(delivery, 98109)!.Bridges!);
        Assert.Null(await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), OnBridge(lobby, 98109, 98103)));
    }

    [Fact]
    public async Task ABridgedObserverHasNoSayInARemoval()
    {
        Lobby lobby = await StartWatchedAsync();
        for (int second = 0; second <= 120; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98109));
            await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
            await ReportAsync(lobby, 98102, Ok(98101), Ok(98103), Ok(98109));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Ok(98109));
            Tick();
        }
        Assert.True(Bridges(lobby).IsOpen(98103, 98109));
        await SendBridgedAsync(lobby, 98103, 98109, Proof(98103, 2, 700));
        Assert.Null(VerifiedFrame(lobby, 98103, 98109));
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task AnObserverDoesNotChangeWhenPlayersGetABridge()
    {
        Lobby lobby = await StartWatchedAsync();
        await ReportAsync(lobby, 98101, Silent(98102), Silent(98103), Ok(98109));
        Assert.Empty(Bridges(lobby).Open);
        Lobby duel = await StartAsync(2, (98101, 0), (98102, 1), (98109, ObserverSide));
        await ReportAsync(duel, 98101, Silent(98102), Silent(98109));
        Assert.True(Bridges(duel).IsOpen(98101, 98102));
    }

    [Theory]
    [InlineData("left")]
    [InlineData("version")]
    [InlineData("player version")]
    [InlineData("offline")]
    public async Task OnlyASeatedCurrentObserverGetsABridge(string kind)
    {
        Lobby lobby = await StartWatchedAsync();
        if (kind == "left")
        {
            LobbyLive live = Live((98101, 0), (98102, 1), (98103, 2));
            live.EverMembers!.Add(98109);
            lobby = Restore(live);
            foreach (long user in new[] { 98101L, 98102L, 98103L }) Connect(lobby, user, 2);
            await lobby.InitializeMatchRefereeAsync();
        }
        if (kind == "version") MatchRefereeCapabilities.Set(m_sockets[98109], 1);
        if (kind == "player version")
        {
            lobby = Restore(Live((98101, 0), (98102, 1), (98103, 2), (98109, ObserverSide)));
            foreach (long user in new[] { 98101L, 98102L, 98103L }) Connect(lobby, user, user == 98101 ? 0 : 2);
            Connect(lobby, 98109, 2);
            await lobby.InitializeMatchRefereeAsync();
        }
        if (kind == "offline") Disconnect(98109);
        await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
        await ReportAsync(lobby, 98103, Ok(98101), Ok(98102), Silent(98109));
        Assert.Empty(Bridges(lobby).Open);
    }

    [Fact]
    public async Task ARemovalClosesTheBridgeOfTheObserver()
    {
        Lobby lobby = await StartWatchedAsync();
        await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
        Assert.True(Bridges(lobby).IsOpen(98103, 98109));
        Disconnect(98103);
        for (int second = 0; second <= Budget; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98109));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103), Ok(98109));
            Tick();
        }
        Assert.Equal([98103L], Removed(lobby));
        MatchRefereeDelivery? delivery = await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103));
        Assert.Equal([98103L], EventFor(delivery, 98109)!.Removed);
        Assert.Empty(EventFor(delivery, 98109)!.Bridges!);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task AVoteNeedsTheSeatedObserverWhileItIsConnected(bool observerVotes, bool observerGone, bool removed)
    {
        Lobby lobby = await StartWatchedAsync();
        MatchPeerHealth vote = Silent(98103) with { Voted = true };
        Disconnect(98103);
        if (observerGone) Disconnect(98109);
        await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), observerVotes ? vote : Silent(98103));
        await ReportAsync(lobby, 98101, Ok(98102), vote, Ok(98109));
        await ReportAsync(lobby, 98102, Ok(98101), vote, Ok(98109));
        Assert.Equal(removed ? [98103L] : [], Removed(lobby));
    }

    [Fact]
    public async Task AnObserverAloneCannotVoteAPlayerOut()
    {
        Lobby lobby = await StartWatchedAsync();
        Disconnect(98103);
        for (int second = 0; second < 30; second++)
        {
            await ReportAsync(lobby, 98109, Ok(98101), Ok(98102), Silent(98103) with { Voted = true });
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103), Ok(98109));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103), Ok(98109));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task VersionTogglingAndReconnectsKeepTimersAndBridges(int version)
    {
        Lobby lobby = await StartAsync(version, (98101, 0), (98102, 1), (98103, 2));
        await OpenBridgeAsync(lobby);
        Disconnect(98103);
        for (int second = 0; second < Budget; second++)
        {
            if (second == 20) MatchRefereeCapabilities.Set(m_sockets[98101], 0);
            if (second == 30) Connect(lobby, 98102, 0);
            await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, LinkDown = true, BridgeAttempt = Bridges(lobby).AttemptFor(98101, 98102) }, Silent(98103));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103));
            Assert.Empty(Removed(lobby));
            Tick();
        }
        await ReportAsync(lobby, 98101, Ok(98102), Silent(98103));
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
        Assert.Equal(version == 2, Bridges(lobby).IsOpen(98101, 98102));
    }

    [Fact]
    public async Task ACrashedPlayerInTheOneVersusOneLeftAfterAQuitIsRemovedAfterTheLossBudget()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        Assert.NotNull(await lobby.RemoveMemberAsync(98103, voluntary: true));
        Disconnect(98102);
        for (int second = 0; second < Budget; second++)
        {
            await ReportAsync(lobby, 98101, Silent(98102));
            Assert.DoesNotContain(98102L, Removed(lobby));
            Tick();
        }
        await ReportAsync(lobby, 98101, Silent(98102));
        Assert.Equal(new long[] { 98102, 98103 }, Removed(lobby));
    }

    [Fact]
    public async Task ALeaveForwardedByAHandoverOrdersThePlayerOut()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        Disconnect(98103);
        m_sessions[98103].Retire();
        Assert.True(await lobby.DropRestoredMemberAsync(98103, voluntary: true));
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    [Fact]
    public async Task ALeaveThatArrivedBeforeTheHandedLobbyOrdersThePlayerOut()
    {
        Lobby lobby = RestoreWithPairTimer(connect: false);
        lobby.RemoveRestoredSeat(98104, voluntary: false);
        lobby.RemoveRestoredSeat(98103, voluntary: true);
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    [Fact]
    public void AForwardedLeaveFromAnOlderCopyCountsAsAnEndedGrace()
    {
        LobbyLeaveLive leave = System.Text.Json.JsonSerializer.Deserialize<LobbyLeaveLive>("{\"lobby_id\":1,\"user_id\":2}", LiveJson.Options)!;
        Assert.False(leave.Voluntary);
    }

    [Fact]
    public async Task APlayerWhoLeavesTheLobbyIsOrderedOutAtOnce()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        Assert.NotNull(await lobby.RemoveMemberAsync(98103, voluntary: true));
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
        Assert.Contains((98101L, nameof(IRealtimeClient.MatchReferee)), m_events);
        Assert.Contains((98102L, nameof(IRealtimeClient.MatchReferee)), m_events);
    }

    private static LobbyLive RoundTrip(Lobby lobby) =>
        System.Text.Json.JsonSerializer.Deserialize<LobbyLive>(LiveJson.Data(lobby.CaptureLiveLocked()), LiveJson.Options)!;

    private static MatchRefereeEvent? EventFor(MatchRefereeDelivery? delivery, long user) =>
        delivery?.Notices.FirstOrDefault(notice => notice.Session.m_UserID == user)?.Event;

    // Runs 40 seconds of a crashed third player beside a bridged pair, then restarts the service from the stored state
    private async Task<(Lobby Restored, MatchRefereeEvent Before)> RestartMidMatchAsync(bool keepRefereeState)
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        await OpenBridgeAsync(lobby);
        Disconnect(98103);
        MatchRefereeEvent? before = null;
        for (int second = 0; second < 40; second++)
        {
            int attempt = Bridges(lobby).AttemptFor(98101, 98102);
            before = EventFor(await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, LinkDown = true, BridgeAttempt = attempt }, Silent(98103)), 98101) ?? before;
            await ReportAsync(lobby, 98102, new MatchPeerHealth { UserId = 98101, LinkDown = true, BridgeAttempt = attempt }, Silent(98103));
            Tick();
        }
        LobbyLive live = RoundTrip(lobby);
        Lobby restored = Restore(keepRefereeState ? live : live with { Referee = null });
        Tick();
        Connect(restored, 98101, 2);
        Connect(restored, 98102, 2);
        return (restored, before!);
    }

    [Fact]
    public async Task ARestartMidMatchKeepsLossTimersAndBridges()
    {
        (Lobby lobby, MatchRefereeEvent before) = await RestartMidMatchAsync(keepRefereeState: true);
        int attempt = Assert.Single(before.Bridges).Attempt;
        MatchRefereeEvent? after = null;
        for (int second = 41; second < Budget; second++)
        {
            after = EventFor(await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, LinkDown = true, BridgeAttempt = attempt }, Silent(98103)), 98101) ?? after;
            await ReportAsync(lobby, 98102, new MatchPeerHealth { UserId = 98101, LinkDown = true, BridgeAttempt = attempt }, Silent(98103));
            Assert.Empty(Removed(lobby));
            Tick();
        }
        await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, LinkDown = true, BridgeAttempt = attempt }, Silent(98103));
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
        Assert.Equal(new MatchBridgePeer(98102, attempt), Assert.Single(after!.Bridges));
        Assert.True(after.BridgeRevision >= before.BridgeRevision);
        Assert.True(Bridges(lobby).IsOpen(98101, 98102, attempt));
    }

    private Lobby RestoreWithPairTimer(bool connect = true)
    {
        long[] players = [98101, 98102, 98103, 98104];
        LobbyLive live = Live(players.Select((user, index) => (user, index)).ToArray()) with
        {
            Referee = new MatchRefereeLive
            {
                MatchId = (long)MatchID,
                Seed = 7,
                Roster = players.ToList(),
                Versions = players.ToDictionary(user => user.ToString(), _ => 1),
                Timers = [new RefereeTimerLive
                {
                    A = 98102, SinceMs = m_clock.GetUtcNow().AddSeconds(-70).ToUnixTimeMilliseconds(),
                    UntilMs = m_clock.GetUtcNow().ToUnixTimeMilliseconds(), Open = true
                }]
            }
        };
        Lobby lobby = Restore(live);
        if (connect) foreach (long user in players) Connect(lobby, user, 1);
        return lobby;
    }

    private static IEnumerable<MatchRefereeBoard.LossInterval> Timers(Lobby lobby) => ((MatchRefereeBoard)s_Board.GetValue(lobby)!).Timers;

    [Fact]
    public async Task TheFirstReportAfterARestartCannotRemoveAPlayer()
    {
        Lobby lobby = RestoreWithPairTimer();
        await ReportAsync(lobby, 98101, Silent(98102), Ok(98103), Ok(98104));
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ADeliveryReportClearsAHeldTimer()
    {
        Lobby lobby = RestoreWithPairTimer();
        await ReportAsync(lobby, 98101, Ok(98102), Ok(98103), Ok(98104));
        Assert.DoesNotContain(Timers(lobby), interval => interval.Open);
    }

    [Fact]
    public async Task BridgeCountersFollowTheLobbyClock()
    {
        m_clock.Advance(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero) - m_clock.GetUtcNow());
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1));
        Assert.Equal(m_clock.GetUtcNow().ToUnixTimeMilliseconds() * 1000, Bridges(lobby).Revision);
    }

    [Fact]
    public async Task ARestartWithoutStoredStateReopensBridgesWithHigherCounters()
    {
        (Lobby lobby, MatchRefereeEvent before) = await RestartMidMatchAsync(keepRefereeState: false);
        int attempt = Assert.Single(before.Bridges).Attempt;
        MatchRefereeEvent? after = EventFor(await ReportAsync(lobby, 98101,
            new MatchPeerHealth { UserId = 98102, SilentMs = MatchBridgeTable.BridgeSilenceMs, BridgeAttempt = attempt }, Ok(98103)), 98101);
        MatchBridgePeer reopened = Assert.Single(after!.Bridges);
        Assert.Equal(98102, reopened.PeerId);
        Assert.True(reopened.Attempt > attempt);
        Assert.True(after.BridgeRevision > before.BridgeRevision);
    }

    [Fact]
    public async Task APeerThatKeepsItsSocketButStopsSendingIsRemovedAfterTheLossBudget()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < Confirmed; second++)
        {
            await ReportAsync(lobby, 98101, Silent(98102));
            await ReportAsync(lobby, 98102, Ok(98101));
            Assert.Empty(Removed(lobby));
            Tick();
        }
        await ReportAsync(lobby, 98101, Silent(98102));
        Assert.Equal(new long[] { 98102 }, Removed(lobby));
    }

    [Fact]
    public async Task AConnectedPeerThatNeverReportsLosesTheTie()
    {
        for (int match = 0; match < 8; match++)
        {
            Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
            for (int second = 0; second <= Confirmed; second++)
            {
                await ReportAsync(lobby, 98101, Silent(98102));
                Tick();
            }
            Assert.Equal(new long[] { 98102 }, Removed(lobby));
        }
    }

    [Fact]
    public async Task ASilentPeerCannotDodgeByTogglingItsVersionOrReconnecting()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        for (int second = 0; second < Confirmed; second++)
        {
            if (second == 15) MatchRefereeCapabilities.Set(m_sockets[98103], 0);
            if (second == 30) Disconnect(98103);
            if (second == 35) Connect(lobby, 98103, 0);
            await ReportAsync(lobby, 98101, Ok(98102), Silent(98103));
            await ReportAsync(lobby, 98102, Ok(98101), Silent(98103));
            await ReportAsync(lobby, 98103, Ok(98101), Ok(98102));
            Assert.Empty(Removed(lobby));
            Tick();
        }
        await ReportAsync(lobby, 98101, Ok(98102), Silent(98103));
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    // One second of delivery every ten seconds.
    private async Task DripAsync(Lobby lobby, int second)
    {
        await ReportAsync(lobby, 98101, second % 10 == 0 ? Ok(98102) : Silent(98102));
        await ReportAsync(lobby, 98102, Ok(98101));
        Tick();
    }

    [Fact]
    public async Task APeerThatDeliversOneSecondInTenIsStillRemoved()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 1; second < 180 && Removed(lobby).Count == 0; second++)
        {
            await DripAsync(lobby, second);
            if (second < Budget) Assert.Empty(Removed(lobby));
        }
        Assert.Equal(new long[] { 98102 }, Removed(lobby));
    }

    [Fact]
    public async Task ShortSpikesNeverRemoveAPlayer()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < 600; second++)
        {
            await ReportAsync(lobby, 98101, second % 20 < 3 ? Silent(98102) : Ok(98102));
            await ReportAsync(lobby, 98102, Ok(98101));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ARestartKeepsTheLossTimeOfEndedIntervals()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        int second = 1;
        for (; second <= 35; second++) await DripAsync(lobby, second);
        lobby = Restore(RoundTrip(lobby));
        Connect(lobby, 98101, 1);
        Connect(lobby, 98102, 1);
        for (; second < 100 && Removed(lobby).Count == 0; second++) await DripAsync(lobby, second);
        Assert.Single(Removed(lobby));
    }

    [Fact]
    public async Task AHostCannotKickTheOpponentOutOfARunningMatch()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        Assert.Equal(LobbyMembershipStatus.NotInSetup, await lobby.KickMemberAsync(new KickLobbyMemberCommand(lobby.LobbyID, 98101, 98102)));
        await ReportAsync(lobby, 98101, Silent(98102));
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ALoneLiarWhoseGameKeepsRunningCannotRemoveTheOpponent()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < 120; second++)
        {
            await ReportAtFrameAsync(lobby, 98101, m_frame, Silent(98102));
            await ReportAsync(lobby, 98102, Ok(98101));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ARemovedPlayerThatIsStillConnectedReceivesTheOrder()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        MatchRefereeDelivery? delivery = null;
        for (int second = 0; second <= Confirmed && Removed(lobby).Count == 0; second++)
        {
            delivery = await ReportAsync(lobby, 98101, Silent(98102), Ok(98103));
            if (Removed(lobby).Count != 0) break;
            delivery = await ReportAsync(lobby, 98102, Silent(98101), Ok(98103));
            if (Removed(lobby).Count != 0) break;
            delivery = await ReportAsync(lobby, 98103, Ok(98101), Silent(98102));
            Tick();
        }
        Assert.Equal(new long[] { 98102 }, Removed(lobby));
        Assert.Equal(new long[] { 98102 }, EventFor(delivery, 98102)!.Removed);
    }

    [Fact]
    public async Task AReplacedOrClearedSessionIsNotOrderedOut()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        Disconnect(98103);
        Assert.NotNull(await lobby.RemoveMemberAsync(98103));
        Assert.Empty(Removed(lobby));
        for (int second = 0; second < Budget; second++)
        {
            await ReportAsync(lobby, 98101, Ok(98102), Ok(98103));
            await ReportAsync(lobby, 98102, Ok(98101), Ok(98103));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task TheMatchKeysTakenAtTheStartReachGameStartAndTheLobbyState()
    {
        Lobby lobby = Restore(Live((98101, 0), (98102, 1), (98109, ObserverSide)));
        foreach (long user in new long[] { 98101, 98102, 98109 }) Connect(lobby, user, 2);
        await lobby.BroadcastStartGameAsync();
        Dictionary<string, string> expected = new() { ["98101"] = PublicKeyText(98101), ["98102"] = PublicKeyText(98102) };
        Assert.Equal(expected, lobby.StartFor(98101)!.MatchKeys);
        MatchRefereeCapabilities.SetKey(m_sockets[98101], PublicKey(98103));
        Lobby restored = Restore(RoundTrip(lobby));
        Assert.Equal(expected, restored.StartFor(98102)!.MatchKeys);
    }

    [Fact]
    public async Task AKeyOtherThanTheOneTakenAtTheStartIsRefused()
    {
        Lobby lobby = Restore(Live((98101, 0), (98102, 1)));
        foreach (long user in new long[] { 98101, 98102 }) Connect(lobby, user, 2);
        await lobby.BroadcastStartGameAsync();
        Assert.True(lobby.AcceptsMatchKey(98101, PublicKey(98101)));
        Assert.False(lobby.AcceptsMatchKey(98101, PublicKey(98103)));
        Assert.False(lobby.AcceptsMatchKey(98103, PublicKey(98103)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64")]
    [InlineData("AAAA")]
    public void AKeyOfTheWrongLengthOrEncodingCountsAsNone(string text) => Assert.Null(MatchRefereeCapabilities.ParseKey(text));

    // The bytes ConnectionManager::buildSignedFrame produces, with one made up command after the header.
    private static byte[] SignedFrame(long match, long user, int slot, uint frame)
    {
        List<byte> bytes = [(byte)'G', (byte)'O', (byte)'S', (byte)'F', 1];
        bytes.AddRange(BitConverter.GetBytes((ulong)match));
        bytes.AddRange(BitConverter.GetBytes(user));
        bytes.Add((byte)slot);
        bytes.AddRange(BitConverter.GetBytes(frame));
        bytes.AddRange(BitConverter.GetBytes((ushort)1));
        bytes.AddRange([7, 7, 7]);
        return bytes.ToArray();
    }

    private static MatchFrameProofRequest Proof(long user, int slot, uint frame, long signer = 0, long match = (long)MatchID, uint? claimed = null)
    {
        byte[] signed = SignedFrame(match, user, slot, frame);
        byte[] signature = new byte[64];
        PrivateKey(signer == 0 ? user : signer).Sign(Org.BouncyCastle.Math.EC.Rfc8032.Ed25519.Algorithm.Ed25519, null, signed, 0, signed.Length, signature, 0);
        return new MatchFrameProofRequest { Frame = claimed ?? frame, Signed = signed, Signature = signature };
    }

    private Task SendBridgedAsync(Lobby lobby, long from, long to, MatchFrameProofRequest? proof, MatchFrameProofRequest? counter = null) =>
        lobby.EnqueueBridgePacketAsync(m_sockets[from], new BridgePacketRequest
        {
            MatchId = (long)MatchID, To = to, Attempt = Bridges(lobby).AttemptFor(from, to), Payload = [1, 2, 3], FrameProof = proof, CounterProof = counter
        });

    private static uint? VerifiedFrame(Lobby lobby, long from, long to) =>
        ((MatchRefereeBoard)s_Board.GetValue(lobby)!).VerifiedFrames.Where(entry => entry.From == from && entry.To == to).Select(entry => (uint?)entry.Frame).FirstOrDefault();

    public static TheoryData<string> Forgeries => ["key", "slot", "user", "match", "frame", "replay"];

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task AForgedOrReplayedFrameProofNeverCounts(string forgery)
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        await OpenBridgeAsync(lobby);
        await SendBridgedAsync(lobby, 98102, 98101, Proof(98102, 1, 500));
        Assert.Equal(500u, VerifiedFrame(lobby, 98102, 98101));
        MatchFrameProofRequest forged = forgery switch
        {
            "key" => Proof(98102, 1, 600, signer: 98103),
            "slot" => Proof(98102, 2, 600),
            "user" => Proof(98103, 1, 600, signer: 98102),
            "match" => Proof(98102, 1, 600, match: 5),
            "frame" => Proof(98102, 1, 600, claimed: 601),
            _ => Proof(98102, 1, 499)
        };
        await SendBridgedAsync(lobby, 98102, 98101, forged);
        Assert.Equal(500u, VerifiedFrame(lobby, 98102, 98101));
        await SendBridgedAsync(lobby, 98102, 98101, Proof(98102, 1, 501));
        Assert.Equal(501u, VerifiedFrame(lobby, 98102, 98101));
        Assert.Equal(501u, VerifiedFrame(Restore(RoundTrip(lobby)) is Lobby restored && await Ensure(restored) ? restored : lobby, 98102, 98101));
    }

    private static async Task<bool> Ensure(Lobby lobby)
    {
        await lobby.InitializeMatchRefereeAsync();
        return true;
    }

    [Fact]
    public async Task APlayerWithoutARegisteredKeyProvidesNoBridgeEvidence()
    {
        Lobby lobby = Restore(Live((98101, 0), (98102, 1), (98103, 2)));
        foreach (long user in new long[] { 98101, 98102, 98103 }) Connect(lobby, user, 2);
        MatchRefereeCapabilities.SetKey(m_sockets[98102], null);
        await lobby.InitializeMatchRefereeAsync();
        MatchRefereeCapabilities.SetKey(m_sockets[98102], PublicKey(98102));
        await OpenBridgeAsync(lobby);
        await SendBridgedAsync(lobby, 98102, 98101, Proof(98102, 1, 500));
        Assert.Null(VerifiedFrame(lobby, 98102, 98101));
    }

    // Two players report the third silent while it says both deliver, the third answers each second over its bridges.
    private async Task<Lobby> AccuseThirdAsync(int seconds, Func<int, MatchFrameProofRequest?> proof, Func<int, uint>? frames = null,
        bool send = true, Lobby? lobby = null)
    {
        lobby ??= await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        for (int second = 0; second < seconds && Removed(lobby).Count == 0; second++)
        {
            uint frame = frames?.Invoke(second) ?? 400;
            await ReportAtFrameAsync(lobby, 98101, frame, Ok(98102), Silent(98103));
            await ReportAtFrameAsync(lobby, 98102, frame, Ok(98101), Silent(98103));
            await ReportAtFrameAsync(lobby, 98103, frame, Ok(98101), Ok(98102));
            if (send) foreach (long accuser in new long[] { 98101, 98102 }) await SendBridgedAsync(lobby, 98103, accuser, proof(second));
            Tick();
        }
        return lobby;
    }

    private static MatchRefereeBoard Board(Lobby lobby) => (MatchRefereeBoard)s_Board.GetValue(lobby)!;

    // The accusers stay stuck until the confirmation, then the bridged frames move their games forward.
    private static uint Moving(int second) => second <= Budget ? 400 : 400 + (uint)(second - Budget) * 30;

    [Fact]
    public async Task TwoAccusersCannotRemoveAPlayerWhoDeliversSignedFramesOverTheBridge()
    {
        Lobby lobby = await AccuseThirdAsync(180, second => Proof(98103, 2, Moving(second)), Moving);
        Assert.Empty(Removed(lobby));
        Assert.NotEmpty(Board(lobby).Cleared);
    }

    [Fact]
    public async Task RepeatedClearAndStallCyclesEndInRemoval()
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        uint frame = 400;
        for (int second = 0; second < 400 && Removed(lobby).Count == 0; second++)
        {
            bool stalled = second % 60 < 50;
            if (!stalled) frame += 30;
            await ReportAtFrameAsync(lobby, 98101, frame, Ok(98102), stalled ? Silent(98103) : Ok(98103));
            await ReportAtFrameAsync(lobby, 98102, frame, Ok(98101), stalled ? Silent(98103) : Ok(98103));
            await ReportAtFrameAsync(lobby, 98103, frame, Ok(98101), Ok(98102));
            foreach (long accuser in new long[] { 98101, 98102 })
                if (!stalled && Bridges(lobby).IsOpen(98103, accuser)) await SendBridgedAsync(lobby, 98103, accuser, Proof(98103, 2, frame));
            Tick();
        }
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
        Assert.Equal(MatchRefereeBoard.MaxClears, Board(lobby).Cleared.Count);
    }

    [Fact]
    public async Task TheConfirmationStartsWhenTheBridgeIsUp()
    {
        Lobby quiet = await AccuseThirdAsync(Confirmed + 2, _ => null, send: false);
        Assert.Empty(Removed(quiet));
        await AccuseThirdAsync(Setup + 2, _ => null, send: false, lobby: quiet);
        Assert.Equal(new long[] { 98103 }, Removed(quiet));
    }

    [Fact]
    public async Task ABridgeClosedForAReadyRouteIsNotReopenedByTheSameReport()
    {
        Lobby lobby = await AccuseThirdAsync(Budget + 2, _ => null);
        int attempt = Bridges(lobby).AttemptFor(98101, 98103);
        Assert.NotEqual(0, attempt);
        await ReportAtFrameAsync(lobby, 98103, 400, new MatchPeerHealth { UserId = 98101, BridgeAttempt = attempt, RouteReady = true }, Ok(98102));
        await ReportAtFrameAsync(lobby, 98101, 400, Ok(98102), Silent(98103) with { BridgeAttempt = attempt, RouteReady = true });
        Assert.Contains(98103L, Board(lobby).Accused);
        Assert.False(Bridges(lobby).IsOpen(98101, 98103));
    }

    [Fact]
    public async Task ADripFeederThatWithholdsItsMatchKeyIsRemoved()
    {
        Lobby lobby = Restore(Live((98101, 0), (98102, 1), (98103, 2)));
        foreach (long user in new long[] { 98101, 98102, 98103 }) Connect(lobby, user, 2);
        MatchRefereeCapabilities.SetKey(m_sockets[98103], null);
        await lobby.InitializeMatchRefereeAsync();
        for (int second = 1; second < 300 && Removed(lobby).Count == 0; second++)
        {
            MatchPeerHealth drip = second % 10 < 2 ? Ok(98103) : Silent(98103);
            await ReportAtFrameAsync(lobby, 98101, 400, Ok(98102), drip);
            await ReportAtFrameAsync(lobby, 98102, 400, Ok(98101), drip);
            await ReportAtFrameAsync(lobby, 98103, 400, Ok(98101), Ok(98102));
            if (second < Budget) Assert.Empty(Removed(lobby));
            Tick();
        }
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    // Advancing signed frames that never move the accusers come from a junk sender or reach frozen liars, the service cannot tell which.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task VerifiedFramesThatNeverMoveTheAccusersEndInADraw(int players)
    {
        long[] seats = [98101, 98102, 98103];
        long accused = seats[players - 1];
        HashSet<long> outcomes = new();
        for (int match = 0; match < 24; match++)
        {
            Lobby lobby = await StartAsync(2, seats.Take(players).Select((user, slot) => (user, slot)).ToArray());
            for (int second = 0; second < Confirmed + Setup + 5 && Removed(lobby).Count == 0; second++)
            {
                uint ahead = 400 + (uint)second * 30;
                foreach (long user in seats.Take(players))
                {
                    MatchPeerHealth[] peers = seats.Take(players).Where(peer => peer != user)
                        .Select(peer => peer == accused ? Silent(peer) : Ok(peer)).ToArray();
                    await ReportAtFrameAsync(lobby, user, user == accused ? ahead : 400,
                        user == accused ? peers.Select(peer => Ok(peer.UserId)).ToArray() : peers);
                }
                foreach (long accuser in seats.Take(players - 1))
                    if (Bridges(lobby).IsOpen(accused, accuser)) await SendBridgedAsync(lobby, accused, accuser, Proof(accused, players - 1, ahead));
                Tick();
            }
            outcomes.Add(Assert.Single(Removed(lobby)));
            Assert.Empty(Board(lobby).Cleared);
        }
        Assert.Contains(accused, outcomes);
        Assert.True(outcomes.Count > 1);
    }

    [Fact]
    public async Task AnAccuserThatQuitsDuringTheConfirmationLeavesTheWithholderToTheOthers()
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        bool quit = false;
        for (int second = 0; second < 240 && !Removed(lobby).Contains(98103); second++)
        {
            uint ahead = 400 + (uint)second * 30;
            if (!quit)
            {
                await ReportAtFrameAsync(lobby, 98101, 400, Ok(98102), Silent(98103));
                if (Bridges(lobby).IsOpen(98103, 98101)) await SendBridgedAsync(lobby, 98103, 98101, Proof(98103, 2, ahead));
            }
            await ReportAtFrameAsync(lobby, 98102, 400, Ok(98101), Silent(98103));
            await ReportAtFrameAsync(lobby, 98103, 410, Ok(98101), Ok(98102));
            if (!quit && Board(lobby).Accused.Contains(98103) && second > Budget + 3)
            {
                Assert.NotNull(await lobby.RemoveMemberAsync(98101, voluntary: true));
                quit = true;
            }
            Tick();
        }
        Assert.Equal(new long[] { 98101, 98103 }, Removed(lobby));
        Assert.Equal(new long[] { 98103 }, Board(lobby).Decisions.Select(decision => decision.Removed));
    }

    [Fact]
    public async Task AColluderRemovedByTheDrawLeavesTheOtherPairToADecision()
    {
        int drawnColluders = 0;
        for (int match = 0; match < 24; match++)
        {
            Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
            for (int second = 0; second < 300 && !Removed(lobby).Contains(98103) && Removed(lobby).Count < 2; second++)
            {
                uint ahead = 400 + (uint)second * 30;
                bool drawn = Removed(lobby).Count != 0;
                foreach (long accuser in new long[] { 98101, 98102 }.Where(user => !Removed(lobby).Contains(user)))
                {
                    await ReportAtFrameAsync(lobby, accuser, 400, accuser == 98101 ? Ok(98102) : Ok(98101), Silent(98103));
                    if (!drawn && Bridges(lobby).IsOpen(98103, accuser)) await SendBridgedAsync(lobby, 98103, accuser, Proof(98103, 2, ahead));
                }
                await ReportAtFrameAsync(lobby, 98103, ahead, Ok(98101), Ok(98102));
                Tick();
            }
            MatchRefereeDecision[] decisions = Board(lobby).Decisions.ToArray();
            Assert.Equal(decisions.Length, decisions.Select(decision => decision.Removed).Distinct().Count());
            if (decisions[0].Removed == 98103) continue;
            // The remaining pair is decided again instead of stalling on the removed witness.
            Assert.Equal(2, decisions.Length);
            drawnColluders++;
        }
        Assert.NotEqual(0, drawnColluders);
    }

    // Two stuck accusers against a third just ahead of them, the third answers each proof request as the scenario says.
    private async Task<Lobby> ProveAsync(Func<int, MatchProveFrame?, (long To, MatchFrameProofRequest Proof)?> answer, Func<Lobby, uint> accuserFrame,
        int seconds = 120, Func<int, uint>? accusedFrame = null)
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2));
        for (int second = 0; second < seconds && Removed(lobby).Count == 0; second++)
        {
            uint frame = accuserFrame(lobby);
            // A request reaches the accused with whichever report triggered it.
            MatchProveFrame? ask = EventFor(await ReportAtFrameAsync(lobby, 98101, frame, Ok(98102), Silent(98103)), 98103)?.ProveFrame;
            ask = EventFor(await ReportAtFrameAsync(lobby, 98102, frame, Ok(98101), Silent(98103)), 98103)?.ProveFrame ?? ask;
            ask = EventFor(await ReportAtFrameAsync(lobby, 98103, accusedFrame?.Invoke(second) ?? 410, Ok(98101), Ok(98102)), 98103)?.ProveFrame ?? ask;
            if (answer(second, ask) is (long to, MatchFrameProofRequest proof) && Bridges(lobby).IsOpen(98103, to))
            {
                await SendBridgedAsync(lobby, 98103, to, proof);
                // The relay forwards on its own task, the verdict waits for the send.
                for (int wait = 0; ask != null && proof.Frame == ask.Frame && Board(lobby).RelayedAt(98103) == null && wait < 200; wait++) await Task.Delay(10);
            }
            Tick();
        }
        return lobby;
    }

    private static (long, MatchFrameProofRequest)? Answer(MatchProveFrame? ask) => ask == null ? null : (ask.Accuser, Proof(98103, 2, ask.Frame));

    [Fact]
    public async Task AnAccuserThatTheRelayedFrameDoesNotMoveIsRemovedAsTheLiar()
    {
        Lobby lobby = await ProveAsync((_, ask) => Answer(ask), _ => 400);
        Assert.Equal(new long[] { 98101 }, Removed(lobby));
    }

    [Fact]
    public async Task AnAccusedThatAnswersTheRequestedFrameIsClearedWhenTheAccuserMoves()
    {
        bool moved = false;
        Lobby lobby = await ProveAsync((_, ask) => Answer(ask), current => (moved |= Board(current).RelayedAt(98103) != null) ? 430u : 400u, seconds: 90);
        Assert.True(moved);
        Assert.Empty(Removed(lobby));
        Assert.Contains(Board(lobby).Cleared, entry => entry.Accused == 98103);
    }

    [Fact]
    public async Task AnAccusedBehindTheRequestedFrameAnswersWhenItGetsThere()
    {
        // Past the plain period and inside the extension.
        int arrives = Confirmed + Setup + 4;
        bool moved = false;
        Lobby lobby = await ProveAsync((second, ask) => second >= arrives ? Answer(ask) : null,
            current => (moved |= Board(current).RelayedAt(98103) != null) ? 430u : 400u, seconds: 100,
            accusedFrame: second => second >= arrives ? 410u : 390u);
        Assert.True(moved);
        Assert.Empty(Removed(lobby));
        Assert.Contains(Board(lobby).Cleared, entry => entry.Accused == 98103);
    }

    // The last seat is accused by every other seat, the script decides frames and what the accused sends over the bridge.
    private sealed class Stall
    {
        public required Func<int, long, uint> AccuserFrame;
        // The frames an accuser reports in one second when it does not report exactly once.
        public Func<int, long, uint[]>? AccuserFrames;
        public required Func<int, uint> AccusedFrame;
        public Func<int, MatchProveFrame?, (long To, MatchFrameProofRequest? Proof, MatchFrameProofRequest? Counter)?> Send = (_, _) => null;
        // Called with the accuser and frame once a requested frame reached it.
        public Action<long, uint> Received = (_, _) => { };
        public Func<long, bool> Accuses = _ => true;
        public Lobby? Lobby;
        // The service restarts from its stored state at the start of this second.
        public int RestartAt = -1;
        public List<int> RemovedAt = new();
        public List<int> ClearedAt = new();
        public List<int> ProveSeconds = new();
    }

    private static readonly long[] s_StallSeats = [98101, 98102, 98103, 98104];

    private async Task<Lobby> StallAsync(int players, Stall stall, int seconds = 120)
    {
        long[] seats = s_StallSeats.Take(players).ToArray();
        long accused = seats[^1];
        Lobby lobby = stall.Lobby = await StartAsync(2, seats.Select((user, slot) => (user, slot)).ToArray());
        for (int second = 0; second < seconds && !Removed(lobby).Contains(accused) && Removed(lobby).Count < players - 1; second++)
        {
            if (second == stall.RestartAt)
            {
                lobby = stall.Lobby = Restore(RoundTrip(lobby));
                foreach (long user in seats) Connect(lobby, user, 2);
            }
            int removedBefore = Removed(lobby).Count;
            int clearedBefore = Board(lobby)?.Cleared.Count ?? 0;
            MatchProveFrame? ask = null;
            foreach (long accuser in seats[..^1].Where(user => !Removed(lobby).Contains(user)))
            {
                MatchPeerHealth[] peers = seats.Where(peer => peer != accuser).Select(peer => peer == accused && stall.Accuses(accuser) ? Silent(peer) : Ok(peer)).ToArray();
                foreach (uint frame in stall.AccuserFrames?.Invoke(second, accuser) ?? [stall.AccuserFrame(second, accuser)])
                {
                    MatchProveFrame? heard = EventFor(await ReportAtFrameAsync(lobby, accuser, frame, peers), accused)?.ProveFrame;
                    if (heard != null) stall.ProveSeconds.Add(second);
                    ask = heard ?? ask;
                }
            }
            MatchProveFrame? own = EventFor(await ReportAtFrameAsync(lobby, accused, stall.AccusedFrame(second),
                seats[..^1].Select(Ok).ToArray()), accused)?.ProveFrame;
            if (own != null) stall.ProveSeconds.Add(second);
            ask = own ?? ask;
            if (stall.Send(second, ask) is (long to, var proof, var counter) && Bridges(lobby).IsOpen(accused, to))
            {
                await SendBridgedAsync(lobby, accused, to, proof, counter);
                // The relay forwards on its own task, the accuser sees the frame once the send completes.
                for (int wait = 0; proof != null && Board(lobby).IsRequested(accused, to, proof.Frame) && wait < 200; wait++) await Task.Delay(10);
                if (proof != null && proof.Frame == ask?.Frame && !Board(lobby).IsRequested(accused, to, proof.Frame) && Board(lobby).RelayedAt(accused) != null)
                    stall.Received(to, proof.Frame);
            }
            if (Removed(lobby).Count != removedBefore) stall.RemovedAt.Add(second);
            if ((Board(lobby)?.Cleared.Count ?? 0) != clearedBefore) stall.ClearedAt.Add(second);
            Tick();
        }
        return lobby;
    }

    // A restart from the stored state in the middle of the run reaches the first removal at the same second, the same player when it is no draw.
    private async Task AssertSameAfterRestartAsync(int players, Func<Stall> script, Func<Stall, int> restartAt, bool draw = false, int seconds = 120)
    {
        Stall plain = script();
        Lobby before = await StallAsync(players, plain, seconds);
        Assert.NotEmpty(plain.RemovedAt);
        Stall restarted = script();
        restarted.RestartAt = restartAt(plain);
        Assert.InRange(restarted.RestartAt, 1, plain.RemovedAt[0]);
        Lobby after = await StallAsync(players, restarted, seconds);
        Assert.Equal(plain.RemovedAt[0], restarted.RemovedAt.FirstOrDefault());
        if (!draw) Assert.Equal(Removed(before), Removed(after));
        else Assert.Contains(Removed(after)[0], new[] { s_StallSeats[0], s_StallSeats[players - 1] });
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ARestartKeepsTheCountedReportsOfACounterProof(int players)
    {
        await AssertSameAfterRestartAsync(players, () => new Stall
        {
            AccuserFrame = (_, _) => 100,
            AccusedFrame = _ => 410,
            Send = (second, ask) => ask == null ? null
                : (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), 400 + (uint)second * 60))
        }, plain => plain.RemovedAt[0]);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ARestartKeepsTheReaskRoundsOfAStarver(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertSameAfterRestartAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            return new Stall
            {
                AccuserFrame = (_, user) => frames.GetValueOrDefault(user, 400u),
                AccusedFrame = _ => 410,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, frame) => { foreach (long user in s_StallSeats) frames[user] = frame + 1; }
            };
        }, plain => plain.RemovedAt[0] - 1, draw: true);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ARestartKeepsTheRelayedFrameOfAParkingLiar(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertSameAfterRestartAsync(players, () =>
        {
            bool relayed = false;
            return new Stall
            {
                AccuserFrame = (_, _) => relayed ? 405u : 400u,
                AccusedFrame = _ => 420,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, _) => relayed = true
            };
        }, plain => plain.RemovedAt[0] - 2, seconds: 200);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ARestartKeepsTheFirstProofClearOfAPair(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertSameAfterRestartAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            HashSet<long> jump = new();
            return new Stall
            {
                AccuserFrame = (_, user) => frames[user] = frames.GetValueOrDefault(user, 400u) + (jump.Remove(user) ? (uint)MatchRefereeBoard.ConfirmFrames : 0),
                AccusedFrame = second => 1000 + (uint)second,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, _) => jump.UnionWith(s_StallSeats)
            };
        }, plain => plain.ClearedAt[0] + 2, draw: true, seconds: 600);
    }

    [Fact]
    public async Task ARestartStillDropsAReportWhoseFrameWentBack()
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1));
        await ReportAtFrameAsync(lobby, 98101, 500, Ok(98102));
        await ReportAtFrameAsync(lobby, 98102, 500, Ok(98101));
        Tick();
        lobby = Restore(RoundTrip(lobby));
        Connect(lobby, 98101, 2);
        Connect(lobby, 98102, 2);
        await ReportAtFrameAsync(lobby, 98102, 530, Ok(98101));
        Assert.True(Board(lobby).IsBackwards(98101, 400));
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ANormalMatchRestartsWithNobodyRemoved(int players)
    {
        Stall stall = new() { AccuserFrame = (second, _) => 400 + (uint)second * 60, AccusedFrame = second => 400 + (uint)second * 60, Accuses = _ => false, RestartAt = 30 };
        Lobby lobby = await StallAsync(players, stall, seconds: 90);
        Assert.Empty(Removed(lobby));
        Assert.Empty(Board(lobby).Confirming);
    }

    private static (long, MatchFrameProofRequest?, MatchFrameProofRequest?)? AnswerAs(long accused, int slot, MatchProveFrame? ask) =>
        ask == null ? null : (ask.Accuser, Proof(accused, slot, ask.Frame), null);

    public static TheoryData<int> Seats => [2, 3, 4];

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnAccuserThatMovesOnlyOnItsOwnFrameIsUnstuckByTheRequest(int players)
    {
        long accused = s_StallSeats[players - 1];
        Dictionary<long, uint> frames = new();
        HashSet<long> flowing = new();
        Lobby lobby = await StallAsync(players, new Stall
        {
            // Delivery resumes for good once the accuser gets the frame it waits on.
            AccuserFrame = (_, user) => frames[user] = flowing.Contains(user) ? frames.GetValueOrDefault(user, 400u) + 30 : 400,
            AccusedFrame = _ => 410,
            Send = (_, ask) => AnswerAs(accused, players - 1, ask),
            Received = (user, frame) => { if (frame == frames.GetValueOrDefault(user, 400u)) flowing.Add(user); },
            Accuses = user => !flowing.Contains(user)
        });
        Assert.Empty(Removed(lobby));
        Assert.Contains(Board(lobby).Cleared, entry => entry.Accused == accused);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AStarverThatAnswersOnlyTheRequestedFrameEndsInTheDraw(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertDrawAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            return new Stall
            {
                AccuserFrame = (_, user) => frames.GetValueOrDefault(user, 400u),
                AccusedFrame = _ => 410,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                // The requested frame alone moves every accuser one frame, the starver withholds the rest.
                Received = (_, frame) => { foreach (long user in s_StallSeats) frames[user] = frame + 1; }
            };
        });
    }

    // A liar stepping after each answer and a starver that bridges one forged far frame look the same, neither side loses for certain.
    public static TheoryData<int, uint> SteppingCases => new() { { 2, 1 }, { 3, 1 }, { 4, 1 }, { 2, 31 }, { 3, 31 }, { 4, 31 } };

    [Theory]
    [MemberData(nameof(SteppingCases))]
    public async Task AnAccuserSteppingOneFramePerAnswerWithFramesBridgedPastItEndsInTheDraw(int players, uint past)
    {
        long accused = s_StallSeats[players - 1];
        await AssertDrawAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            Stall stall = null!;
            stall = new Stall
            {
                AccuserFrame = (_, user) => frames.GetValueOrDefault(user, 400u),
                AccusedFrame = _ => 520,
                // The accused answers each request and otherwise bridges its own signed frame past the lowest remaining accuser.
                Send = (_, ask) => AnswerAs(accused, players - 1, ask) ?? (s_StallSeats.First(user => !Removed(stall.Lobby!).Contains(user)),
                    Proof(accused, players - 1, frames.GetValueOrDefault(s_StallSeats.First(user => !Removed(stall.Lobby!).Contains(user)), 400u) + past), null),
                Received = (_, frame) => { foreach (long user in s_StallSeats) frames[user] = frame + 1; }
            };
            return stall;
        });
    }

    // A parked liar withholds its commands so the victim signs nothing new, it steps five frames after each answer.
    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AWithholdingLiarSteppingAfterEachAnswerEndsInTheDraw(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertDrawAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            return new Stall
            {
                AccuserFrame = (_, user) => frames.GetValueOrDefault(user, 1000u),
                AccusedFrame = _ => 1064,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, frame) => { foreach (long user in s_StallSeats) frames[user] = frame + 5; }
            };
        });
    }

    // A stalling accused that answers each request and an accuser that fakes a move after each answer look the same.
    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ASecondProofClearInOnePairEndsInTheDraw(int players)
    {
        long accused = s_StallSeats[players - 1];
        await AssertDrawAsync(players, () =>
        {
            Dictionary<long, uint> frames = new();
            HashSet<long> jump = new();
            return new Stall
            {
                // One report past the clear span after each answer, then stuck there and accusing again.
                AccuserFrame = (_, user) => frames[user] = frames.GetValueOrDefault(user, 400u) + (jump.Remove(user) ? (uint)MatchRefereeBoard.ConfirmFrames : 0),
                AccusedFrame = second => 1000 + (uint)second,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, _) => jump.UnionWith(s_StallSeats)
            };
        }, seconds: 600);
    }

    // Over many seeds the first removal is the accused or its asked accuser and each side loses some matches.
    private async Task AssertDrawAsync(int players, Func<Stall> script, int seconds = 120)
    {
        long accused = s_StallSeats[players - 1];
        HashSet<long> outcomes = new();
        for (int match = 0; match < 16; match++)
        {
            Lobby lobby = await StallAsync(players, script(), seconds);
            long first = Removed(lobby).FirstOrDefault();
            Assert.True(first == accused || first == s_StallSeats[0], $"removed {string.Join(",", Removed(lobby))}");
            outcomes.Add(first);
        }
        Assert.Equal(2, outcomes.Count);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnAccuserThatParksShortOfTheClearSpanIsAskedAgainAndRemoved(int players)
    {
        long accused = s_StallSeats[players - 1];
        for (int match = 0; match < 8; match++)
        {
            bool relayed = false;
            Lobby lobby = await StallAsync(players, new Stall
            {
                // Frozen at the request, five frames on after the answer and parked there while still accusing.
                AccuserFrame = (_, _) => relayed ? 405u : 400u,
                AccusedFrame = _ => 420,
                Send = (_, ask) => AnswerAs(accused, players - 1, ask),
                Received = (_, _) => relayed = true
            }, seconds: 200);
            Assert.True(relayed);
            Assert.DoesNotContain(accused, Removed(lobby));
            Assert.Contains(s_StallSeats[0], Removed(lobby));
        }
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnAccuserThatDropsBackToAnOldFrameLosesItsClaim(int players)
    {
        long accused = s_StallSeats[players - 1];
        for (int match = 0; match < 8; match++)
        {
            Dictionary<long, uint> frames = new();
            bool cleared = false;
            HashSet<long> moved = new();
            Stall stall = null!;
            stall = new Stall
            {
                // After the clear each accuser that reported its moved frame goes back to the requested frame and accuses again.
                AccuserFrame = (_, user) =>
                {
                    cleared = cleared || Board(stall.Lobby!).Cleared.Count != 0;
                    if (cleared && moved.Contains(user)) return 400;
                    if (frames.GetValueOrDefault(user, 400u) > 400) moved.Add(user);
                    return frames.GetValueOrDefault(user, 400u);
                },
                // The accused plays on beyond the frames it keeps, the old frame can no longer be signed.
                AccusedFrame = second => cleared ? 410 + (uint)second * 30 : 410,
                Send = (_, ask) => cleared ? null : AnswerAs(accused, players - 1, ask),
                // Every accuser moves on the commands it was missing.
                Received = (_, frame) => { foreach (long user in s_StallSeats) frames[user] = frame + MatchRefereeBoard.ConfirmFrames; }
            };
            Lobby lobby = await StallAsync(players, stall, seconds: 200);
            Assert.True(cleared);
            Assert.DoesNotContain(accused, Removed(lobby));
        }
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnAccuserReportingFarBelowItsSignedFrameIsRemovedByTheCounterProof(int players)
    {
        long accused = s_StallSeats[players - 1];
        long liar = s_StallSeats[0];
        for (int match = 0; match < 8; match++)
        {
            Lobby lobby = await StallAsync(players, new Stall
            {
                AccuserFrame = (_, _) => 100,
                AccusedFrame = _ => 410,
                // The requested frame is gone from the accused, it holds a newer signed frame of the accuser.
                Send = (_, ask) => ask == null ? null : (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), 400))
            });
            Assert.Contains(liar, Removed(lobby));
            Assert.DoesNotContain(accused, Removed(lobby));
        }
    }

    public static TheoryData<int, double> SlowLiarCases => new() { { 2, 2.5 }, { 3, 2.5 }, { 4, 2.5 }, { 2, 4.5 }, { 3, 4.5 }, { 4, 4.5 } };

    // The accused refreshes its counter proof with each resent request, a liar reporting slower than the refresh is still removed.
    [Theory]
    [MemberData(nameof(SlowLiarCases))]
    public async Task ALiarReportingSlowerThanTheCounterRefreshIsRemoved(int players, double period)
    {
        long accused = s_StallSeats[players - 1];
        for (int match = 0; match < 16; match++)
        {
            Lobby lobby = await StallAsync(players, new Stall
            {
                AccuserFrame = (_, _) => 100,
                AccuserFrames = (second, _) => second < 20 || (int)(second / period) != (int)((second - 1) / period) ? [100] : [],
                AccusedFrame = _ => 410,
                Send = (second, ask) => ask == null ? null
                    : (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), 400 + (uint)second * 60))
            });
            Assert.Contains(s_StallSeats[0], Removed(lobby));
            Assert.DoesNotContain(accused, Removed(lobby));
        }
    }

    public static TheoryData<int, uint> BurstCases => new() { { 2, 400 }, { 3, 400 }, { 4, 400 }, { 2, 460 }, { 3, 460 }, { 4, 460 } };

    // Two old reports of an honest accuser delivered together after the counter proof, then a report that caught up.
    [Theory]
    [MemberData(nameof(BurstCases))]
    public async Task TwoStaleReportsDeliveredTogetherDoNotRemoveAnHonestAccuser(int players, uint second)
    {
        int sentAt = -1;
        Lobby lobby = await StallAsync(players, new Stall
        {
            AccuserFrame = (_, _) => 400,
            AccuserFrames = (now, _) => sentAt < 0 ? [400] : now == sentAt + 1 ? [400, second] : [600],
            AccusedFrame = _ => 410,
            Send = (now, ask) =>
            {
                if (ask == null || sentAt >= 0) return null;
                sentAt = now;
                return (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), 728));
            },
            Accuses = _ => sentAt < 0
        }, seconds: 90);
        Assert.True(sentAt >= 0);
        Assert.Empty(Removed(lobby));
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnHonestAccuserWhoseNextReportCatchesUpIsNotRemovedByAQueuedCounterProof(int players)
    {
        long accused = s_StallSeats[players - 1];
        // The accuser moved a second of frames at 60 Hz plus the run ahead since its last report.
        uint signedAhead = 400 + 73 + 128;
        bool sent = false;
        Lobby lobby = await StallAsync(players, new Stall
        {
            AccuserFrame = (_, _) => sent ? 473u : 400u,
            AccusedFrame = _ => 410,
            Send = (_, ask) =>
            {
                if (ask == null || sent) return null;
                sent = true;
                return (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), signedAhead));
            },
            Accuses = _ => !sent
        }, seconds: 90);
        Assert.True(sent);
        Assert.Empty(Removed(lobby));
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task AnAccuserReportSentBeforeTheCounterProofDoesNotRemoveIt(int players)
    {
        // The accuser moved 200 frames and signed up to its run ahead, its report from before arrives after the counter proof.
        uint signed = 400 + 200 + 128;
        int sentAt = -1;
        Lobby lobby = await StallAsync(players, new Stall
        {
            AccuserFrame = (second, _) => sentAt < 0 || second <= sentAt + 1 ? 400u : 600u,
            AccusedFrame = _ => 410,
            Send = (second, ask) =>
            {
                if (ask == null || sentAt >= 0) return null;
                sentAt = second;
                return (ask.Accuser, null, Proof(ask.Accuser, Array.IndexOf(s_StallSeats, ask.Accuser), signed));
            },
            Accuses = _ => sentAt < 0
        }, seconds: 90);
        Assert.True(sentAt >= 0);
        Assert.Empty(Removed(lobby));
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task ARequestOlderThanTheAccusedKeepsEndsInTheDrawWithoutACounterProof(int players)
    {
        long accused = s_StallSeats[players - 1];
        HashSet<long> outcomes = new();
        for (int match = 0; match < 16; match++)
        {
            Lobby lobby = await StallAsync(players, new Stall { AccuserFrame = (_, _) => 210, AccusedFrame = _ => 410 });
            // Each remaining accuser repeats the draw for its own request.
            outcomes.Add(Removed(lobby)[0]);
            Assert.Empty(Board(lobby).Cleared);
        }
        Assert.Contains(s_StallSeats[0], outcomes);
        Assert.Contains(accused, outcomes);
    }

    [Theory]
    [MemberData(nameof(Seats))]
    public async Task TheRequestIsSentOnceAndRepeatedOnlyWhileUnanswered(int players)
    {
        Stall stall = new() { AccuserFrame = (_, _) => 400, AccusedFrame = _ => 410 };
        await StallAsync(players, stall, seconds: Confirmed + Setup + 10);
        Assert.NotEmpty(stall.ProveSeconds);
        // Unanswered requests repeat every resend delay, never with every report.
        Assert.All(stall.ProveSeconds.Zip(stall.ProveSeconds.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 2));
    }

    public static TheoryData<string> Unanswered => ["withhold", "otherFrame"];

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task AnAccusedThatNeverSignsTheRequestedFrameIsRemoved(string kind)
    {
        for (int match = 0; match < 8; match++)
        {
            Lobby lobby = await ProveAsync((second, ask) => kind == "withhold" ? null : (98101L, Proof(98103, 2, 1000 + (uint)second * 10)), _ => 400);
            Assert.Equal(new long[] { 98103 }, Removed(lobby));
        }
    }

    public static TheoryData<string> Undelivered => ["keepalive", "key", "slot", "replay"];

    [Theory]
    [MemberData(nameof(Undelivered))]
    public async Task AnAccusedWithoutGenuineSignedFramesOverTheBridgeIsRemoved(string kind)
    {
        Lobby lobby = await AccuseThirdAsync(Confirmed + 5, second => kind switch
        {
            "keepalive" => null,
            "key" => Proof(98103, 2, 1000 + (uint)second * 10, signer: 98101),
            "slot" => Proof(98103, 1, 1000 + (uint)second * 10),
            _ => second < 5 ? Proof(98103, 2, 2000 + (uint)second) : Proof(98103, 2, 1000 + (uint)second * 10)
        });
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    [Fact]
    public async Task APlayerWhoStarvesOneVictimIsRemovedAndNotTheVictim()
    {
        Lobby lobby = await StartAsync(2, (98101, 0), (98102, 1), (98103, 2), (98104, 3));
        for (int second = 0; second < Confirmed + Setup + 5 && Removed(lobby).Count == 0; second++)
        {
            await ReportAtFrameAsync(lobby, 98104, 100, Ok(98101), Ok(98102), Silent(98103));
            await ReportAtFrameAsync(lobby, 98101, 110, Ok(98102), Ok(98103), Silent(98104));
            await ReportAtFrameAsync(lobby, 98102, 110, Ok(98101), Ok(98103), Silent(98104));
            await ReportAtFrameAsync(lobby, 98103, 110, Ok(98101), Ok(98102), Silent(98104));
            Tick();
        }
        Assert.Equal(new long[] { 98103 }, Removed(lobby));
    }

    [Fact]
    public async Task TimeTheOpponentWasBlamedNeverCountsAgainstAPlayer()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < Confirmed + 32; second++)
        {
            await ReportAsync(lobby, 98101, second < 30 ? Silent(98102) : Ok(98102));
            await ReportAsync(lobby, 98102, second >= 30 ? Silent(98101) : Ok(98101));
            if (second < 30 + Confirmed - 1) Assert.Empty(Removed(lobby));
            Tick();
        }
        Assert.Equal(new long[] { 98101 }, Removed(lobby));
    }

    [Fact]
    public async Task APeerThatDeliversOnceEveryThreeSecondsIsRemoved()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < 180 && Removed(lobby).Count == 0; second++)
        {
            await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, SilentMs = second % 3 * 1000 });
            await ReportAsync(lobby, 98102, Ok(98101));
            Tick();
        }
        Assert.Equal(new long[] { 98102 }, Removed(lobby));
    }

    [Fact]
    public async Task AThirtySecondHitchAloneNeverRemovesAPlayer()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        for (int second = 0; second < 180; second++)
        {
            await ReportAsync(lobby, 98101, new MatchPeerHealth { UserId = 98102, SilentMs = second is >= 10 and < 40 ? (second - 9) * 1000 : 0 });
            await ReportAsync(lobby, 98102, Ok(98101));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task AnAccusedThatInflatesItsFrameReachesTheDrawAtBest(int players)
    {
        long[] seats = [98101, 98102, 98103];
        long accused = seats[players - 1];
        HashSet<long> outcomes = new();
        for (int match = 0; match < 16; match++)
        {
            Lobby lobby = await StartAsync(2, seats.Take(players).Select((user, slot) => (user, slot)).ToArray());
            for (int second = 0; second < Confirmed + 2 * Setup + 5 && Removed(lobby).Count == 0; second++)
            {
                foreach (long user in seats.Take(players))
                {
                    MatchPeerHealth[] peers = seats.Take(players).Where(peer => peer != user)
                        .Select(peer => peer == accused ? Silent(peer) : Ok(peer)).ToArray();
                    await ReportAtFrameAsync(lobby, user, user == accused ? 400 + (uint)second * 1000 : 400,
                        user == accused ? peers.Select(peer => Ok(peer.UserId)).ToArray() : peers);
                }
                Tick();
            }
            outcomes.Add(Assert.Single(Removed(lobby)));
            Assert.Empty(Board(lobby).Cleared);
        }
        Assert.Contains(accused, outcomes);
    }

    [Fact]
    public async Task APlayerWhoseSeatWasDroppedStillReportsAndCountsAsConnected()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1));
        Assert.NotNull(await lobby.RemoveMemberAsync(98102));
        for (int second = 0; second < Budget + 5; second++)
        {
            await ReportAsync(lobby, 98101, Silent(98102));
            Assert.NotNull(await ReportAsync(lobby, 98102, Ok(98101)));
            Tick();
        }
        Assert.Empty(Removed(lobby));
    }

    [Fact]
    public async Task ALeaverOrderReachesAPlayerRemovedEarlierThatIsStillConnected()
    {
        Lobby lobby = await StartAsync(1, (98101, 0), (98102, 1), (98103, 2));
        for (int second = 0; second <= Confirmed && Removed(lobby).Count == 0; second++)
        {
            await ReportAsync(lobby, 98101, Silent(98102), Ok(98103));
            await ReportAsync(lobby, 98102, Silent(98101), Ok(98103));
            await ReportAsync(lobby, 98103, Ok(98101), Silent(98102));
            Tick();
        }
        Assert.Equal(new long[] { 98102 }, Removed(lobby));
        m_events.Clear();
        Assert.NotNull(await lobby.RemoveMemberAsync(98103, voluntary: true));
        Assert.Contains((98102L, "MatchReferee"), m_events);
    }
}
