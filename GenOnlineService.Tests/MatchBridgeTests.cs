using GenOnlineService.Realtime;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class MatchBridgeTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly HashSet<long> Players = [1, 2, 3];
    private static MatchPeerHealth Peer(long id, int silent = 0, bool down = false, int attempt = 0, bool ready = false) =>
        new() { UserId = id, SilentMs = silent, LinkDown = down, BridgeAttempt = attempt, RouteReady = ready };

    [Fact]
    public void OneReportOpensOnlyThePairAndBothEndpointsMustConfirmTheSameAttempt()
    {
        MatchBridgeTable table = new();
        Assert.Empty(table.Update(1, [Peer(2, 2999), Peer(3)], Players, Players, Start));
        MatchBridgeChange open = Assert.Single(table.Update(1, [Peer(2, 3000), Peer(3)], Players, Players, Start.AddSeconds(1)));
        Assert.True(open.Opened);
        Assert.True(table.IsOpen(2, 1, open.Attempt));
        Assert.False(table.IsOpen(1, 3, open.Attempt));
        Assert.Equal(new MatchBridgePeer(2, open.Attempt), Assert.Single(table.For(1)));
        Assert.Equal(new MatchBridgePeer(1, open.Attempt), Assert.Single(table.For(2)));
        Assert.Empty(table.For(3));
        Assert.Empty(table.Update(1, [Peer(2, attempt: open.Attempt, ready: true)], Players, Players, Start.AddSeconds(2)));
        Assert.Empty(table.Update(2, [Peer(1, attempt: open.Attempt + 1, ready: true)], Players, Players, Start.AddSeconds(3)));
        MatchBridgeChange close = Assert.Single(table.Update(2, [Peer(1, attempt: open.Attempt, ready: true)], Players, Players, Start.AddSeconds(4)));
        Assert.False(close.Opened);
        Assert.False(table.IsOpen(1, 2, open.Attempt));
        Assert.Empty(table.Update(1, [Peer(2, 3000, attempt: open.Attempt), Peer(3)], Players, Players, Start.AddSeconds(5)));
        MatchBridgeChange reopened = Assert.Single(table.Update(1, [Peer(2, 3000), Peer(3)], Players, Players, Start.AddSeconds(6)));
        Assert.True(reopened.Attempt > open.Attempt);
    }

    [Fact]
    public void ALinkReportedDownThatStillDeliversOpensNoBridge()
    {
        MatchBridgeTable table = new();
        Assert.Empty(table.Update(1, [Peer(2, down: true), Peer(3)], Players, Players, Start));
        Assert.Single(table.Update(1, [Peer(2, 3000, down: false), Peer(3)], Players, Players, Start));
    }

    [Fact]
    public void BridgeDoesNotExpireAndStaleReadinessCannotCloseIt()
    {
        MatchBridgeTable table = new();
        int attempt = Assert.Single(table.Update(1, [Peer(2, 3000), Peer(3)], Players, Players, Start)).Attempt;
        Assert.Empty(table.Update(1, [Peer(2, attempt: attempt, ready: true)], Players, Players, Start.AddSeconds(1)));
        Assert.Empty(table.Update(2, [Peer(1, attempt: attempt, ready: true)], Players, Players, Start.AddMinutes(5)));
        Assert.True(table.IsOpen(1, 2, attempt));
        Assert.Empty(table.Update(1, [Peer(2, attempt: attempt, ready: false)], Players, Players, Start.AddMinutes(5)));
        Assert.True(table.IsOpen(1, 2, attempt));
        Assert.Single(table.Remove(2));
        Assert.False(table.IsOpen(1, 2, attempt));
    }

    [Fact]
    public void InvalidOrUnrelatedEndpointsCannotOpenABridge()
    {
        MatchBridgeTable table = new();
        Assert.Empty(table.Update(9, [Peer(2, 3000), Peer(3)], Players, Players, Start));
        Assert.Empty(table.Update(1, [Peer(9, 3000), Peer(3)], Players, Players, Start));
        HashSet<long> connected = [1, 3];
        Assert.Empty(table.Update(1, [Peer(2, 3000), Peer(3)], Players, connected, Start));
        Assert.Empty(table.For(1));
    }

    [Fact]
    public void RelayBoundsPayloadAndPerDirectionBandwidthAndCloses()
    {
        MatchBridgeRelay relay = new();
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.False(relay.TryEnqueue(1, MatchBridgeRelay.MaxPayload + 1, Start, () => blocked.Task));
        for (int i = 0; i < 32; i++) Assert.True(relay.TryEnqueue(1, MatchBridgeRelay.MaxPayload, Start, () => blocked.Task));
        Assert.False(relay.TryEnqueue(1, MatchBridgeRelay.MaxPayload, Start, () => blocked.Task));
        Assert.True(relay.TryEnqueue(2, MatchBridgeRelay.MaxPayload, Start, () => blocked.Task));
        relay.Close();
        Assert.False(relay.TryEnqueue(2, 1, Start, () => blocked.Task));
        blocked.SetResult();
    }

    [Fact]
    public void FreshRaceNeverInheritsTurnAndRejectsOldFailure()
    {
        PeerPairs pairs = new();
        PeerPairState first = pairs.Restart(1, 2, false, true, 0);
        PeerPairState turn = pairs.Request(1, 2, first.Attempt, true, 1)!.Value;
        Assert.Equal(ConnectionOrder.RelayStep, turn.Step);
        PeerPairState fresh = pairs.RestartFresh(1, 2, true, 2);
        Assert.Equal(ConnectionOrder.RaceStep, fresh.Step);
        Assert.Null(pairs.Request(1, 2, turn.Attempt, true, 3));
        Assert.Null(pairs.Request(1, 2, null, true, 3));
        Assert.Equal(ConnectionOrder.RelayStep, pairs.Request(1, 2, fresh.Attempt, true, 4)!.Value.Step);
        Assert.Equal(ConnectionOrder.RelayStep, pairs.Request(1, 2, null, true, 6000)!.Value.Step);
    }

    [Fact]
    public void NullAttemptCanRequestReplacementDuringBridgeButStaleRelayFailureIsSuppressed()
    {
        Assert.False(Lobby.SuppressBridgeSignallingRequest(7, null, ConnectionOrder.RelayStep));
        Assert.True(Lobby.SuppressBridgeSignallingRequest(7, 3, ConnectionOrder.RelayStep));
        Assert.False(Lobby.SuppressBridgeSignallingRequest(7, 3, ConnectionOrder.RaceStep));
    }

    [Fact]
    public void BridgeEligibilityExcludesLegacyBystanderWithoutBlockingV2Pair()
    {
        Dictionary<long, int> versions = new() { [1] = 2, [2] = 2, [3] = 1 };
        Assert.Equal(new HashSet<long> { 1, 2 }, Lobby.BridgeCapableUsers([1, 2, 3], versions));
    }

    [Fact]
    public void CommonStallsDoNotOpenEveryPairAndSnapshotsAreVersioned()
    {
        MatchBridgeTable table = new();
        Assert.Empty(table.Update(1, [Peer(2, 5000), Peer(3, 5000)], Players, Players, Start));
        Assert.Equal(0, table.Revision);
        int attempt = Assert.Single(table.Update(1, [Peer(2, 3000), Peer(3)], Players, Players, Start)).Attempt;
        Assert.Equal(1, table.Revision);
        table.Update(1, [Peer(2, attempt: attempt, ready: true)], Players, Players, Start.AddSeconds(1));
        table.Update(2, [Peer(1, attempt: attempt, ready: true)], Players, Players, Start.AddSeconds(1));
        Assert.Equal(2, table.Revision);
        Assert.Empty(table.For(1));
    }

    [Fact]
    public async Task RelayDropsBackpressureWithoutBlockingControl()
    {
        MatchBridgeRelay relay = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(relay.TryEnqueue(1, 1, Start, () => { entered.SetResult(); return release.Task; }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 64; i++) Assert.True(relay.TryEnqueue(1, 1, Start, () => Task.CompletedTask));
        Assert.False(relay.TryEnqueue(1, 1, Start, () => Task.CompletedTask));
        relay.Close();
        release.SetResult();
    }

    [Fact]
    public void BridgeWireNamesAndPayloadMatchTheClient()
    {
        var options = RealtimeJson.Create();
        string request = System.Text.Json.JsonSerializer.Serialize(new BridgePacketRequest
        {
            MatchId = 42, To = 2, Attempt = 7, Payload = [1, 2, 3]
        }, options);
        Assert.Equal("{\"matchId\":42,\"to\":2,\"attempt\":7,\"payload\":\"AQID\"}", request);
        string packet = System.Text.Json.JsonSerializer.Serialize(new BridgePacketEvent
        {
            MatchId = 42, From = 1, Attempt = 7, Payload = [1, 2, 3]
        }, options);
        Assert.Equal("{\"matchId\":42,\"from\":1,\"attempt\":7,\"payload\":\"AQID\"}", packet);
        string snapshot = System.Text.Json.JsonSerializer.Serialize(new MatchRefereeEvent
        {
            MatchId = 42, Bridges = [new MatchBridgePeer(2, 7)], BridgeRevision = 3
        }, options);
        Assert.Equal("{\"matchId\":42,\"removed\":[],\"bridges\":[{\"peerId\":2,\"attempt\":7}],\"bridgeRevision\":3}", snapshot);
        string signal = System.Text.Json.JsonSerializer.Serialize(new StartSignallingEvent { BridgeAttempt = 7 }, options);
        Assert.Contains("\"bridgeAttempt\":7", signal);
    }

    [Fact]
    public void ProofRequestAndRelayedProofWireShapesMatchTheContract()
    {
        var options = RealtimeJson.Create();
        string ask = System.Text.Json.JsonSerializer.Serialize(new MatchRefereeEvent
        {
            MatchId = 42, ProveFrame = new MatchProveFrame { Accuser = 2, Frame = 401 }
        }, options);
        Assert.Equal("{\"matchId\":42,\"removed\":[],\"bridges\":[],\"bridgeRevision\":0,\"proveFrame\":{\"accuser\":2,\"frame\":401}}", ask);
        string packet = System.Text.Json.JsonSerializer.Serialize(new BridgePacketEvent
        {
            MatchId = 42, From = 1, Attempt = 7, Payload = [1, 2, 3],
            FrameProof = new MatchFrameProofRequest { Frame = 401, Signed = [4, 5, 6], Signature = [7, 8, 9] }
        }, options);
        Assert.Equal("{\"matchId\":42,\"from\":1,\"attempt\":7,\"payload\":\"AQID\",\"frameProof\":{\"frame\":401,\"signed\":\"BAUG\",\"signature\":\"BwgJ\"}}", packet);
    }

}
