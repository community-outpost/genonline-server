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

using GenOnlineService.Api;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	public static class LeaderboardIds
	{
		public const string Elo = "elo";

		public static bool IsKnown(string id) => id == Elo;
	}

	public static class LeaderboardArgs
	{
		public static (string? Game, Failure? Failure) ReadGame(IQueryCollection query)
		{
			if (!query.TryGetValue("game", out var text))
			{
				return (ClientGames.ZeroHour, null);
			}
			return text.Count == 1 && ClientGames.Rated.Contains(text[0]) ? (text[0], null) : (null, Result.Invalid("game"));
		}

		public const string AllTime = "all_time";

		// A start applies only to the day, month and year boards and must be the first day of that period
		public static (string? Period, DateOnly Start, Failure? Failure) ReadPeriod(IQueryCollection query, DateTime utcNow)
		{
			string period = AllTime;
			if (query.TryGetValue("period", out var periodText))
			{
				if (periodText.Count != 1 || periodText[0] is not (AllTime or LeaderboardPeriods.Day or LeaderboardPeriods.Month or LeaderboardPeriods.Year))
				{
					return (null, default, Result.Invalid("period"));
				}
				period = periodText[0]!;
			}

			bool hasStart = query.TryGetValue("start", out var startText);
			if (period == AllTime)
			{
				return hasStart ? (null, default, Result.Invalid("start")) : (null, default, null);
			}

			DateOnly current = StartOf(period, utcNow);
			if (!hasStart)
			{
				return (period, current, null);
			}
			if (startText.Count != 1 || !DateOnly.TryParseExact(startText[0], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateOnly start) || StartOf(period, start.ToDateTime(TimeOnly.MinValue)) != start)
			{
				return (null, default, Result.Invalid("start"));
			}
			return (period, start, null);
		}

		private static DateOnly StartOf(string period, DateTime utc) => period switch
		{
			LeaderboardPeriods.Day => LeaderboardPeriods.DayStart(utc),
			LeaderboardPeriods.Month => LeaderboardPeriods.MonthStart(utc),
			_ => LeaderboardPeriods.YearStart(utc)
		};

		// The game named in the query, else the game of the calling client, else Zero Hour
		public static (string? Game, Failure? Failure) ReadCallerGame(ControllerBase controller)
		{
			if (controller.Request.Query.ContainsKey("game"))
			{
				return ReadGame(controller.Request.Query);
			}
			return (ClientGames.RatedOf(GenOnlineService.Identity.ClientRegistry.Find(TokenHelper.GetClientID(controller))?.Game ?? ClientGames.ZeroHour), null);
		}
	}

	public sealed record LeaderboardEntryView
	{
		public int Rank { get; init; }
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		// "0042": Name#tag is unique, the name alone is not
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public int Rating { get; init; }
		public int Matches { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Wins { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Losses { get; init; }
	}

	[ApiFixture("get-leaderboards.response")]
	public sealed record LeaderboardResponse
	{
		public string Id { get; init; } = "";
		public string Game { get; init; } = "";
		public IReadOnlyList<LeaderboardEntryView> Entries { get; init; } = [];
	}

	// Public, so the website shows rankings without a session
	[ApiController]
	[AllowAnonymous]
	[AllowSignInCookie]
	public sealed class LeaderboardsController : ControllerBase
	{
		private static readonly TimeSpan s_orderCacheTime = TimeSpan.FromMinutes(1);
		private static readonly ConcurrentDictionary<string, SemaphoreSlim> s_orderGates = new(StringComparer.Ordinal);

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IMemoryCache m_cache;

		public LeaderboardsController(IDbContextFactory<AppDbContext> dbFactory, IMemoryCache cache)
		{
			m_dbFactory = dbFactory;
			m_cache = cache;
		}

		// elo: all-time ELO of visible players with at least one rated match in the game, highest first, ties by user id;
		// rank is the position in that order, offset paged with ?page=&per_page=
		[EndpointSummary("Reads a leaderboard. The `all_time` order and ratings can be a minute old.")]
		[ProducesResponseType<LeaderboardResponse>(StatusCodes.Status200OK)]
		[ApiQueryParameter("game", "string", "The game the leaderboard ranks, `zerohour` by default.", Enum = new[] { "zerohour", "generals" })]
		[ApiQueryParameter("period", "string", "The span the leaderboard ranks, `all_time` by default; a day, month or year board ranks points and carries `wins` and `losses`.", Enum = new[] { "all_time", "day", "month", "year" })]
		[ApiQueryParameter("start", "string", "The first day of the day, month or year to show as `YYYY-MM-DD`, the current one by default; not valid for `all_time`.", Format = "date")]
		[HttpGet("~/api/v1/leaderboards/{id}")]
		public async Task<IActionResult> Get(string id)
		{
			if (!LeaderboardIds.IsKnown(id))
			{
				return RestResults.NotFound("leaderboard");
			}

			(OffsetPage page, Failure? failure) = Paging.ReadOffset(Request);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadGame(Request.Query);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			(string? period, DateOnly start, Failure? periodFailure) = LeaderboardArgs.ReadPeriod(Request.Query, DateTime.UtcNow);
			if (periodFailure != null)
			{
				return RestResults.Fail(periodFailure.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (period != null)
			{
				(int periodTotal, List<Database.PeriodRankedPlayer> periodRanked) = await Database.Leaderboards.GetRankedPeriod(db, game!, period, start, page.Skip, page.PerPage);

				Paging.WriteOffsetHeaders(HttpContext, page, periodTotal);
				return RestResults.Ok(new LeaderboardResponse
				{
					Id = id,
					Game = game!,
					Entries = periodRanked.Select((entry, index) => new LeaderboardEntryView
					{
						Rank = page.Skip + index + 1,
						UserId = entry.UserID,
						Name = entry.Name,
						Tag = PlayerTags.Of(entry.NameTag),
						Rating = entry.Points,
						Matches = entry.Wins + entry.Losses,
						Wins = entry.Wins,
						Losses = entry.Losses
					}).ToArray()
				});
			}

			// Sites read this board page by page all day, and ranking every player for each page kept the database busy
			var orderKey = (typeof(Database.RankedRating), game);
			if (!m_cache.TryGetValue(orderKey, out Database.RankedRating[]? ranked))
			{
				// the cache does not hold back requests that miss together, so one reads the order and the others wait for it
				SemaphoreSlim gate = s_orderGates.GetOrAdd(game!, _ => new SemaphoreSlim(1, 1));
				await gate.WaitAsync(HttpContext.RequestAborted);
				try
				{
					ranked = await m_cache.GetOrCreateAsync(orderKey, entry =>
					{
						entry.AbsoluteExpirationRelativeToNow = s_orderCacheTime;
						return Database.PlayerRatings.GetRanked(db, game!);
					});
				}
				finally
				{
					gate.Release();
				}
			}
			var entries = ranked!.Skip(page.Skip).Take(page.PerPage).Select((rating, index) => (Rank: page.Skip + index + 1, Rating: rating)).ToList();
			// Names are read now, so a player who was blocked or renamed since the order was read is not shown as before
			Dictionary<long, Database.PublicPlayer> players = await Database.PublicPlayers.GetBulk(db, entries.Select(e => e.Rating.UserID).ToList());

			Paging.WriteOffsetHeaders(HttpContext, page, ranked!.Length);
			return RestResults.Ok(new LeaderboardResponse
			{
				Id = id,
				Game = game!,
				Entries = entries.Where(e => players.ContainsKey(e.Rating.UserID)).Select(e => new LeaderboardEntryView
				{
					Rank = e.Rank,
					UserId = e.Rating.UserID,
					Name = players[e.Rating.UserID].Name,
					Tag = PlayerTags.Of(players[e.Rating.UserID].NameTag),
					Rating = e.Rating.Rating,
					Matches = e.Rating.Matches
				}).ToArray()
			});
		}
	}
}
