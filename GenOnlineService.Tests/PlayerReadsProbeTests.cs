using Database;
using GenOnlineService.Contracts;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Net;
using Xunit;

namespace GenOnlineService.Tests;

// What anyone reads about a player: the profile, the stats of several players and the search by name
public class PlayerReadsProbeTests
{
	private const long Tank = 11, Tanker = 12, Blocked = 13, Fresh = 14;

	private static T At<T>(T controller, string query = "") where T : ControllerBase
	{
		var http = new DefaultHttpContext();
		http.Request.Path = "/api/v1/players";
		http.Request.QueryString = new QueryString(query);
		controller.ControllerContext = new ControllerContext { HttpContext = http };
		return controller;
	}

	private static PlayersController Players(ProbeDatabase probe) => At(new PlayersController(ProbeServices.Cards, ProbeServices.PlayerReads(new ProbeFactory(probe)), null!, ProbeServices.Clients));
	private static PlayerStatsBatchController Batch(ProbeDatabase probe, string query) => At(new PlayerStatsBatchController(ProbeServices.PlayerReads(new ProbeFactory(probe)), ProbeServices.Clients), query);
	private static PlayerListController List(ProbeDatabase probe, string query) => At(new PlayerListController(ProbeServices.Cards, ProbeServices.PlayerReads(new ProbeFactory(probe)), _ => null, new SessionRegistry()), query);

	private static async Task<ProbeDatabase?> Seeded(string provider)
	{
		ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return null;
		await using AppDbContext db = probe.Open();
		foreach ((long id, string name, int tag) in new[] { (Tank, "Tank", 42), (Tanker, "tanker", 43), (Blocked, "TankBlocked", 44), (Fresh, "Rifle", 45) })
		{
			db.Users.Add(new User { ID = id, Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, State = id == Blocked ? UserStates.Blocked : UserStates.Active, CreatedAt = MatchSeed.Origin, UpdatedAt = MatchSeed.Origin });
			if (id != Fresh)
			{
				db.PlayerRatings.Add(new PlayerRating { UserID = id, Game = ClientGames.ZeroHour, Kind = RatingKinds.AllTime, Rating = 1500 + (int)id, MatchesPlayed = 7, UpdatedAt = MatchSeed.Origin });
				db.PlayerRatings.Add(new PlayerRating { UserID = id, Game = ClientGames.ZeroHour, Kind = RatingKinds.Monthly, Rating = 1400 + (int)id, UpdatedAt = MatchSeed.Origin });
			}
		}
		db.PlayerRatings.Add(new PlayerRating { UserID = Tank, Game = ClientGames.Generals, Kind = RatingKinds.AllTime, Rating = 1200, MatchesPlayed = 2, UpdatedAt = MatchSeed.Origin });
		db.PlayerGeneralStats.Add(new PlayerGeneralStat { UserId = Tank, Game = ClientGames.ZeroHour, General = 4, Wins = 6, Losses = 1 });
		db.PlayerGeneralStats.Add(new PlayerGeneralStat { UserId = Tank, Game = ClientGames.Generals, General = 3, Wins = 2 });
		db.PlayerGameStats.Add(new PlayerGameStat { UserId = Tank, Game = ClientGames.ZeroHour, WinsInARow = 5, MaxWinsInARow = 5 });
		await db.SaveChangesAsync();
		return probe;
	}

