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

namespace GenOnlineService
{
	// The rating a player has now: the external leaderboard is asked first for the games it rates, and its answer is stored
	public sealed class PlayerRatingService(RatingRepository ratings, PlayerStatsRepository stats)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(PlayerRatingService));

		// The rating of the external leaderboard when it rates the game, else the stored one
		public async Task<EloData> GetELOData(AppDbContext db, long userId, string game)
		{
			try
			{
				var apiElo = await ExternalLeaderboardsClient.GetEloFromApi(userId, game);
				if (apiElo != null)
				{
					// The stored rating is the fallback when the external API is unavailable
					await SaveELOData(db, userId, game, apiElo);
					return apiElo;
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetELOData API call failed");
			}

			try
			{
				Dictionary<long, EloData> stored = await ratings.GetBulk(db, new List<long> { userId }, game);
				if (stored.TryGetValue(userId, out EloData? result))
					return result;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetELOData fallback failed");
			}

			return new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
		}

		private async Task SaveELOData(AppDbContext db, long userId, string game, EloData newEloData, CancellationToken cancellationToken = default)
		{
			try
			{
				await ratings.Save(db, userId, game, newEloData, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "SaveELOData failed");
			}
		}

		// The rating and stats of one player in one game; the external leaderboard is asked for the rating first when it rates the game
		public async Task<PlayerStats> GetPlayerStats(AppDbContext db, long userId, string game)
		{
			EloData elo;
			try
			{
				elo = await GetELOData(db, userId, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStats failed");
				return new PlayerStats(userId, EloConfig.BaseRating, 0, EloConfig.BaseRating);
			}

			PlayerStats ps = new PlayerStats(userId, elo.Rating, elo.NumMatches, elo.MonthlyRating);
			try
			{
				await stats.FillStats(db, new Dictionary<long, PlayerStats> { [userId] = ps }, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStats failed");
			}

			return ps;
		}

		// A session carries the Zero Hour rating, so the sign-in of another game's client only refreshes the stored rating of that game
		public async Task<PlayerStats> LoadForSession(AppDbContext db, long userId, string? clientGame)
		{
			if (clientGame is not (null or ClientGames.ZeroHour) && ExternalLeaderboardsClient.Rates(clientGame))
			{
				await GetELOData(db, userId, clientGame);
			}
			return await GetPlayerStats(db, userId, ClientGames.ZeroHour);
		}
	}
}
