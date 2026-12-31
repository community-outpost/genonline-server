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

using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The stored rating of each player per game
	public sealed class RatingRepository
	{
		// The whole board without names, highest rating first, ties by user id
		public Task<Database.RankedRating[]> GetRanked(AppDbContext db, string game) =>
			(from rating in db.PlayerRatings.AsNoTracking()
			 join user in Database.PublicPlayers.Visible(db) on rating.UserID equals user.ID
			 where rating.Game == game && rating.Kind == RatingKinds.AllTime && rating.MatchesPlayed > 0
			 orderby rating.Rating descending, rating.UserID
			 select new Database.RankedRating(rating.UserID, rating.Rating, rating.MatchesPlayed)).ToArrayAsync();

		public async Task<Dictionary<long, EloData>> GetBulk(AppDbContext db, List<long> userIds, string game)
		{
			var rows = await db.PlayerRatings.AsNoTracking()
				.Where(r => r.Game == game && userIds.Contains(r.UserID))
				.ToListAsync();

			var results = new Dictionary<long, EloData>();

			foreach (var group in rows.GroupBy(r => r.UserID))
			{
				PlayerRating? allTime = group.FirstOrDefault(r => r.Kind == RatingKinds.AllTime);
				PlayerRating? monthly = group.FirstOrDefault(r => r.Kind == RatingKinds.Monthly);

				results[group.Key] = new EloData(
					allTime?.Rating ?? EloConfig.BaseRating,
					monthly?.Rating ?? EloConfig.BaseRating,
					allTime?.MatchesPlayed ?? 0);
			}

			return results;
		}

		// One rating per rated game, the base rating for a game the player has no rating in
		public async Task<Dictionary<string, EloData>> GetGames(AppDbContext db, long userId)
		{
			Dictionary<string, EloData> games = new();
			foreach (string game in ClientGames.Rated)
			{
				games[game] = (await GetBulk(db, [userId], game)).GetValueOrDefault(userId) ?? new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
			}
			return games;
		}

		// The all-time row holds the match count; the monthly row keeps its own
		public async Task Save(AppDbContext db, long userId, string game, EloData data, CancellationToken cancellationToken = default)
		{
			for (int attempt = 0; ; attempt++)
			{
				try
				{
					DateTime now = DateTime.UtcNow;
					var rows = await db.PlayerRatings.AsTracking()
						.Where(r => r.UserID == userId && r.Game == game)
						.ToListAsync(cancellationToken);

					PlayerRating allTime = rows.FirstOrDefault(r => r.Kind == RatingKinds.AllTime) ?? Add(db, userId, game, RatingKinds.AllTime);
					PlayerRating monthly = rows.FirstOrDefault(r => r.Kind == RatingKinds.Monthly) ?? Add(db, userId, game, RatingKinds.Monthly);

					allTime.Rating = data.Rating;
					allTime.MatchesPlayed = data.NumMatches;
					allTime.UpdatedAt = now;
					monthly.Rating = data.MonthlyRating;
					monthly.UpdatedAt = now;

					await db.SaveChangesAsync(cancellationToken);
					return;
				}
				catch (DbUpdateException ex) when (attempt == 0 && DbHelpers.IsUniqueViolation(ex))
				{
					// A concurrent save created the rows first, so the second attempt updates them
					db.ChangeTracker.Clear();
				}
				catch
				{
					db.ChangeTracker.Clear();
					throw;
				}
			}
		}

		private static PlayerRating Add(AppDbContext db, long userId, string game, string kind)
		{
			var row = new PlayerRating { UserID = userId, Game = game, Kind = kind, Rating = EloConfig.BaseRating };
			db.PlayerRatings.Add(row);
			return row;
		}

		// A player without a rating has the base rating
		public async Task<Dictionary<long, EloData>> GetBulkELOData(AppDbContext db, List<long> userIds, string game)
		{
			if (userIds == null || userIds.Count == 0)
				return new();

			// A failed read throws, because a base rating in its place would overwrite the stored one
			Dictionary<long, EloData> results = await GetBulk(db, userIds, game);

			foreach (long id in userIds)
			{
				if (!results.ContainsKey(id))
					results[id] = new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
			}

			return results;
		}

		// The Zero Hour rating the external leaderboard answered with, false for a user that is gone
		public async Task<bool> SaveExternalELOData(AppDbContext db, long userId, EloData newEloData, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(db);
			ArgumentNullException.ThrowIfNull(newEloData);

			if (!await db.Users.AnyAsync(u => u.ID == userId, cancellationToken))
			{
				return false;
			}

			await Save(db, userId, ClientGames.ZeroHour, newEloData, cancellationToken);
			return true;
		}
	}
}
