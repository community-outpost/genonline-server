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

using Database;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class StatsHistoryTests
{
	private static readonly DateTime Now = new DateTime(2026, 12, 21, 15, 7, 30, DateTimeKind.Utc);

	private static ActivityReading Reading(int players, int inMatch = 0, string game = ClientGames.ZeroHour) => new ActivityReading(game, players, 3, inMatch, 1);

	[Theory]
	[InlineData("day", "2026-12-20T15:05:00Z", 300)]
	[InlineData("week", "2026-12-14T15:00:00Z", 3600)]
	[InlineData("month", "2026-11-21T15:00:00Z", 3600)]
	[InlineData("year", "2025-12-21T00:00:00Z", 86400)]
	[InlineData("all", "1970-01-01T00:00:00Z", 86400)]
	public void ARangeStartsOnAWholeInterval(string range, string since, int seconds)
	{
		var span = StatsHistoryController.SpanOf(range, Now);
		Assert.Equal((DateTime.Parse(since).ToUniversalTime(), TimeSpan.FromSeconds(seconds)), span);
	}

	[Fact]
	public void AnUnknownRangeIsRefused() => Assert.Null(StatsHistoryController.SpanOf("decade", Now));

	[Fact]
	public void AnswersGoOutUnderTheirWireNames()
	{
		var activity = new ActivityHistoryResponse { Game = "zerohour", Range = "week", Interval = 3600, Points = [new ActivityPoint { At = Now, Players = 5, PlayersPeak = 9 }] };
		Assert.Equal("""{"game":"zerohour","range":"week","interval":3600,"points":[{"at":"2026-12-21T15:07:30Z","players":5,"players_peak":9,"lobbies":0,"lobbies_peak":0,"players_in_match":0,"players_in_match_peak":0,"players_in_queue":0,"players_in_queue_peak":0}]}""",
			JsonSerializer.Serialize(activity, RealtimeJson.Create()));

		var factions = new FactionHistoryResponse { Game = "generals", Range = "month", Days = [new FactionHistoryDay { Day = new DateOnly(2026, 12, 20), Factions = [new FactionStat { Side = 2, Matches = 4, Wins = 1 }] }] };
		Assert.Equal("""{"game":"generals","range":"month","days":[{"day":"2026-12-20","factions":[{"side":2,"matches":4,"wins":1}]}]}""",
			JsonSerializer.Serialize(factions, RealtimeJson.Create()));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EveryIntervalKeepsTheAverageAndTheTruePeakAcrossWritesAndCopies(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime day = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
		DateTime noon = day.AddHours(12);

		var first = new ActivityRecorder(ProbeServices.HistoryRows);
		first.Add(noon, [Reading(10, 4), Reading(10, 0, ClientGames.Generals)]);
		// a peak of one second
		first.Add(noon.AddSeconds(1), [Reading(90, 6)]);
		first.Add(noon.AddSeconds(2), [Reading(11, 5)]);
		await first.Write(db);
		// written twice, counted once
		await first.Write(db);
		// another copy takes over in the same five minutes, then the next five and the next hour
		var second = new ActivityRecorder(ProbeServices.HistoryRows);
		second.Add(noon.AddMinutes(4), [Reading(13, 1)]);
		second.Add(noon.AddMinutes(5), [Reading(26)]);
		second.Add(noon.AddHours(1), [Reading(30)]);
		await second.Write(db);

		async Task<(DateTime, int, int, int, int)[]> Read(TimeSpan interval) =>
			(await ProbeServices.HistoryRows.ReadActivity(db, ClientGames.ZeroHour, day, interval)).Select(p => (p.At, p.Players, p.PlayersPeak, p.PlayersInMatch, p.PlayersInMatchPeak)).ToArray();

		Assert.Equal([(noon, 31, 90, 4, 6), (noon.AddMinutes(5), 26, 26, 0, 0), (noon.AddHours(1), 30, 30, 0, 0)], await Read(StatsHistoryRepository.Finest));
		Assert.Equal([(noon, 30, 90, 3, 6), (noon.AddHours(1), 30, 30, 0, 0)], await Read(TimeSpan.FromHours(1)));
		Assert.Equal([(day, 30, 90, 3, 6)], await Read(TimeSpan.FromDays(1)));
		Assert.Equal(10, Assert.Single(await ProbeServices.HistoryRows.ReadActivity(db, ClientGames.Generals, day, TimeSpan.FromDays(1))).PlayersPeak);

		// only the five minute rows expire
		Assert.Equal(4, await ProbeServices.HistoryRows.Purge(db, day.AddDays(100)));
		Assert.Empty(await Read(StatsHistoryRepository.Finest));
		Assert.Equal((2, 1), ((await Read(TimeSpan.FromHours(1))).Length, (await Read(TimeSpan.FromDays(1))).Length));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedWriteKeepsItsReadings(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var recorder = new ActivityRecorder(ProbeServices.HistoryRows);
		recorder.Add(Now, [Reading(40)]);
		await using (AppDbContext broken = probe.Open())
		{
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recorder.Write(broken, new CancellationToken(true)));
		}
		recorder.Add(Now, [Reading(20)]);
		await using AppDbContext db = probe.Open();
		await recorder.Write(db);
		ActivityPoint point = Assert.Single(await ProbeServices.HistoryRows.ReadActivity(db, ClientGames.ZeroHour, Now.Date, TimeSpan.FromDays(1)));
		Assert.Equal((30, 40), (point.Players, point.PlayersPeak));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EveryFinishedDaySinceTheFirstMatchIsStoredOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime day = new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);
		var users = Enumerable.Range(1, 2).Select(i => new User { Username = "p" + i, UsernameNormalized = "P" + i, NameTag = 1000 + i, CreatedAt = day, UpdatedAt = day }).ToList();
		db.Users.AddRange(users);
		await db.SaveChangesAsync();
		SeedPlayer[] players = [new SeedPlayer(users[0].ID, 2, MatchResults.Win), new SeedPlayer(users[1].ID, 3, MatchResults.Loss)];

		MatchSeed.Add(db, 1, day.AddHours(5), game: ClientGames.ZeroHour, players: players);
		MatchSeed.Add(db, 2, day.AddDays(1).AddSeconds(-1), players: players);
		MatchSeed.Add(db, 3, day.AddDays(2), game: ClientGames.ZeroHour, players: players);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		// the 20th ended half an hour ago and still settles
		await ProbeServices.HistoryRows.FillFactionDays(db, day.AddDays(3).AddMinutes(30));
		List<FactionDay> stored = await ProbeServices.HistoryRows.ReadFactionDays(db, ClientGames.ZeroHour, DateOnly.MinValue);
		Assert.Equal(2 * FactionStatsStructure.numSides, stored.Count);
		Assert.Equal([(18, 2, 2, 2), (18, 3, 2, 0)], stored.Where(d => d.Matches > 0).Select(d => (d.Day.Day, d.Side, d.Matches, d.Wins)));

		await ProbeServices.HistoryRows.FillFactionDays(db, day.AddDays(3).AddHours(2));
		await ProbeServices.HistoryRows.FillFactionDays(db, day.AddDays(3).AddHours(3));
		stored = await ProbeServices.HistoryRows.ReadFactionDays(db, ClientGames.ZeroHour, new DateOnly(2026, 12, 20));
		Assert.Equal(FactionStatsStructure.numSides, stored.Count);
		Assert.Equal((1, 1), (stored[0].Matches, stored[0].Wins));

		// a game nobody played stores nothing
		Assert.Empty(await ProbeServices.HistoryRows.ReadFactionDays(db, ClientGames.Generals, DateOnly.MinValue));
	}

	private sealed class Factory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRoutesAnswerAndRefuseAnUnknownRange(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var recorder = new ActivityRecorder(ProbeServices.HistoryRows);
		recorder.Add(DateTime.UtcNow, [Reading(12)]);
		await recorder.Write(db);
		using var cache = new MemoryCache(new MemoryCacheOptions());

		StatsHistoryController Controller(string query)
		{
			var controller = new StatsHistoryController(ProbeServices.GlobalStats(new Factory(probe), cache), ProbeServices.Clients) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
			controller.Request.QueryString = new QueryString(query);
			return controller;
		}

		var activity = Assert.IsType<ActivityHistoryResponse>(Assert.IsType<JsonResult>(await Controller("?game=zerohour&range=day").Activity()).Value);
		Assert.Equal(12, Assert.Single(activity.Points).Players);
		var factions = Assert.IsType<FactionHistoryResponse>(Assert.IsType<JsonResult>(await Controller("?game=zerohour").Factions()).Value);
		Assert.Equal(("month", 0), (factions.Range, factions.Days.Count));
		Assert.Equal(400, Assert.IsType<JsonResult>(await Controller("?game=zerohour&range=decade").Activity()).StatusCode);
	}
}
