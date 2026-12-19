using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

public class RefereeOrderTests
{
    private static RefereeLinkMeasure Link(long from, long to, int ms, string transport = LinkTransports.Direct) =>
        new(from, new(to, ms, null, null, transport, true));

    [Fact]
    public void DirectCountWinsThenLowerRoundTrip()
    {
        long[] players = [1, 2, 3];
        RefereeLinkMeasure[] links =
        [
            Link(1, 2, 100), Link(2, 1, 100),
            Link(1, 3, 10), Link(3, 1, 10),
            Link(2, 3, 15, LinkTransports.Relay), Link(3, 2, 15, LinkTransports.Relay)
        ];
        Assert.Equal(new long[] { 1, 3, 2 }, RefereeOrder.Rank(players, links, 10));
    }

    [Fact]
    public void UnconfirmedDirectClaimsCannotChangeTheRanking()
    {
        long[] players = [1, 2, 3];
        var order = RefereeOrder.Rank(players, [], 10);
        long last = order[^1];
        Assert.Equal(order, RefereeOrder.Rank(players, [Link(last, order[0], 1)], 10));
    }

    [Fact]
    public void RelayedPeersStillUseRoundTripToBreakTies()
    {
        long[] players = [1, 2, 3];
        RefereeLinkMeasure[] links =
        [
            Link(1, 2, 100, LinkTransports.Relay), Link(2, 1, 100, LinkTransports.Relay),
            Link(1, 3, 10, LinkTransports.Relay), Link(3, 1, 10, LinkTransports.Relay),
            Link(2, 3, 15, LinkTransports.Relay), Link(3, 2, 15, LinkTransports.Relay)
        ];
        Assert.Equal(new long[] { 3, 1, 2 }, RefereeOrder.Rank(players, links, 10));
    }

    [Fact]
    public void SeededTiesDoNotDependOnRosterEnumeration()
    {
        long[] players = [1, 2, 3];
        var order = RefereeOrder.Rank(players, [], 10);
        Assert.Equal(order, RefereeOrder.Rank(players.Reverse().ToArray(), [], 10));
        Assert.Contains(Enumerable.Range(11, 20), seed => !order.SequenceEqual(RefereeOrder.Rank(players, [], seed)));
    }

    [Fact]
    public void MeasuresExcludeExpiredAndUnrelatedPeers()
    {
        var board = new LinkHealthBoard();
        HashSet<long> players = [1, 2];
        var now = DateTimeOffset.UnixEpoch;
        board.Report(1, [Link(1, 2, 10).Link, Link(1, 3, 10).Link], now);
        Assert.Single(board.RefereeMeasures(players, now));
        Assert.Empty(board.RefereeMeasures(players, now + LinkHealthBoard.MaxAge + TimeSpan.FromSeconds(1)));
    }
}