	private static T Answer<T>(IActionResult result) => Assert.IsType<T>(Assert.IsType<JsonResult>(result).Value);
	private static int? Status(IActionResult result) => Assert.IsType<JsonResult>(result).StatusCode;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheProfileHoldsTheRatingOfEveryGame(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		var tank = Answer<PlayerProfileResponse>(await Players(probe).Get(Tank));
		Assert.Equal((Tank, "Tank", "0042", MatchSeed.Origin, 1511, 1411, 7), (tank.Id, tank.Name, tank.Tag, tank.CreatedAt, tank.EloRating, tank.MonthlyEloRating, tank.EloMatches));
		Assert.Equal(new[] { (ClientGames.Generals, 1200, EloConfig.BaseRating, 2), (ClientGames.ZeroHour, 1511, 1411, 7) },
			tank.Ratings.Select(r => (r.Game, r.EloRating, r.MonthlyEloRating, r.EloMatches)).Order());

		var fresh = Answer<PlayerProfileResponse>(await Players(probe).Get(Fresh));
		Assert.Equal((EloConfig.BaseRating, EloConfig.BaseRating, 0), (fresh.EloRating, fresh.MonthlyEloRating, fresh.EloMatches));

		Assert.Equal(404, Status(await Players(probe).Get(Blocked)));
		Assert.Equal(404, Status(await Players(probe).Get(987654321)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheBatchKeepsTheOrderAndLeavesOutWhoIsNotVisible(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;
		string ids = $"{Fresh},{Blocked},{Tank},987654321,{Tank}";

		IReadOnlyList<PlayerStatsResponse> zeroHour = Answer<PlayerStatsBatchResponse>(await Batch(probe, "?game=zerohour").GetStatsBatch(ids)).Stats;
		Assert.Equal(new[] { (Fresh, EloConfig.BaseRating, 0), (Tank, 1511, 7) }, zeroHour.Select(s => (s.UserId, s.EloRating, s.EloMatches)));
		Assert.Equal((6, 1, 5), (zeroHour[1].Generals.Wins[4], zeroHour[1].Generals.Losses[4], zeroHour[1].WinsInARow));
		Assert.Equal(0, zeroHour[0].Generals.Wins.Sum());

		PlayerStatsResponse generals = Answer<PlayerStatsBatchResponse>(await Batch(probe, "?game=generals").GetStatsBatch(ids)).Stats[1];
		Assert.Equal((1200, 2, 0, 0), (generals.EloRating, generals.Generals.Wins[3], generals.Generals.Wins[4], generals.WinsInARow));

		Assert.Equal(400, Status(await Batch(probe, "?game=zerohour").GetStatsBatch("1,x")));
		Assert.Equal(400, Status(await Batch(probe, "?game=other").GetStatsBatch(ids)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSearchFindsVisiblePlayersByPrefixOrByNameAndTag(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		PlayerListController prefix = List(probe, "?search=TAN");
		Assert.Equal(new[] { (Tank, "0042"), (Tanker, "0043") }, Answer<PlayerListResponse>(await prefix.List()).Players.Select(p => (p.Id, p.Tag!)));
		Assert.Equal("2", prefix.Response.Headers["X-Total"].ToString());

		Assert.Equal(Tanker, Assert.Single(Answer<PlayerListResponse>(await List(probe, "?search=tan&per_page=1&page=2").List()).Players).Id);
		Assert.Equal(Tank, Assert.Single(Answer<PlayerListResponse>(await List(probe, "?search=tank%2342").List()).Players).Id);
		Assert.Empty(Answer<PlayerListResponse>(await List(probe, "?search=tank%2343").List()).Players);
		Assert.Empty(Answer<PlayerListResponse>(await List(probe, "?search=tankblocked%2344").List()).Players);
	}

	// Without an external leaderboard the session carries the stored Zero Hour rating, whatever game signs in
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ASessionCarriesTheStoredZeroHourStats(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IConfiguration? before = Program.g_Config;
		Program.g_Config = new ConfigurationBuilder().Build();
		try
		{
			foreach (string? game in new[] { null, ClientGames.ZeroHour, ClientGames.Generals })
			{
				PlayerStats stats = await ProbeServices.Ratings.LoadForSession(db, Tank, game);
				Assert.Equal((Tank, 1511, 1411, 7, 6), (stats.userID, stats.EloRating, stats.MonthlyEloRating, stats.EloMatches, stats.wins[4]));
			}
			Assert.Equal(EloConfig.BaseRating, (await ProbeServices.Ratings.LoadForSession(db, Fresh, null)).EloRating);
		}
		finally
		{
			Program.g_Config = before;
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedRefreshKeepsTheLastArmyCounts(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
		MatchSeed.Add(db, 1, now.AddHours(-1), game: ClientGames.ZeroHour);
		await db.SaveChangesAsync();
		GlobalStatsService stats = ProbeServices.GlobalStats(new ProbeFactory(probe));
		await stats.RefreshAsync(now);
		int[] matches = stats.Current(ClientGames.ZeroHour).matches;

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stats.RefreshAsync(now.AddDays(1), new CancellationToken(true)));

		Assert.Equal(1, stats.MatchesToday(ClientGames.ZeroHour));
		Assert.Equal(matches, stats.Current(ClientGames.ZeroHour).matches);
	}
}
