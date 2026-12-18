using GenOnlineService.Realtime;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GenOnlineService.Tests;

public class MatchRefereeTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly HashSet<long> Three = [1, 2, 3];

    private static MatchPeerHealth Peer(long id, bool silent = false) =>
        new() { UserId = id, SilentMs = silent ? 1000 : 0, LinkDown = silent };

    [Fact]
    public void CorroboratedLossWaitsForTheFullMinute()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            IReadOnlyList<long> first = board.Report(1, (uint)second, [Peer(2), Peer(3, true)], Three, connected, now)!;
            IReadOnlyList<long> secondReport = board.Report(2, (uint)second, [Peer(1), Peer(3, true)], Three, connected, now)!;
            if (second < 60)
            {
                Assert.Empty(first);
                Assert.Empty(secondReport);
            }
            else
            {
                Assert.Equal(new long[] { 3 }, secondReport);
            }
        }
        Assert.Equal(new long[] { 3 }, board.Report(1, 61, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(61)));
    }

    [Fact]
    public void ResumedGameplayCancelsPendingRemoval()
    {
        MatchRefereeBoard board = new(100);
        HashSet<long> connected = [1, 2];
        for (int second = 0; second <= 119; second++)
        {
            bool silent = second != 59;
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, (uint)second, [Peer(2), Peer(3, silent)], Three, connected, now);
            Assert.Empty(board.Report(2, (uint)second, [Peer(1), Peer(3, silent)], Three, connected, now)!);
        }
        Assert.Equal(new long[] { 3 }, board.Report(1, 120, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(120)));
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
            Assert.Null(board.Report(9, (uint)second, [Peer(3, true)], Three, Three, now));
            Assert.Empty(board.Report(1, (uint)second, [Peer(2), Peer(3, true)], Three, Three, now)!);
            Assert.Empty(board.Report(2, (uint)second, [Peer(1), Peer(3)], Three, Three, now)!);
            Assert.Empty(board.Report(3, (uint)second, [Peer(1), Peer(2)], Three, Three, now)!);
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
            for (int second = 0; second <= 60; second++)
            {
                long first = reverse ? 2 : 1;
                long other = reverse ? 1 : 2;
                board.Report(first, (uint)second, [Peer(other, true)], two, two, Start.AddSeconds(second));
                board.Report(other, (uint)second, [Peer(first, true)], two, two, Start.AddSeconds(second));
                removed = board.Removed;
                if (second < 60) Assert.Empty(removed);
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
            board.Report(1, (uint)second, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(second));
            board.Report(2, (uint)second, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(second));
        }
        board.Report(1, 90, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(90));
        Assert.Empty(board.Report(2, 90, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(90))!);
    }

    [Fact]
    public void MutualFailureKeepsItsTimerWhenOneEndpointLosesTheService()
    {
        MatchRefereeBoard board = new(100);
        for (int second = 0; second <= 60; second++)
        {
            HashSet<long> connected = second < 30 ? [1, 2, 3] : [1, 3];
            DateTimeOffset now = Start.AddSeconds(second);
            board.Report(1, (uint)second, [Peer(2, true), Peer(3)], Three, connected, now);
            if (second < 30) board.Report(2, (uint)second, [Peer(1, true), Peer(3)], Three, connected, now);
            board.Report(3, (uint)second, [Peer(1), Peer(2)], Three, connected, now);
            if (second < 60) Assert.Empty(board.Removed);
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
        Assert.Empty(board.Report(1, 1, [forged], Three, connected, Start.AddSeconds(1))!);
        Assert.Null(board.Report(2, 1, [Peer(1), forged, forged], Three, connected, Start.AddSeconds(1)));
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
            board.Report(1, (uint)second, [Peer(2), Peer(3, true), Peer(4, true)], members, connected, now);
            board.Report(2, (uint)second, [Peer(1), Peer(3, true), Peer(4, true)], members, connected, now);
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
                board.Report(a, 42, peers, players, players, now);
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
            board.Report(1, (uint)second, [Peer(2), silent], Three, connected, now);
            board.Report(2, (uint)second, [Peer(1), silent], Three, connected, now);
            board.Report(3, (uint)second, [Peer(1), Peer(2)], Three, connected, now);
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
            board.Report(1, (uint)second, [Peer(2), Peer(3, true)], members, connected, now);
            board.Report(2, (uint)second, [Peer(1), Peer(3, true)], members, connected, now);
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
            board.Report(1, (uint)second, [Peer(2), Peer(3, true)], Three, connected, now);
            board.Report(2, (uint)second, [Peer(1), Peer(3, true)], Three, connected, now);
        }
        for (int second = 31; second < 60; second++)
        {
            DateTimeOffset now = Start.AddSeconds(second);
            Assert.Null(board.Report(1, (uint)second, [Peer(2), Peer(3, true), Peer(99)], Three, connected, now));
            Assert.Null(board.Report(2, (uint)second, [Peer(1), Peer(3, true), Peer(99)], Three, connected, now));
        }
        board.Report(1, 60, [Peer(2), Peer(3, true)], Three, connected, Start.AddSeconds(60));
        board.Report(2, 60, [Peer(1), Peer(3, true)], Three, connected, Start.AddSeconds(60));
        Assert.Empty(board.Removed);
    }

}
