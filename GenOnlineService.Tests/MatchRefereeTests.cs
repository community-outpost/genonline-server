using GenOnlineService.Realtime;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class MatchRefereeTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly HashSet<long> Three = [1, 2, 3];

    private static MatchPeerHealth Peer(long id, bool silent = false) =>
        new() { UserId = id, SilentMs = silent ? 1000 : 0, LinkDown = silent };

    [Fact]
    public void CorroboratedLossWaitsForTheLossBudget()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 45; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            IReadOnlyList<long> first = board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, now)!;
            IReadOnlyList<long> secondReport = board.Report(2, 0, [Peer(1), Peer(3, true)], Three, connected, now)!;
            if (second < 45)
            {
                Assert.Empty(first);
                Assert.Empty(secondReport);
            }
            else
            {
                Assert.Equal(new long[] { 3 }, secondReport);
            }
        }
        Assert.Equal(new long[] { 3 }, board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(46)));
    }

    private static MatchPeerHealth Vote(long id, bool silent = true) => Peer(id, silent) with { Voted = true };

    [Fact]
    public void AVoteOfEveryoneElseRemovesAGonePlayerAtOnce()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        Assert.Empty(board.Report(1, 0, [Peer(2), Vote(3)], Three, connected, Start)!);
        Assert.Equal([3L], board.Report(2, 0, [Peer(1), Vote(3)], Three, connected, Start.AddSeconds(1))!);
        Assert.Single(board.Decisions);
    }

    [Fact]
    public void AVoteInATwoPlayerMatchRemovesTheGoneOpponentAtOnce()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> two = [1, 2];
        Assert.Equal([2L], board.Report(1, 0, [Vote(2)], two, new HashSet<long> { 1 }, Start)!);
    }

    [Theory]
    [InlineData("one vote missing")]
    [InlineData("still connected")]
    [InlineData("still heard by one")]
    [InlineData("old vote")]
    [InlineData("vote without silence")]
    public void AnIncompleteVoteKeepsTheLossBudget(string kind)
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = kind == "still connected" ? [1, 2, 3] : [1, 2];
        for (int second = 0; second < 30; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            bool speaks = kind != "old vote" || second == 0;
            if (speaks) board.Report(1, 0, [Peer(2), Vote(3, kind != "vote without silence")], Three, connected, now);
            if (kind == "old vote" && second < 6) continue;
            MatchPeerHealth other = kind switch
            {
                "one vote missing" => Peer(3, true),
                "still heard by one" => Vote(3, false),
                _ => Vote(3)
            };
            board.Report(2, 0, [Peer(1), other], Three, connected, now);
        }
        Assert.Empty(board.Removed);
    }

    [Fact]
    public void AVoteRemovesEveryGonePlayerItNames()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> four = [1, 2, 3, 4];
        HashSet<long> connected = [1, 2];
        board.Report(1, 0, [Peer(2), Vote(3), Vote(4)], four, connected, Start);
        Assert.Equal([3L, 4L], board.Report(2, 0, [Peer(1), Vote(3), Vote(4)], four, connected, Start)!);
    }

    [Fact]
    public void TheLastConnectedPlayerVotesOutEveryGonePlayer()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1];
        Assert.Empty(board.Report(1, 0, [Peer(2, true), Peer(3, true)], Three, connected, Start)!);
        Assert.Equal([2L, 3L], board.Report(1, 0, [Vote(2), Vote(3)], Three, connected, Start.AddSeconds(1))!);
    }

    [Fact]
    public void PlayersWhoLostEachOtherStillVoteOutAGonePlayer()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        Assert.Empty(board.Report(1, 0, [Peer(2, true), Vote(3)], Three, connected, Start)!);
        Assert.Equal([3L], board.Report(2, 0, [Peer(1, true), Vote(3)], Three, connected, Start.AddSeconds(1))!);
    }

    [Fact]
    public void AnObserverMustVoteToo()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        HashSet<long> observers = [9];
        IReadOnlyList<long> Both(int second)
        {
            board.Report(1, 0, [Peer(2), Vote(3)], Three, connected, Start.AddSeconds(second), observers: observers);
            return board.Report(2, 0, [Peer(1), Vote(3)], Three, connected, Start.AddSeconds(second), observers: observers)!;
        }
        Assert.Empty(Both(0));
        board.ObserverVotes(9, [Peer(1), Peer(2), Peer(3, true)], Start.AddSeconds(1));
        Assert.Empty(Both(1));
        board.ObserverVotes(9, [Peer(1), Peer(2), Vote(3)], Start.AddSeconds(2));
        Assert.Equal([3L], Both(2));
    }

    [Fact]
    public void AVoteAfterARestoreWaitsForTheReportsOfEveryPlayer()
    {
        MatchRefereeBoard board = MatchRefereeBoard.Restore(100, [], [], Start);
        HashSet<long> connected = [1, 2];
        Assert.Empty(board.Report(1, 0, [Peer(2), Vote(3)], Three, connected, Start)!);
        Assert.Equal([3L], board.Report(2, 0, [Peer(1), Vote(3)], Three, connected, Start.AddSeconds(1))!);
    }

    [Fact]
    public void ResumedGameplayCancelsPendingRemoval()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 120; second++)
        {
            bool silent = second < 40;
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2), Peer(3, silent)], Three, connected, now);
            Assert.Empty(board.Report(2, 0, [Peer(1), Peer(3, silent)], Three, connected, now)!);
        }
    }

    [Fact]
    public void RemovalHierarchyUsesServiceConnectivityThenHealthyLinksThenStableSeed()
    {
        HashSet<long> connected = [1];
        Dictionary<long, int> links = new() { [1] = 0, [2] = 9 };
        Assert.Equal(2, MatchRefereeBoard.SelectLoser(100, 1, 2, connected, links));
        connected.Add(2);
        Assert.Equal(1, MatchRefereeBoard.SelectLoser(100, 1, 2, connected, links));
        links[2] = 0;
        long winner = MatchRefereeBoard.SelectLoser(100, 1, 2, connected, links);
        Assert.Contains(winner, new long[] { 1, 2 });
        Assert.Equal(winner, MatchRefereeBoard.SelectLoser(100, 2, 1, connected, links));
    }

    [Fact]
    public void UncorroboratedOrUnauthorizedReportsCannotRemoveAPlayer()
    {
        MatchRefereeBoard board = new(100);
        for (int second = 0; second <= 65; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            Assert.Null(board.Report(9, 0, [Peer(3, true)], Three, Three, now));
            Assert.Empty(board.Report(1, 0, [Peer(2), Peer(3, true)], Three, Three, now)!);
            Assert.Empty(board.Report(2, 0, [Peer(1), Peer(3)], Three, Three, now)!);
            Assert.Empty(board.Report(3, 0, [Peer(1), Peer(2)], Three, Three, now)!);
        }
    }

    [Fact]
    public void MutualFailureWaitsAndUsesTheHierarchyRegardlessOfReportOrder()
    {
        HashSet<long> two = [1, 2];
        long Run(bool reverse)
        {
            MatchRefereeBoard board = new(100);
            IReadOnlyList<long> removed = [];
            for (int second = 0; second <= 55; second++)
            {
                long first = reverse ? 2 : 1;
                long other = reverse ? 1 : 2;
                board.Report(first, 0, [Peer(other, true)], two, two, Start.AddSeconds(second));
                board.Report(other, 0, [Peer(first, true)], two, two, Start.AddSeconds(second));
                removed = board.Removed;
                if (second < 55) Assert.Empty(removed);
            }
            return Assert.Single(removed);
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void ReportGapCannotCountAsContinuousEvidence()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 30; second++)
        {
            board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(second));
            board.Report(2, 0, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(second));
        }
        board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(90));
        Assert.Empty(board.Report(2, 0, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(90))!);
    }

    [Fact]
    public void MutualFailureKeepsItsTimerWhenOneEndpointLosesTheService()
    {
        MatchRefereeBoard board = new(100);
        for (int second = 0; second <= 45; second++)
        {
            HashSet<long> connected = second < 30 ? [1, 2, 3] : [1, 3];
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2, true), Peer(3)], Three, connected, now);
            if (second < 30) board.Report(2, 0, [Peer(1, true), Peer(3)], Three, connected, now);
            board.Report(3, 0, [Peer(1), Peer(2)], Three, connected, now);
            if (second < 45) Assert.Empty(board.Removed);
        }
        Assert.Equal(new long[] { 2 }, board.Removed);
    }

    [Fact]
    public void ForgedDurationAndDuplicatesCannotShortenTheMinute()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        MatchPeerHealth forged = new() { UserId = 3, SilentMs = int.MaxValue, LinkDown = true };
        Assert.Empty(board.Report(1, 0, [Peer(2), forged], Three, connected, Start)!);
        Assert.Empty(board.Report(2, 0, [Peer(1), forged], Three, connected, Start)!);
        Assert.Empty(board.Report(1, 0, [forged], Three, connected, Start.AddSeconds(1))!);
        Assert.Null(board.Report(2, 0, [Peer(1), forged, forged], Three, connected, Start.AddSeconds(1)));
        Assert.Empty(board.Removed);
    }

    [Fact]
    public void WireNamesMatchTheClientContract()
    {
        var options = RealtimeJson.Create();
        string request = System.Text.Json.JsonSerializer.Serialize(new ReportMatchHealthRequest
        {
            MatchId = 42, Frame = 7, Peers = [Peer(2, true)]
        }, options);
        Assert.Equal("{\"matchId\":42,\"frame\":7,\"peers\":[{\"userId\":2,\"silentMs\":1000,\"linkDown\":true}]}", request);
        string order = System.Text.Json.JsonSerializer.Serialize(new MatchRefereeEvent { MatchId = 42, Removed = [2] }, options);
        Assert.Equal("{\"matchId\":42,\"removed\":[2],\"bridges\":[],\"bridgeRevision\":0}", order);
        string transports = System.Text.Json.JsonSerializer.Serialize(new SetPeerTransportsRequest { RefereeVersion = 1 }, options);
        Assert.Contains("\"refereeVersion\":1", transports);
        Assert.Contains("\"matchPublicKey\":\"AAEC\"", System.Text.Json.JsonSerializer.Serialize(new SetPeerTransportsRequest { MatchPublicKey = "AAEC" }, options));
        Assert.Contains("\"matchKeys\":{\"2\":\"AAEC\"}", System.Text.Json.JsonSerializer.Serialize(
            new GameStartEvent { MatchKeys = new Dictionary<string, string> { ["2"] = "AAEC" } }, options));
        Assert.Contains("\"matchKeys\":{\"2\":\"AAEC\"}", System.Text.Json.JsonSerializer.Serialize(
            new LobbyStart { MatchKeys = new Dictionary<string, string> { ["2"] = "AAEC" } }, options));
        BridgePacketRequest packet = System.Text.Json.JsonSerializer.Deserialize<BridgePacketRequest>(
            "{\"matchId\":42,\"to\":2,\"attempt\":3,\"payload\":\"AAEC\",\"frameProof\":{\"frame\":7,\"signed\":\"AAEC\",\"signature\":\"AAEC\"}}", options)!;
        Assert.Equal(7u, packet.FrameProof!.Frame);
        Assert.Equal(new byte[] { 0, 1, 2 }, packet.FrameProof.Signed);
        Assert.Equal(new byte[] { 0, 1, 2 }, packet.FrameProof.Signature);
    }


    [Fact]
    public void RemovingOnePlayerDoesNotRestartOtherLossTimers()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> members = [1, 2, 3, 4];
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2), Peer(3, true), Peer(4, true)], members, connected, now);
            board.Report(2, 0, [Peer(1), Peer(3, true), Peer(4, true)], members, connected, now);
        }
        Assert.Equal(new long[] { 3, 4 }, board.Removed);
    }


    [Fact]
    public void StalledLockstepWithOneBrokenLinkDoesNotRemoveBystander()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> players = [1, 2, 3];
        for (int second = 1; second <= 61; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            foreach (long a in players)
            {
                List<MatchPeerHealth> peers = new();
                foreach (long b in players)
                {
                    if (a != b) peers.Add(new MatchPeerHealth { UserId = b, SilentMs = second * 1000, LinkDown = a != 1 && b != 1 });
                }
                board.Report(a, 0, peers, players, players, now);
            }
        }
        Assert.DoesNotContain(1L, board.Removed);
    }

    [Fact]
    public void DistinctSilentPeerCanBeCorroboratedOnConnectedLinks()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2, 3];
        MatchPeerHealth silent = new() { UserId = 3, SilentMs = 1000, LinkDown = false };
        for (int second = 0; second <= 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2), silent], Three, connected, now);
            board.Report(2, 0, [Peer(1), silent], Three, connected, now);
            board.Report(3, 0, [Peer(1), Peer(2)], Three, connected, now);
        }
        Assert.Equal(new long[] { 3 }, board.Removed);
    }

    [Fact]
    public void AuthorizedSubsetsDoNotVoteForOmittedPeers()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> members = [1, 2, 3, 4];
        HashSet<long> connected = [1, 2, 3, 4];
        for (int second = 0; second <= 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2), Peer(3, true)], members, connected, now);
            board.Report(2, 0, [Peer(1), Peer(3, true)], members, connected, now);
        }
        Assert.Equal(new long[] { 3 }, board.Removed);
        Assert.DoesNotContain(4L, board.Removed);
    }

    [Fact]
    public void InvalidReportsDoNotRefreshEvidenceOrAuthorizeAReply()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 30; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, now);
            board.Report(2, 0, [Peer(1), Peer(3, true)], Three, connected, now);
        }
        for (int second = 31; second < 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            Assert.Null(board.Report(1, 0, [Peer(2), Peer(3, true), Peer(99)], Three, connected, now));
            Assert.Null(board.Report(2, 0, [Peer(1), Peer(3, true), Peer(99)], Three, connected, now));
        }
        board.Report(1, 0, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(60));
        board.Report(2, 0, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(60));
        Assert.Empty(board.Removed);
    }

    [Fact]
    public void BridgedFramesAreStoredOnlyEveryConfirmationSpan()
    {
        MatchRefereeBoard board = new(100);
        int stored = Enumerable.Range(1, 60).Count(frame => board.NoteVerifiedFrame(1, 2, (uint)frame, Start));
        Assert.Equal(2, stored);
        Assert.Equal(2, board.Changes);
        Assert.Equal(60u, board.VerifiedFrames.Single().Frame);
    }

    // The client's fixed vector from ConnectionManager::buildSignedFrame, seed 0102...1f20.
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(27, false)]
    public void TheClientGoldenFrameVerifiesAndAnyFlippedBitFails(int flip, bool valid)
    {
        byte[] signed = Convert.FromHexString("474f534601efcdab89674523019210000000000000032c0100000000");
        byte[] key = Convert.FromHexString("79b5562e8fe654f94078b112e8a98ba7901f853ae695bed7e0e3910bad049664");
        byte[] signature = Convert.FromHexString("725572f31b35a5dd7798032c58e7196d89524c9f31c109e841378a33a71def4b8096ab2cfa7054d97dffd74049968842e7ce5768c1d4113b13b1f2c4608bec08");
        if (flip >= 0) signed[flip] ^= 1;
        MatchFrameProofRequest proof = new() { Frame = 300, Signed = signed, Signature = signature };
        Assert.Equal(valid, MatchFrameProof.Verify(key, 0x0123456789abcdef, 4242, 3, proof));
        signed[flip < 0 ? 27 : flip] ^= 1;
        signature[^1] ^= 0x01;
        Assert.False(MatchFrameProof.Verify(key, 0x0123456789abcdef, 4242, 3, proof));
    }

    [Fact]
    public void TheClientGoldenCounterProofVerifiesForTheAccuserOnly()
    {
        byte[] signed = Convert.FromHexString("474f534601efcdab8967452301611e000000000000012b0100000000");
        byte[] key = Convert.FromHexString("79b5562e8fe654f94078b112e8a98ba7901f853ae695bed7e0e3910bad049664");
        byte[] signature = Convert.FromHexString("a869243bb180e42ade7d35bd05cd538383a8c3b8024f6f6d750ff1b382ed30a673a5ff74cdc2caa80b27c1f4cc88086ca62a729ff3f768b670878a728c1c420a");
        MatchFrameProofRequest counter = new() { Frame = 299, Signed = signed, Signature = signature };
        Assert.True(MatchFrameProof.Verify(key, 0x0123456789abcdef, 7777, 1, counter));
        Assert.False(MatchFrameProof.Verify(key, 0x0123456789abcdef, 7778, 1, counter));
        Assert.False(MatchFrameProof.Verify(key, 0x0123456789abcdef, 7777, 2, counter));
        Assert.False(MatchFrameProof.Verify(key, 0x0123456789abcdef, 7777, 1, counter with { Frame = 400 }));
    }

}
