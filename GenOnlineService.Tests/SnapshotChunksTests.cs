using GenOnlineService.Realtime;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class SnapshotChunksTests
{
	private static int[] Counts(Range[] part, params int[] totals) => part.Select((range, i) => range.GetOffsetAndLength(totals[i]).Length).ToArray();

	[Fact]
	public void ASmallSnapshotIsOnePart()
	{
		List<Range[]> parts = SnapshotChunks.Plan(100, (3, 1), (0, 1), (2, 1));
		Assert.Single(parts);
		Assert.Equal([3, 0, 2], Counts(parts[0], 3, 0, 2));
	}

	[Fact]
	public void AnEmptySnapshotIsStillOnePart()
	{
		List<Range[]> parts = SnapshotChunks.Plan(100, (0, 1), (0, 1));
		Assert.Single(parts);
		Assert.Equal([0, 0], Counts(parts[0], 0, 0));
	}

	[Fact]
	public void EveryEntryGoesOutOnceInListOrderAndNoPartPassesTheBudget()
	{
		(int Count, int Weight)[] lists = [(250, 1), (5111, 1), (7, 30), (120, 3)];
		List<Range[]> parts = SnapshotChunks.Plan(100, lists);

		int[] sent = new int[lists.Length];
		foreach (Range[] part in parts)
		{
			int cost = 0;
			for (int i = 0; i < lists.Length; i++)
			{
				(int offset, int length) = part[i].GetOffsetAndLength(lists[i].Count);
				// a part continues each list where the part before stopped
				Assert.True(length == 0 || offset == sent[i]);
				sent[i] += length;
				cost += length * lists[i].Weight;
			}
			Assert.InRange(cost, 1, 100);
		}
		Assert.Equal(lists.Select(l => l.Count), sent);
	}

	[Fact]
	public void AnEntryHeavierThanTheBudgetGoesOutAlone()
	{
		List<Range[]> parts = SnapshotChunks.Plan(10, (2, 30));
		Assert.Equal(2, parts.Count);
		Assert.All(parts, part => Assert.Equal([1], Counts(part, 2)));
	}

	private static Member[] Members(int count) => Enumerable.Range(1, count).Select(i => new Member { Id = i }).ToArray();

	[Fact]
	public void AClientThatDoesNotJoinPartsGetsTheWholeSnapshot()
	{
		FriendsEvent snapshot = new FriendsEvent { Outgoing = Members(5111) };
		Assert.Same(snapshot, Assert.Single(SnapshotChunks.Split(snapshot, parts: false)));
	}

	[Fact]
	public void TheFriendsPartsJoinBackToTheSnapshot()
	{
		FriendsEvent snapshot = new FriendsEvent { Incoming = Members(226), Outgoing = Members(5111), Blocked = Members(2372) };
		IReadOnlyList<FriendsEvent> parts = SnapshotChunks.Split(snapshot, parts: true);

		Assert.Equal(Enumerable.Range(0, parts.Count), parts.Select(p => p.Part));
		Assert.All(parts.SkipLast(1), p => Assert.True(p.More));
		Assert.False(parts[^1].More);
		Assert.All(parts, p => Assert.InRange(p.Friends.Count + p.Incoming.Count + p.Outgoing.Count + p.Blocked.Count, 1, SnapshotChunks.Budget));
		Assert.Equal(snapshot.Incoming, parts.SelectMany(p => p.Incoming));
		Assert.Equal(snapshot.Outgoing, parts.SelectMany(p => p.Outgoing));
		Assert.Equal(snapshot.Blocked, parts.SelectMany(p => p.Blocked));
	}

	[Fact]
	public void ASmallSnapshotInPartsSerializesLikeTheWholeSnapshot()
	{
		ChannelMembersEvent snapshot = new ChannelMembersEvent { ChannelId = 3, Members = Members(4) };
		string whole = System.Text.Json.JsonSerializer.Serialize(snapshot);
		Assert.Equal(whole, System.Text.Json.JsonSerializer.Serialize(Assert.Single(SnapshotChunks.Split(snapshot, parts: true))));
	}

	[Theory]
	[InlineData("1", true)]
	[InlineData("", false)]
	[InlineData(null, false)]
	[InlineData("0", false)]
	public void OnlyAClientThatAsksGetsChunks(string? header, bool chunked)
	{
		Assert.Equal(chunked, SnapshotChunks.Wanted(header));
	}
}
