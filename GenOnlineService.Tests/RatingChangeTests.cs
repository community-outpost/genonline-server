using GenOnlineService.Contracts;
using System.Data.Common;
using System.Text.Json;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
			RatingChanges.Publish(77, ClientGames.ZeroHour, [(10, 1500, 1516), (11, 1480, 1464)]);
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
				await LobbyManager.FinalizeMatch(ProbeServices.Results, db, FinishedLobby(ClientGames.Generals));
			}
		}, winner, loser);

		// 30 points at stake and an expected score of 0.64 for the winner
		Assert.Equal([(winner, Change(ClientGames.Generals, 1500, 1511)), (loser, Change(ClientGames.Generals, 1400, 1389))], sent);
		await using AppDbContext check = probe.Open();
		Dictionary<long, EloData> stored = await ProbeServices.RatingRows.GetBulk(check, [winner, loser], ClientGames.Generals);
		Assert.Equal((1511, 1389), (stored[winner].Rating, stored[loser].Rating));
	}

	// Two service copies hold the lobby and finish it together: only one of them counts and rates the match
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TwoCopiesFinishingTheSameMatchCountItOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.Generals);
		await SeedStandings(probe, FinishedLobby(ClientGames.Generals), winner, loser);

		int[] rated = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
		{
			await using AppDbContext db = probe.Open();
			return (await ProbeServices.Results.FinishAsync(db, FinishedLobby(ClientGames.Generals))).Count;
		})));

		Assert.Equal([0, 0, 0, 2], rated.Order());
		Assert.Equal((true, 6, 1511, 1389), await State(probe, winner, loser));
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
			entry = (await new MatchRepository().LoadMatchHistoryEntryAsync(db, MatchId, CancellationToken.None))!;
		}
		ExternalLeaderboardPublicationWorker worker = Worker(new ProbeFactory(probe));
		string answer = Answer((winner, 1520, 31), (loser, 1385, 31));

		List<(long User, RatingChangeEvent Event)> quick = await Recorded(() => worker.ApplyRatingsResponse(entry, answer, CancellationToken.None), winner, loser);
		Assert.Equal([(winner, Change(ClientGames.ZeroHour, 1500, 1520)), (loser, Change(ClientGames.ZeroHour, 1400, 1385))], quick);
		// A repeated publication gets the same answer, and the stored ratings already hold the match
		Assert.Empty(await Recorded(() => worker.ApplyRatingsResponse(entry, answer, CancellationToken.None), winner, loser));

		entry.lobby_type = ELobbyType.CustomGame;
		Assert.Empty(await Recorded(() => worker.ApplyRatingsResponse(entry, Answer((winner, 1540, 32), (loser, 1370, 32)), CancellationToken.None), winner, loser));
		await using AppDbContext check = probe.Open();
		Assert.Equal(1540, (await ProbeServices.RatingRows.GetBulk(check, [winner], ClientGames.ZeroHour))[winner].Rating);
	}

	// The finish rolls back with the ratings, so the next finish rates the match once
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedRatingLeavesTheMatchUnfinishedAndTheRetryRatesIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.Generals);
		Lobby lobby = FinishedLobby(ClientGames.Generals);
		await SeedStandings(probe, lobby, winner, loser);

		Assert.Empty(await Recorded(async () =>
		{
			await using AppDbContext db = new FailingReadFactory(probe).CreateDbContext();
			await Assert.ThrowsAnyAsync<Exception>(() => LobbyManager.FinalizeMatch(ProbeServices.Results, db, lobby));
		}, winner, loser));
		Assert.Equal((false, 0, 1500, 1400), await State(probe, winner, loser));

		await using AppDbContext retry = probe.Open();
		Assert.Equal([(winner, Change(ClientGames.Generals, 1500, 1511)), (loser, Change(ClientGames.Generals, 1400, 1389))],
			await Recorded(() => LobbyManager.FinalizeMatch(ProbeServices.Results, retry, lobby), winner, loser));
		Assert.Equal((true, 6, 1511, 1389), await State(probe, winner, loser));
	}

	// One refused save undoes the rating of the other player too, and a failure that stays does not keep the match open
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARatingThatKeepsFailingFinishesTheMatchUnrated(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.Generals);
		Lobby lobby = FinishedLobby(ClientGames.Generals);
		await SeedStandings(probe, lobby, winner, loser);
		await using (AppDbContext db = probe.Open())
		{
			await db.Database.ExecuteSqlRawAsync("ALTER TABLE player_ratings ADD CONSTRAINT refuse_loser CHECK (user_id <> " + loser + ") NOT VALID");
		}

		Assert.Empty(await Recorded(async () =>
		{
			for (int attempt = 1; attempt < MatchResultService.MaxRatingAttempts; ++attempt)
			{
				await using AppDbContext db = probe.Open();
				await Assert.ThrowsAnyAsync<Exception>(() => LobbyManager.FinalizeMatch(ProbeServices.Results, db, lobby));
			}
			Assert.Equal((false, 0, 1500, 1400), await State(probe, winner, loser));
			await using AppDbContext last = probe.Open();
			await LobbyManager.FinalizeMatch(ProbeServices.Results, last, lobby);
		}, winner, loser));
		Assert.Equal((true, 0, 1500, 1400), await State(probe, winner, loser));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedRatingReadStillSavesTheExternalRatingsAndSendsNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(long winner, long loser) = await SeedMatch(probe, ClientGames.ZeroHour);
		await using AppDbContext db = probe.Open();
		MatchHistory_Entry entry = (await new MatchRepository().LoadMatchHistoryEntryAsync(db, MatchId, CancellationToken.None))!;

		Assert.Empty(await Recorded(() => Worker(new FailingReadFactory(probe)).ApplyRatingsResponse(entry, Answer((winner, 1520, 31), (loser, 1385, 31)), CancellationToken.None), winner, loser));

		Dictionary<long, EloData> stored = await ProbeServices.RatingRows.GetBulk(db, [winner, loser], ClientGames.ZeroHour);
		Assert.Equal((1520, 1385), (stored[winner].Rating, stored[loser].Rating));
	}

	private const long MatchId = 77;

	private static async Task SeedStandings(ProbeDatabase probe, Lobby lobby, params long[] users)
	{
		await using AppDbContext db = probe.Open();
		foreach ((string period, DateOnly start) in LeaderboardPeriods.Of(lobby.TimeCreated.ToUniversalTime()))
		{
			db.LeaderboardEntries.AddRange(users.Select(user => new LeaderboardEntry { Game = ClientGames.Generals, Period = period, PeriodStart = start, UserId = user, Points = 1000 }));
		}
		await db.SaveChangesAsync();
	}

	// Counted is the number of standings that hold the match
	private static async Task<(bool Finished, int Counted, int Winner, int Loser)> State(ProbeDatabase probe, long winner, long loser)
	{
		await using AppDbContext db = probe.Open();
		Dictionary<long, EloData> stored = await ProbeServices.RatingRows.GetBulk(db, [winner, loser], ClientGames.Generals);
		return (await db.Matches.AnyAsync(m => m.Id == MatchId && m.FinishedAt != null), await db.LeaderboardEntries.CountAsync(e => e.Wins + e.Losses == 1), stored[winner].Rating, stored[loser].Rating);
	}

	private static ExternalLeaderboardPublicationWorker Worker(IDbContextFactory<AppDbContext> factory) =>
		new(factory, NullLogger<ExternalLeaderboardPublicationWorker>.Instance, new SessionRegistry(), new MatchRepository(), new MatchPublicationRepository(), ProbeServices.RatingRows, ProbeServices.Ratings, new GenOnlineService.Names.DisplayNameRepository());

	private static string Answer(params (long User, int Rating, int Matches)[] players) => JsonSerializer.Serialize(new
	{
		data = players.ToDictionary(p => p.User, p => new { overall = new { rating = p.Rating, matches = p.Matches }, season = new { rating = 1200, matches = 3 } })
	});

	// Contexts whose first read of the ratings fails
	private sealed class FailingReadFactory(ProbeDatabase probe) : DbCommandInterceptor, IDbContextFactory<AppDbContext>
	{
		private bool m_failed;

		public AppDbContext CreateDbContext()
		{
			using AppDbContext source = probe.Open();
			return new PostgresAppDbContext(new DbContextOptionsBuilder<PostgresAppDbContext>()
				.UseNpgsql(source.Database.GetConnectionString())
				.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
				.AddInterceptors(this).Options);
		}

		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			if (!m_failed && command.CommandText.Contains("FROM player_ratings"))
			{
				m_failed = true;
				throw new InvalidOperationException("The rating read fails");
			}
			return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
		}
	}

	private static RatingChangeEvent Change(string game, int before, int after) => new() { MatchId = MatchId, Game = game, Before = before, After = after };

	private static async Task<(long Winner, long Loser)> SeedMatch(ProbeDatabase probe, string game)
	{
		await using AppDbContext db = probe.Open();
		long winner = (await ProbeServices.UserRows.Create(db, "RatedWinner")).ID;
		long loser = (await ProbeServices.UserRows.Create(db, "RatedLoser")).ID;
		await ProbeServices.RatingRows.Save(db, winner, game, new EloData(1500, 1500, 30));
		await ProbeServices.RatingRows.Save(db, loser, game, new EloData(1400, 1400, 30));
		string played = Database.MatchHistory.WriteDetails(new MatchPlayerDetails { duration = 600 });
		Match match = new() { Id = MatchId, Name = "rated", MapName = "map", RosterType = "1v1", TrackStats = true, LobbyType = ELobbyType.QuickMatch, StartedAt = MatchSeed.Origin, Game = game };
		match.Players.Add(new MatchPlayer { Slot = 0, UserId = winner, Side = 2, Team = -1, Result = MatchResults.Win, Details = played });
		match.Players.Add(new MatchPlayer { Slot = 1, UserId = loser, Side = 3, Team = -1, Result = MatchResults.Loss, Details = played });
		db.Matches.Add(match);
		await db.SaveChangesAsync();
		return (winner, loser);
	}

	private static Lobby FinishedLobby(string game) => ProbeServices.LobbyOf(new LobbyLive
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
