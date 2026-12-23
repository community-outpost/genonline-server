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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace GenOnlineService.Rest
{
	public readonly record struct PlayerListArgs(bool Online, string? Search, int? Tag = null);

	public static class PlayerArgs
	{
		public const int MinSearchLength = 2;
		public const int MaxIds = 100;

		// The connected players in one page, for a players.read token only
		public const int MaxOnlinePerPageWithToken = 1000;

		// At least one filter: online=true or a search of 2 or more characters; there is no unfiltered list of every account
		public static (PlayerListArgs Args, Failure? Failure) ReadList(IQueryCollection query)
		{
			bool online = false;
			if (query.TryGetValue("online", out var onlineText) && !bool.TryParse(onlineText, out online))
			{
				return (default, Result.Invalid("online"));
			}

			string? search = query.TryGetValue("search", out var searchText) ? searchText.ToString().Trim() : null;
			if (search != null && search.Length < MinSearchLength)
			{
				return (default, Result.Invalid("search"));
			}
			if (!online && search == null)
			{
				return (default, Result.Invalid("search"));
			}

			int? tag = null;
			int hash = search == null ? -1 : search.LastIndexOf('#');
			if (hash >= 0)
			{
				string tagText = search![(hash + 1)..].Trim();
				search = search[..hash].Trim();
				if (search.Length == 0 || tagText.Length > 4 || !tagText.All(char.IsAsciiDigit) || !int.TryParse(tagText, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < Database.DisplayNames.MinTag)
				{
					return (default, Result.Invalid("search"));
				}
				tag = value;
			}
			return (new PlayerListArgs(online, search, tag), null);
		}

		// A comma separated list of 1 to 100 positive ids; duplicates are dropped, the first position is kept
		public static (IReadOnlyList<long> Ids, Failure? Failure) ReadIds(string? text)
		{
			if (String.IsNullOrEmpty(text))
			{
				return ([], Result.Invalid("ids"));
			}

			List<long> ids = new();
			HashSet<long> seen = new();
			foreach (string part in text.Split(','))
			{
				if (!long.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id < 1)
				{
					return ([], Result.Invalid("ids"));
				}
				if (seen.Add(id))
				{
					ids.Add(id);
				}
			}
			return ids.Count > MaxIds ? ([], Result.Invalid("ids")) : (ids, null);
		}
	}

	public static class PlayerSearch
	{
		// The one player holding Name#tag: the name as the prefix search normalises it, the tag as a number
		public static async Task<(int Total, List<Database.PublicPlayer> Page)> ByNameAndTag(AppDbContext db, string name, int tag, int skip, int take)
		{
			string normalized = NameNormalizer.Normalize(name);
			IQueryable<User> matches = Database.PublicPlayers.Visible(db).Where(u => u.UsernameNormalized == normalized && u.NameTag == tag);
			int total = await matches.CountAsync();
			List<Database.PublicPlayer> page = await matches
				.OrderBy(u => u.ID)
				.Skip(skip)
				.Take(take)
				.Select(u => new Database.PublicPlayer(u.ID, u.Username, u.NameTag, u.CreatedAt))
				.ToListAsync();
			return (total, page);
		}
	}

	// The list of players (PlayerListController) and the stats batch (PlayerStatsBatchController) are the player routes a token may call
	public sealed class PlayersController : ApiControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public PlayersController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		// Blocked and deactivated accounts answer not_found; ratings are the stored ones
		[EndpointSummary("Reads the public profile of a player.")]
		[ProducesResponseType<PlayerProfileResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{userID:long}")]
		public async Task<IActionResult> Get(long userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			Database.PublicPlayer? player = await Database.PublicPlayers.Get(db, userID);
			if (player == null)
			{
				return RestResults.NotFound("user");
			}

			Dictionary<string, EloData> ratings = await Database.PlayerRatings.GetGames(db, userID);
			EloData elo = ratings[ClientGames.ZeroHour];
			return RestResults.Ok(new PlayerProfileResponse
			{
				Id = player.Value.ID,
				Name = player.Value.Name,
				Tag = PlayerTags.Of(player.Value.NameTag),
				Badges = RealtimeMembers.DisplayTagsOf(userID).Badges,
				CreatedAt = player.Value.CreatedAt,
				EloRating = elo.Rating,
				MonthlyEloRating = elo.MonthlyRating,
				EloMatches = elo.NumMatches,
				Ratings = GameRating.ListOf(ratings)
			});
		}

		// Stats are per game: the caller's game unless the query names one, read from the database since finished matches update it there
		[EndpointSummary("Reads the stats of a player.")]
		[ApiQueryParameter("game", "string", "The game of the stats, the caller's game by default.", Enum = new[] { "zerohour", "generals" })]
		[ProducesResponseType<PlayerStatsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{userID:long}/stats")]
		public async Task<IActionResult> GetStats(long userID)
		{
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			// The stored rating: asking the external leaderboard also saves it, and parallel reads of one player then queue on that row
			Dictionary<long, PlayerStats> found = await Database.UserStats.GetPlayerStatsBulk(db, [userID], game!);
			return found.TryGetValue(userID, out PlayerStats? stats) ? RestResults.Ok(PlayerStatsResponse.Of(stats)) : RestResults.NotFound("user");
		}
	}

	// Separate from PlayersController so a stats.read token reaches this route alone, it reads the stored ratings and never the external leaderboard
	[ApiController]
	[Tags("Players")]
	[Authorize(Policy = AuthPolicies.PlayerSessionOrStatsRead)]
	[TokenRateLimit]
	public sealed class PlayerStatsBatchController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public PlayerStatsBatchController(IDbContextFactory<AppDbContext> dbFactory)
		{
			m_dbFactory = dbFactory;
		}

		// Up to 100 players in one bulk read of the caller's game; unknown ids are left out
		[EndpointSummary("Reads the stats of several players.")]
		[ApiQueryParameter("game", "string", "The game of the stats, the caller's game by default.", Enum = new[] { "zerohour", "generals" })]
		[ProducesResponseType<PlayerStatsBatchResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/stats")]
		public async Task<IActionResult> GetStatsBatch([FromQuery] string? ids)
		{
			(IReadOnlyList<long> userIDs, Failure? failure) = PlayerArgs.ReadIds(ids);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			Dictionary<long, PlayerStats> found = await Database.UserStats.GetPlayerStatsBulk(db, userIDs.ToList(), game!);
			return RestResults.Ok(new PlayerStatsBatchResponse
			{
				Stats = userIDs.Where(found.ContainsKey).Select(userID => PlayerStatsResponse.Of(found[userID])).ToArray()
			});
		}
	}
}
