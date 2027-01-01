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

namespace GenOnlineService.Rest
{
	// The list of players (PlayerListController) and the stats batch (PlayerStatsBatchController) are the player routes a token may call
	public sealed class PlayersController : ApiControllerBase
	{
		private readonly PlayerCards m_cards;
		private readonly PlayerReadService m_players;
		private readonly Identity.ClientRegistry m_clients;

		public PlayersController(PlayerCards cards, PlayerReadService players, IAuthorizationService authorization, Identity.ClientRegistry clients) : base(authorization)
		{
			m_cards = cards;
			m_clients = clients;
			m_players = players;
		}

		// Blocked and deactivated accounts answer not_found; ratings are the stored ones
		[EndpointSummary("Reads the public profile of a player.")]
		[ProducesResponseType<PlayerProfileResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{userID:long}")]
		public async Task<IActionResult> Get(long userID)
		{
			if (await m_players.ProfileAsync(userID, HttpContext.RequestAborted) is not var (player, ratings))
			{
				return RestResults.NotFound("user");
			}

			EloData elo = ratings[ClientGames.ZeroHour];
			return RestResults.Ok(new PlayerProfileResponse
			{
				Id = player.ID,
				Name = player.Name,
				Tag = PlayerTags.Of(player.NameTag),
				Badges = m_cards.DisplayTagsOf(userID).Badges,
				CreatedAt = player.CreatedAt,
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
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this, m_clients);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			Dictionary<long, PlayerStats> found = await m_players.StatsAsync([userID], game!, HttpContext.RequestAborted);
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
		private readonly PlayerReadService m_players;
		private readonly Identity.ClientRegistry m_clients;

		public PlayerStatsBatchController(PlayerReadService players, Identity.ClientRegistry clients)
		{
			m_clients = clients;
			m_players = players;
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
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this, m_clients);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			Dictionary<long, PlayerStats> found = await m_players.StatsAsync(userIDs.ToList(), game!, HttpContext.RequestAborted);
			return RestResults.Ok(new PlayerStatsBatchResponse
			{
				Stats = userIDs.Where(found.ContainsKey).Select(userID => PlayerStatsResponse.Of(found[userID])).ToArray()
			});
		}
	}
}
