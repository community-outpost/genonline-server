/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using System.Text.Json;
using GenOnlineService.Portal.Client;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;
using static GenOnlineService.Tests.MatchesLegacyHttpTests;

namespace GenOnlineService.Tests;

public class LeaderboardAdminTests
{
	private sealed record Answer(int Status, JsonElement Body, IHeaderDictionary Headers);

	private static async Task<Answer> Get(ProbeDatabase probe, string query, IMemoryCache? cache = null)
	{
		using MemoryCache own = new(new MemoryCacheOptions());
		DefaultHttpContext http = new DefaultHttpContext();
		http.Request.Path = "/api/v1/leaderboards/elo";
		http.Request.QueryString = new QueryString(query);
		LeaderboardsController controller = new LeaderboardsController(new LeaderboardService(new OneContextFactory(probe), ProbeServices.LeaderboardRows, ProbeServices.RatingRows, ProbeServices.PublicPlayers, cache ?? own)) { ControllerContext = new ControllerContext { HttpContext = http } };
		(int status, JsonElement body) = Read(await controller.Get("elo"));
		return new Answer(status, body, http.Response.Headers);
	}

	private static long[] Ids(Answer answer) => answer.Body.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("user_id").GetInt64()).ToArray();

	private static readonly DateOnly s_day = LeaderboardPeriods.DayStart(DateTime.UtcNow);
	private static readonly DateOnly s_yesterday = s_day.AddDays(-1);

	// users 1 to 4 and 6 play Zero Hour, user 6 is blocked, user 5 only plays Generals
	private static async Task<ProbeDatabase?> Seeded(string provider)
	{
		ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return null;
		await using AppDbContext db = probe.Open();
		for (long id = 1; id <= 6; ++id)
		{
			db.Users.Add(new User { ID = id, Username = "p" + id, UsernameNormalized = "p" + id, State = id == 6 ? UserStates.Blocked : UserStates.Active, CreatedAt = MatchSeed.Origin, UpdatedAt = MatchSeed.Origin });
		}
		DateTime now = DateTime.UtcNow;
		foreach ((long id, int points, int wins, int losses) in new[] { (1L, 1010, 2, 1), (2L, 1020, 1, 0), (3L, 1010, 1, 1), (4L, 1500, 0, 0), (6L, 2000, 3, 0) })
		{
			foreach ((string period, DateOnly start) in LeaderboardPeriods.Of(now))
			{
				db.LeaderboardEntries.Add(new LeaderboardEntry { Game = ClientGames.ZeroHour, Period = period, PeriodStart = start, UserId = id, Points = points, Wins = wins, Losses = losses });
			}
		}
		db.LeaderboardEntries.Add(new LeaderboardEntry { Game = ClientGames.ZeroHour, Period = LeaderboardPeriods.Day, PeriodStart = s_yesterday, UserId = 5, Points = 1111, Wins = 1, Losses = 0 });
		db.LeaderboardEntries.Add(new LeaderboardEntry { Game = ClientGames.Generals, Period = LeaderboardPeriods.Day, PeriodStart = s_day, UserId = 5, Points = 1222, Wins = 4, Losses = 0 });
		db.PlayerRatings.Add(new PlayerRating { UserID = 1, Game = ClientGames.ZeroHour, Kind = RatingKinds.AllTime, Rating = 1300, MatchesPlayed = 7, UpdatedAt = now });
		db.PlayerRatings.Add(new PlayerRating { UserID = 2, Game = ClientGames.ZeroHour, Kind = RatingKinds.AllTime, Rating = 1400, MatchesPlayed = 9, UpdatedAt = now });
		await db.SaveChangesAsync();
		return probe;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APeriodBoardRanksByPointsThenUserIdAndLeavesOutInactiveUsersAndEmptyRows(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		Answer answer = await Get(probe, "?period=day");
		Assert.Equal(200, answer.Status);
		Assert.Equal(new long[] { 2, 1, 3 }, Ids(answer));
		JsonElement first = answer.Body.GetProperty("entries")[0];
		Assert.Equal((1, 1020, 1, 0), (first.GetProperty("rank").GetInt32(), first.GetProperty("rating").GetInt32(), first.GetProperty("wins").GetInt32(), first.GetProperty("losses").GetInt32()));
		Assert.Equal(2, first.GetProperty("matches").GetInt32() + 1);
		Assert.Equal(new long[] { 2, 1, 3 }, Ids(await Get(probe, "?period=month")));
		Assert.Equal(new long[] { 2, 1, 3 }, Ids(await Get(probe, "?period=year&game=zerohour")));
		Assert.Equal(new long[] { 5 }, Ids(await Get(probe, "?period=day&game=generals")));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRatingBoardPagesThroughEveryRankOnce(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			// 3 ties with 1, 4 has no rated match and 6 is blocked
			foreach ((long id, int rating, int matches) in new[] { (3L, 1300, 1), (4L, 1900, 0), (6L, 2000, 5) })
			{
				db.PlayerRatings.Add(new PlayerRating { UserID = id, Game = ClientGames.ZeroHour, Kind = RatingKinds.AllTime, Rating = rating, MatchesPlayed = matches, UpdatedAt = DateTime.UtcNow });
			}
			await db.SaveChangesAsync();
		}

		Answer first = await Get(probe, "?per_page=2");
		Assert.Equal(new long[] { 2, 1 }, Ids(first));
		Assert.Equal(("3", "2"), (first.Headers["X-Total"].ToString(), first.Headers["X-Next-Page"].ToString()));
		JsonElement top = first.Body.GetProperty("entries")[0];
		Assert.Equal((1, "p2", 1400, 9), (top.GetProperty("rank").GetInt32(), top.GetProperty("name").GetString(), top.GetProperty("rating").GetInt32(), top.GetProperty("matches").GetInt32()));

		Answer second = await Get(probe, "?per_page=2&page=2");
		Assert.Equal(new long[] { 3 }, Ids(second));
		Assert.Equal(3, second.Body.GetProperty("entries")[0].GetProperty("rank").GetInt32());
		Answer past = await Get(probe, "?per_page=2&page=3");
		Assert.Empty(Ids(past));
		Assert.Equal("3", past.Headers["X-Total"].ToString());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRatingOrderIsKeptBetweenReadsButABlockedPlayerLeavesAtOnce(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;
		using MemoryCache cache = new(new MemoryCacheOptions());
		Assert.Equal(new long[] { 2, 1 }, Ids(await Get(probe, "", cache)));

		await using (AppDbContext db = probe.Open())
		{
			db.PlayerRatings.Add(new PlayerRating { UserID = 3, Game = ClientGames.ZeroHour, Kind = RatingKinds.AllTime, Rating = 1900, MatchesPlayed = 1, UpdatedAt = DateTime.UtcNow });
			db.PlayerRatings.Add(new PlayerRating { UserID = 5, Game = ClientGames.Generals, Kind = RatingKinds.AllTime, Rating = 1100, MatchesPlayed = 1, UpdatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
			await db.Users.Where(u => u.ID == 2).ExecuteUpdateAsync(s => s.SetProperty(u => u.State, UserStates.Blocked));
			await db.Users.Where(u => u.ID == 1).ExecuteUpdateAsync(s => s.SetProperty(u => u.Username, "renamed"));
		}

		Answer kept = await Get(probe, "", cache);
		JsonElement only = Assert.Single(kept.Body.GetProperty("entries").EnumerateArray());
		Assert.Equal((1L, 2, "renamed"), (only.GetProperty("user_id").GetInt64(), only.GetProperty("rank").GetInt32(), only.GetProperty("name").GetString()));
		Assert.Equal(new long[] { 5 }, Ids(await Get(probe, "?game=generals", cache)));
		Assert.Equal(new long[] { 3, 1 }, Ids(await Get(probe, "")));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePeriodStartDefaultsToTheCurrentPeriodAndAnotherStartShowsThatPeriod(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		Assert.DoesNotContain(5L, Ids(await Get(probe, "?period=day")));
		Assert.Equal(new long[] { 5 }, Ids(await Get(probe, $"?period=day&start={s_yesterday:yyyy-MM-dd}")));
		Assert.Equal(new long[] { 2, 1, 3 }, Ids(await Get(probe, $"?period=day&start={s_day:yyyy-MM-dd}")));
		Assert.Empty(Ids(await Get(probe, $"?period=month&start={LeaderboardPeriods.MonthStart(DateTime.UtcNow).AddMonths(-1):yyyy-MM-dd}")));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnUnknownPeriodOrAStartThatIsNotAPeriodStartIsInvalid(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		foreach ((string query, string field) in new[]
		{
			("?period=week", "period"),
			("?period=Day", "period"),
			("?period=month&start=2026-11-15", "start"),
			("?period=year&start=2026-02-01", "start"),
			("?period=day&start=yesterday", "start"),
			("?period=day&start=2026-13-01", "start"),
			("?period=all_time&start=2026-11-01", "start"),
			("?start=2026-11-01", "start")
		})
		{
			Answer answer = await Get(probe, query);
			Assert.True(answer.Status == 400, $"{query}: {answer.Status}");
			Assert.Equal("invalid_argument", answer.Body.GetProperty("error").GetString());
			Assert.Equal(field, answer.Body.GetProperty("params").GetProperty("field").GetString());
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APeriodBoardPagesWithTheOffsetHeaders(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		Answer first = await Get(probe, "?period=day&per_page=2");
		Assert.Equal(new long[] { 2, 1 }, Ids(first));
		Assert.Equal(("3", "1", "2", "2"), (first.Headers["X-Total"].ToString(), first.Headers["X-Page"].ToString(), first.Headers["X-Per-Page"].ToString(), first.Headers["X-Next-Page"].ToString()));

		Answer second = await Get(probe, "?period=day&per_page=2&page=2");
		Assert.Equal(new long[] { 3 }, Ids(second));
		Assert.Equal(3, second.Body.GetProperty("entries")[0].GetProperty("rank").GetInt32());
		Assert.Equal("", second.Headers["X-Next-Page"].ToString());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheAllTimeBoardWithoutTheNewParametersIsUnchanged(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		Answer answer = await Get(probe, "");
		Assert.Equal(200, answer.Status);
		Assert.Equal("""{"id":"elo","game":"zerohour","entries":[{"rank":1,"user_id":2,"name":"p2","rating":1400,"matches":9},{"rank":2,"user_id":1,"name":"p1","rating":1300,"matches":7}]}""", answer.Body.GetRawText());
		Assert.Equal(answer.Body.GetRawText(), (await Get(probe, "?period=all_time")).Body.GetRawText());
		Assert.Equal("2", answer.Headers["X-Total"].ToString());
	}

	[Fact]
	public void ThePortalAsksTheBoardOfAGamePeriodAndStart()
	{
		Assert.Equal("api/v1/leaderboards/elo?game=generals", PortalRoutes.LeaderboardQuery("generals", "all_time", null));
		Assert.Equal("api/v1/leaderboards/elo?game=zerohour&period=month&start=2026-11-01", PortalRoutes.LeaderboardQuery("zerohour", "month", "2026-11-01"));
		Assert.Equal("api/v1/leaderboards/elo?game=zerohour&period=day", PortalRoutes.LeaderboardQuery("zerohour", "day", null));
	}
}
