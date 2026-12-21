using System.Text.Json;
using GenOnlineService.Realtime;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests
{
	public class LinkHealthTests
	{
		private static readonly DateTimeOffset s_t0 = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
		private static readonly IReadOnlySet<long> s_members = new HashSet<long> { 1, 2, 3 };

		private static LinkMeasure Link(long peer, int rtt = 40, double? loss = null, int? jitter = null, string transport = "direct", bool connected = true) =>
			new LinkMeasure(peer, rtt, loss, jitter, transport, connected);

		private static PlayerHealth Of(IReadOnlyList<PlayerHealth> players, long user) => players.Single(p => p.UserId == user);

		[Theory]
		[InlineData(40, null, null, 5)]
		[InlineData(150, null, null, 5)]
		[InlineData(151, null, null, 4)]
		[InlineData(300, null, null, 3)]
		[InlineData(500, null, null, 2)]
		[InlineData(501, null, null, 1)]
		[InlineData(40, 2.0, null, 4)]
		[InlineData(40, 20.0, null, 2)]
		[InlineData(40, 20.5, null, 1)]
		[InlineData(40, null, 61, 3)]
		[InlineData(40, 0.0, 201, 1)]
		public void ScoreIsTheWorstOfRoundTripLossAndJitter(int rtt, double? loss, int? jitter, int bars)
		{
			Assert.Equal(bars, LinkScoring.Bars(Link(2, rtt, loss, jitter)));
		}

		[Fact]
		public void UnconnectedLinkIsTheWorst()
		{
			Assert.Equal(LinkScoring.Disconnected, LinkScoring.Bars(Link(2, 1, 0, 0, connected: false)));
		}

		[Fact]
		public void PlayerIsRatedByTheWorstLink()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2, 40), Link(3, 400)], s_t0);

			IReadOnlyList<PlayerHealth> players = board.Snapshot(s_members, s_t0);

			Assert.Equal(2, Of(players, 1).Bars);
			Assert.Equal(5, Of(players, 2).Bars);
			Assert.Equal(2, Of(players, 3).Bars);
		}

		[Fact]
		public void WorseOfBothDirectionsCountsSoAReporterCannotLookGood()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2, 20)], s_t0);
			board.Report(2, [Link(1, 450)], s_t0);

			IReadOnlyList<PlayerHealth> players = board.Snapshot(s_members, s_t0);

			Assert.Equal(2, Of(players, 1).Bars);
			Assert.Equal(2, Of(players, 2).Bars);
			Assert.Equal(20, Of(players, 1).Links.Single().RttMs);
		}

		[Fact]
		public void RelayedWhenEitherDirectionIsRelayed()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2)], s_t0);
			board.Report(2, [Link(1, transport: "relay")], s_t0);

			PlayerHealth one = Of(board.Snapshot(s_members, s_t0), 1);

			Assert.True(one.Relayed);
			Assert.Equal("relay", one.Links.Single().Transport);
		}

		[Fact]
		public void EntriesExpireAfterFortyFiveSeconds()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2)], s_t0);

			Assert.Equal(2, board.Snapshot(s_members, s_t0.AddSeconds(45)).Count);
			Assert.Empty(board.Snapshot(s_members, s_t0.AddSeconds(46)));
		}

		[Fact]
		public void LeavingMemberDropsOutOfEveryList()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2), Link(3, 400)], s_t0);

			IReadOnlyList<PlayerHealth> players = board.Snapshot(new HashSet<long> { 1, 2 }, s_t0);

			Assert.Equal(5, Of(players, 1).Bars);
			Assert.Equal(2L, Of(players, 1).Links.Single().UserId);
			Assert.DoesNotContain(players, p => p.UserId == 3);
		}

		[Fact]
		public void BroadcastIsDueOnABucketChangeAndOtherwiseEveryFifteenSeconds()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2, 40)], s_t0);
			Assert.NotNull(board.TakeBroadcast(s_members, s_t0));

			board.Report(1, [Link(2, 60)], s_t0.AddSeconds(2));
			Assert.Null(board.TakeBroadcast(s_members, s_t0.AddSeconds(2)));

			board.Report(1, [Link(2, 400)], s_t0.AddSeconds(4));
			Assert.NotNull(board.TakeBroadcast(s_members, s_t0.AddSeconds(4)));

			board.Report(1, [Link(2, 410)], s_t0.AddSeconds(10));
			Assert.Null(board.TakeBroadcast(s_members, s_t0.AddSeconds(10)));
			board.Report(1, [Link(2, 410)], s_t0.AddSeconds(20));
			Assert.NotNull(board.TakeBroadcast(s_members, s_t0.AddSeconds(20)));
		}

		[Fact]
		public void ReportsCloserThanTheSpacingAreDropped()
		{
			LinkHealthBoard board = new();
			Assert.True(board.Report(1, [Link(2, 40)], s_t0));
			Assert.False(board.Report(1, [Link(2, 400)], s_t0.AddMilliseconds(500)));
			Assert.Equal(5, Of(board.Snapshot(s_members, s_t0), 1).Bars);
		}

		[Fact]
		public void MeasuresDropSelfStrangersAndUnknownTransportsAndClampNumbers()
		{
			LinkReport[] reports =
			[
				new LinkReport { UserId = 1, RttMs = 10, Transport = "direct", Connected = true },
				new LinkReport { UserId = 9, RttMs = 10, Transport = "direct", Connected = true },
				new LinkReport { UserId = 2, RttMs = 10, Transport = "carrier pigeon", Connected = true },
				new LinkReport { UserId = 3, RttMs = -5, LossPercent = 250, JitterMs = 999999, Transport = "turn", Connected = true },
			];

			LinkMeasure measure = Assert.Single(LinkReports.Measures(reports, 1, s_members.Contains));

			Assert.Equal(new LinkMeasure(3, 0, 100, 60000, "turn", true), measure);
		}

		[Fact]
		public void EventKeepsTheWireShape()
		{
			LinkHealthBoard board = new();
			board.Report(1, [Link(2, 180, 3.0, 12, "relay")], s_t0);
			LobbyHealthEvent e = new LobbyHealthEvent { LobbyId = 4, Players = board.Snapshot(s_members, s_t0).Take(1).ToArray() };

			string json = JsonSerializer.Serialize(e, RealtimeJson.Create());

			Assert.Equal("{\"lobby_id\":4,\"players\":[{\"user_id\":1,\"bars\":4,\"relayed\":true,\"links\":[{\"user_id\":2,\"bars\":4,\"rtt_ms\":180,\"loss_percent\":3,\"jitter_ms\":12,\"transport\":\"relay\",\"connected\":true}]}]}", json);
		}
	}
}
