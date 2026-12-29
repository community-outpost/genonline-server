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

using GenOnlineService.OpenApi;
using GenOnlineService.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	public sealed record ActivityHistoryResponse
	{
		public string Game { get; init; } = "";
		public string Range { get; init; } = "";
		// seconds each point covers
		public int Interval { get; init; }
		public IReadOnlyList<ActivityPoint> Points { get; init; } = [];
	}

	public sealed record FactionHistoryDay
	{
		public DateOnly Day { get; init; }
		public IReadOnlyList<FactionStat> Factions { get; init; } = [];
	}

	public sealed record FactionHistoryResponse
	{
		public string Game { get; init; } = "";
		public string Range { get; init; } = "";
		public IReadOnlyList<FactionHistoryDay> Days { get; init; } = [];
	}

	// The website draws its graphs from these, so the routes are anonymous like the current counts
	[ApiController]
	[AllowAnonymous]
	public sealed class StatsHistoryController : ControllerBase
	{
		private readonly GlobalStatsService m_stats;
		private readonly Identity.ClientRegistry m_clients;

		public StatsHistoryController(GlobalStatsService stats, Identity.ClientRegistry clients)
		{
			m_clients = clients;
			m_stats = stats;
		}

		internal static (DateTime Since, TimeSpan Interval)? SpanOf(string range, DateTime utcNow)
		{
			(TimeSpan Length, TimeSpan Interval)? span = range switch
			{
				"day" => (TimeSpan.FromDays(1), StatsHistoryRepository.Finest),
				"week" => (TimeSpan.FromDays(7), TimeSpan.FromHours(1)),
				"month" => (TimeSpan.FromDays(30), TimeSpan.FromHours(1)),
				"year" => (TimeSpan.FromDays(365), TimeSpan.FromDays(1)),
				_ => null
			};
			if (range == "all")
			{
				return (DateTime.UnixEpoch, TimeSpan.FromDays(1));
			}
			return span == null ? null : (StatsHistoryRepository.Floor(utcNow - span.Value.Length, span.Value.Interval), span.Value.Interval);
		}

		[EndpointSummary("Reads the average and peak player and lobby counts over time.")]
		[ApiQueryParameter("game", "string", "The game of the match and queue counts, the caller's game or `zerohour` by default; players and lobbies are shared by both.", Enum = new[] { "zerohour", "generals" })]
		[ApiQueryParameter("range", "string", "How far back to read, `week` by default. A point covers 5 minutes for `day`, an hour for `week` and `month` and a day otherwise.", Enum = new[] { "day", "week", "month", "year", "all" })]
		[ProducesResponseType<ActivityHistoryResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/stats/history")]
		public Task<IActionResult> Activity() => Answer("week", async (game, range, since, interval) => new ActivityHistoryResponse
		{
			Game = game,
			Range = range,
			Interval = (int)interval.TotalSeconds,
			Points = await m_stats.ActivityAsync(game, range, since, interval)
		});

		[EndpointSummary("Reads the matches and wins per army for each finished UTC day.")]
		[ApiQueryParameter("game", "string", "The game of the armies, the caller's game or `zerohour` by default.", Enum = new[] { "zerohour", "generals" })]
		[ApiQueryParameter("range", "string", "How far back to read, `month` by default.", Enum = new[] { "day", "week", "month", "year", "all" })]
		[ProducesResponseType<FactionHistoryResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/stats/factions/history")]
		public Task<IActionResult> Factions() => Answer("month", async (game, range, since, _) => new FactionHistoryResponse
		{
			Game = game,
			Range = range,
			Days = (await m_stats.FactionDaysAsync(game, range, since))
				.GroupBy(d => d.Day)
				.Select(day => new FactionHistoryDay
				{
					Day = day.Key,
					Factions = day.Select(d => new FactionStat { Side = d.Side, Matches = d.Matches, Wins = d.Wins }).ToList()
				})
				.ToList()
		});

		private async Task<IActionResult> Answer<T>(string defaultRange, Func<string, string, DateTime, TimeSpan, Task<T>> read) where T : class
		{
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this, m_clients);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			string range = Request.Query.TryGetValue("range", out var text) ? text.ToString() : defaultRange;
			if (SpanOf(range, DateTime.UtcNow) is not var (since, interval))
			{
				return RestResults.Fail(Result.Invalid("range"));
			}

			T answer = await read(game!, range, since, interval);
			// The default game follows the caller's token
			Response.Headers.CacheControl = "public, max-age=300";
			Response.Headers.Vary = "Authorization";
			return RestResults.Ok(answer);
		}
	}
}
