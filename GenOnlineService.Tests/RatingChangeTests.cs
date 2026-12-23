using System.Text.Json;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class RatingChangeTests
{
	[Fact]
	public void TheEventCarriesTheMatchTheGameAndBothRatings()
	{
		string json = JsonSerializer.Serialize(new RatingChangeEvent { MatchId = 77, Game = ClientGames.Generals, Before = 1500, After = 1516 }, RealtimeJson.Create());
		Assert.Equal("{\"match_id\":77,\"game\":\"generals\",\"before\":1500,\"after\":1516}", json);
	}

	[Fact]
	public void EachPlayerHearsOnlyTheirOwnRatingOnTheirGameClient()
	{
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			RatingChangeEvent.Publish(77, ClientGames.ZeroHour, [(10, 1500, 1516), (11, 1480, 1464)]);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}

		Assert.Equal(
			[(RealtimeGroups.UserGame(10), nameof(IRealtimeClient.RatingChange), new RatingChangeEvent { MatchId = 77, Game = ClientGames.ZeroHour, Before = 1500, After = 1516 }),
			 (RealtimeGroups.UserGame(11), nameof(IRealtimeClient.RatingChange), new RatingChangeEvent { MatchId = 77, Game = ClientGames.ZeroHour, Before = 1480, After = 1464 })],
			sent.Select(s => (s.Group, s.Method, Assert.IsType<RatingChangeEvent>(s.Event))).ToArray());
	}

	// A Generals match is rated here once it is finished, and a second finish of the same match sends nothing
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFinishedGeneralsMatchSendsTheSavedRatings(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.Generals);

		List<(long User, RatingChangeEvent Event)> sent = await Recorded(async () =>
		{
			for (int finish = 0; finish < 2; ++finish)
			{
				await using AppDbContext db = probe.Open();
				await LobbyManager.FinalizeMatch(db, FinishedLobby(ClientGames.Generals));
			}
		}, winner, loser);

		// 30 points at stake and an expected score of 0.64 for the winner
		Assert.Equal([(winner, Change(ClientGames.Generals, 1500, 1511)), (loser, Change(ClientGames.Generals, 1400, 1389))], sent);
		await using AppDbContext check = probe.Open();
		Dictionary<long, EloData> stored = await Database.PlayerRatings.GetBulk(check, [winner, loser], ClientGames.Generals);
		Assert.Equal((1511, 1389), (stored[winner].Rating, stored[loser].Rating));
	}

	// Zero Hour ratings come from the external leaderboard, and only a quick match counts as rated for the player
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnExternalRatingAnswerSendsTheRatingsOfAQuickMatchOnly(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.ZeroHour);
		MatchHistory_Entry entry;
		await using (AppDbContext db = probe.Open())
		{
			entry = (await Database.MatchHistory.LoadMatchHistoryEntryAsync(db, MatchId, CancellationToken.None))!;
		}
		var worker = new ExternalLeaderboardPublicationWorker(new ProbeFactory(probe), NullLogger<ExternalLeaderboardPublicationWorker>.Instance, new SessionRegistry());
		string Answer(int won, int lost) => JsonSerializer.Serialize(new { data = new Dictionary<long, object>
		{
			[winner] = new { overall = new { rating = won, matches = 31 }, season = new { rating = 1200, matches = 3 } },
			[loser] = new { overall = new { rating = lost, matches = 31 }, season = new { rating = 1100, matches = 3 } }
		} });

		List<(long User, RatingChangeEvent Event)> quick = await Recorded(() => worker.ApplyRatingsResponse(entry, Answer(1520, 1385), CancellationToken.None), winner, loser);
		Assert.Equal([(winner, Change(ClientGames.ZeroHour, 1500, 1520)), (loser, Change(ClientGames.ZeroHour, 1400, 1385))], quick);

		entry.lobby_type = ELobbyType.CustomGame;
		Assert.Empty(await Recorded(() => worker.ApplyRatingsResponse(entry, Answer(1540, 1370), CancellationToken.None), winner, loser));
		await using AppDbContext check = probe.Open();
		Assert.Equal(1540, (await Database.PlayerRatings.GetBulk(check, [winner], ClientGames.ZeroHour))[winner].Rating);
	}

	private const long MatchId = 77;

	private static RatingChangeEvent Change(string game, int before, int after) => new() { MatchId = MatchId, Game = game, Before = before, After = after };

	private static async Task<(long Winner, long Loser)> SeedMatch(ProbeDatabase probe, string game)
	{
		await using AppDbContext db = probe.Open();
		long winner = (await Database.Users.Create(db, "RatedWinner")).ID;
		long loser = (await Database.Users.Create(db, "RatedLoser")).ID;
		await Database.PlayerRatings.Save(db, winner, game, new EloData(1500, 1500, 30));
		await Database.PlayerRatings.Save(db, loser, game, new EloData(1400, 1400, 30));
		string played = Database.MatchHistory.WriteDetails(new MatchPlayerDetails { duration = 600 });
		Match match = new() { Id = MatchId, Name = "rated", MapName = "map", RosterType = "1v1", TrackStats = true, LobbyType = ELobbyType.QuickMatch, StartedAt = MatchSeed.Origin, Game = game };
		match.Players.Add(new MatchPlayer { Slot = 0, UserId = winner, Side = 2, Team = -1, Result = MatchResults.Win, Details = played });
		match.Players.Add(new MatchPlayer { Slot = 1, UserId = loser, Side = 3, Team = -1, Result = MatchResults.Loss, Details = played });
		db.Matches.Add(match);
		await db.SaveChangesAsync();
		return (winner, loser);
	}

	private static Lobby FinishedLobby(string game) => Lobby.FromLive(new LobbyLive
	{
		Id = 10,
		Owner = 10,
		Name = "lobby",
		Type = (int)ELobbyType.QuickMatch,
		Build = new LiveBuild { Game = game },
		State = (int)ELobbyState.INGAME,
		MatchId = MatchId,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN, UserId = -1 }).ToList()
	});

	private static async Task<List<(long User, RatingChangeEvent Event)>> Recorded(Func<Task> act, params long[] users)
	{
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			await act();
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
		Dictionary<string, long> userOf = users.ToDictionary(RealtimeGroups.UserGame);
		return sent.Where(s => s.Method == nameof(IRealtimeClient.RatingChange))
			.Select(s => (User: userOf[s.Group], Event: Assert.IsType<RatingChangeEvent>(s.Event)))
			.OrderBy(s => s.User).ToList();
	}
}
