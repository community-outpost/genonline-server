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
	// The stats of each player per game, as the finished matches added them up
	public sealed class PlayerStatsRepository(RatingRepository ratingRows)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(PlayerStatsRepository));

		internal async Task FillStats(AppDbContext db, Dictionary<long, PlayerStats> byUser, string game)
		{
			List<long> ids = byUser.Keys.ToList();
			List<PlayerGeneralStat> generals = await db.PlayerGeneralStats.AsNoTracking().Where(s => s.Game == game && ids.Contains(s.UserId)).ToListAsync();
			Dictionary<long, PlayerGameStat> games = await db.PlayerGameStats.AsNoTracking().Where(s => s.Game == game && ids.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId);
			foreach (var (userId, stats) in byUser)
			{
				PlayerStatColumns.Apply(stats, generals.Where(s => s.UserId == userId), games.GetValueOrDefault(userId));
			}
		}

		// Stored stats of the visible users among userIds in one game; ratings come from player_ratings, not the external API
		public async Task<Dictionary<long, PlayerStats>> GetPlayerStatsBulk(AppDbContext db, List<long> userIds, string game)
		{
			var results = new Dictionary<long, PlayerStats>();
			if (userIds.Count == 0)
				return results;

			List<long> known = await Database.PublicPlayers.Visible(db)
				.Where(u => userIds.Contains(u.ID))
				.Select(u => u.ID)
				.ToListAsync();
			if (known.Count == 0)
				return results;

			Dictionary<long, EloData> ratings = await ratingRows.GetBulk(db, known, game);
			foreach (long userId in known)
			{
				EloData elo = ratings.TryGetValue(userId, out EloData? stored) ? stored : new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
				results[userId] = new PlayerStats(userId, elo.Rating, elo.NumMatches, elo.MonthlyRating);
			}

			try
			{
				await FillStats(db, results, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStatsBulk could not read the stats");
			}

			return results;
		}

		// Runs in the transaction that finishes the match; each row changes in one upsert, so matches finishing together never lose a count
		public async Task AddMatchStats(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			Match? match = await db.Matches.AsNoTracking().Include(m => m.Players).FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);
			if (match == null)
			{
				return;
			}

			string game = ClientGames.RatedOf(match.Game ?? ClientGames.ZeroHour);
			foreach (var (userId, deltas) in MatchStatRules.MatchStatDeltas(match, match.Players).OrderBy(kv => kv.Key))
			{
				foreach (var row in deltas.GroupBy(kv => kv.Key % PlayerStatColumns.GeneralsPerBlock).OrderBy(g => g.Key))
				{
					List<string> columns = row.Select(kv => PlayerStatColumns.GeneralColumnOf(kv.Key)!.Column).ToList();
					List<object> values = new() { userId, game, (short)row.Key };
					values.AddRange(row.Select(kv => (object)kv.Value));
					await db.Database.ExecuteSqlRawAsync(PlayerStatColumns.AddSql(columns), values, cancellationToken);
				}
			}
			bool quickMatch = match.LobbyType == ELobbyType.QuickMatch;
			foreach (var (userId, outcome) in MatchStatRules.MatchOutcomes(match, match.Players).OrderBy(kv => kv.Key))
			{
				await db.Database.ExecuteSqlRawAsync(PlayerStatColumns.StreakSql(outcome, quickMatch), new object[] { userId, game }, cancellationToken);
			}
		}
	}
}
