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
	// The matches and wins of each army, counted from the match tables
	public sealed class FactionStatsRepository
	{
		public const int FirstSide = 2;

		// Every recorded match that finished since 00:00 UTC, the ones with AI included; counted on ix_matches_game_finished
		public Task<int> CountToday(AppDbContext db, DateTime utcNow, string game, CancellationToken cancellationToken = default)
		{
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			bool zeroHour = game == ClientGames.ZeroHour;
			return db.Matches.AsNoTracking().CountAsync(match => match.FinishedAt != null && match.FinishedAt >= dayStart
				&& (match.Game == game || (zeroHour && match.Game == null)), cancellationToken);
		}

		// The UTC day of utcNow. A match stored before its game was recorded counts as Zero Hour, the only game then
		public async Task<FactionStatsStructure> Compute(AppDbContext db, DateTime utcNow, string game, CancellationToken cancellationToken = default)
		{
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			DateTime dayEnd = dayStart.AddDays(1);
			int lastSide = FirstSide + FactionStatsStructure.numSides - 1;
			bool zeroHour = game == ClientGames.ZeroHour;

			var rows = await (
				from player in db.MatchPlayers.AsNoTracking()
				join match in db.Matches.AsNoTracking() on player.MatchId equals match.Id
				where match.FinishedAt != null && match.FinishedAt >= dayStart && match.FinishedAt < dayEnd && !match.HasAi
					&& (match.Game == game || (zeroHour && match.Game == null))
					&& player.UserId != null && player.Result != null
					&& player.Side >= FirstSide && player.Side <= lastSide
				group player by player.Side into bySide
				select new
				{
					Side = bySide.Key!.Value,
					Matches = bySide.Count(),
					Wins = bySide.Count(p => p.Result == MatchResults.Win)
				})
				.ToListAsync(cancellationToken);

			var stats = new FactionStatsStructure();
			foreach (var row in rows)
			{
				stats.matches[row.Side - FirstSide] = row.Matches;
				stats.wins[row.Side - FirstSide] = row.Wins;
			}

			return stats;
		}
	}
}
