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
	// The live counts over time and the matches and wins per army of each finished day
	public sealed class StatsHistoryRepository(FactionStatsRepository factions)
	{
		public static readonly TimeSpan Finest = TimeSpan.FromMinutes(5);
		private static readonly TimeSpan[] s_intervals = [Finest, TimeSpan.FromHours(1), TimeSpan.FromDays(1)];

		// The hours and days stay
		private static readonly TimeSpan FinestRetention = TimeSpan.FromDays(90);

		// A day is stored this long after it ends, so matches finishing at midnight have their results
		private static readonly TimeSpan DaySettle = TimeSpan.FromHours(1);

		internal static DateTime Floor(DateTime utc, TimeSpan interval) => new DateTime(utc.Ticks - utc.Ticks % interval.Ticks, DateTimeKind.Utc);

		// Adds the readings to the row of every interval they fall in, all in one transaction
		public async Task Store(AppDbContext db, IReadOnlyCollection<ActivityRollup> rollups, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			foreach (ActivityRollup r in rollups)
			{
				foreach (TimeSpan interval in s_intervals)
				{
					await db.Database.ExecuteSqlInterpolatedAsync($@"
						INSERT INTO activity_rollups AS a (game, interval_seconds, started_at, readings, players_sum, players_peak,
							lobbies_sum, lobbies_peak, in_match_sum, in_match_peak, in_queue_sum, in_queue_peak)
						VALUES ({r.Game}, {(int)interval.TotalSeconds}, {Floor(r.StartedAt, interval)}, {r.Readings}, {r.PlayersSum}, {r.PlayersPeak},
							{r.LobbiesSum}, {r.LobbiesPeak}, {r.InMatchSum}, {r.InMatchPeak}, {r.InQueueSum}, {r.InQueuePeak})
						ON CONFLICT (game, interval_seconds, started_at) DO UPDATE SET
							readings = a.readings + EXCLUDED.readings,
							players_sum = a.players_sum + EXCLUDED.players_sum, players_peak = GREATEST(a.players_peak, EXCLUDED.players_peak),
							lobbies_sum = a.lobbies_sum + EXCLUDED.lobbies_sum, lobbies_peak = GREATEST(a.lobbies_peak, EXCLUDED.lobbies_peak),
							in_match_sum = a.in_match_sum + EXCLUDED.in_match_sum, in_match_peak = GREATEST(a.in_match_peak, EXCLUDED.in_match_peak),
							in_queue_sum = a.in_queue_sum + EXCLUDED.in_queue_sum, in_queue_peak = GREATEST(a.in_queue_peak, EXCLUDED.in_queue_peak)", cancellationToken);
				}
			}
			await transaction.CommitAsync(cancellationToken);
		}

		public Task<int> Purge(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime before = utcNow - FinestRetention;
			int finest = (int)Finest.TotalSeconds;
			return db.ActivityRollups.Where(r => r.IntervalSeconds == finest && r.StartedAt < before).ExecuteDeleteAsync(cancellationToken);
		}

		// Stores every finished day since the last stored one, the first run every day since the first match
		public async Task FillFactionDays(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateOnly end = DateOnly.FromDateTime(utcNow - DaySettle);
			foreach (string game in ClientGames.Rated)
			{
				bool zeroHour = game == ClientGames.ZeroHour;
				DateOnly? last = await db.FactionDays.Where(d => d.Game == game).MaxAsync(d => (DateOnly?)d.Day, cancellationToken);
				DateTime? first = last != null ? null : await db.Matches
					.Where(m => m.FinishedAt != null && (m.Game == game || (zeroHour && m.Game == null)))
					.MinAsync(m => m.FinishedAt, cancellationToken);
				if (last == null && first == null)
				{
					continue;
				}

				for (DateOnly day = last?.AddDays(1) ?? DateOnly.FromDateTime(first!.Value); day < end; day = day.AddDays(1))
				{
					FactionStatsStructure stats = await factions.Compute(db, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), game, cancellationToken);
					db.FactionDays.AddRange(Enumerable.Range(0, FactionStatsStructure.numSides).Select(index => new FactionDay
					{
						Game = game, Day = day, Side = FactionStatsRepository.FirstSide + index, Matches = stats.matches[index], Wins = stats.wins[index]
					}));
					await db.SaveChangesAsync(cancellationToken);
					db.ChangeTracker.Clear();
				}
			}
		}

		// Averages and peaks per interval, oldest first; an interval the service was down for is left out
		public async Task<List<ActivityPoint>> ReadActivity(AppDbContext db, string game, DateTime since, TimeSpan interval, CancellationToken cancellationToken = default)
		{
			int seconds = (int)interval.TotalSeconds;
			List<ActivityRollup> rows = await db.ActivityRollups.AsNoTracking()
				.Where(r => r.Game == game && r.IntervalSeconds == seconds && r.StartedAt >= since)
				.OrderBy(r => r.StartedAt).ToListAsync(cancellationToken);
			return rows.Select(r => new ActivityPoint
			{
				At = r.StartedAt,
				Players = Average(r.PlayersSum, r.Readings), PlayersPeak = r.PlayersPeak,
				Lobbies = Average(r.LobbiesSum, r.Readings), LobbiesPeak = r.LobbiesPeak,
				PlayersInMatch = Average(r.InMatchSum, r.Readings), PlayersInMatchPeak = r.InMatchPeak,
				PlayersInQueue = Average(r.InQueueSum, r.Readings), PlayersInQueuePeak = r.InQueuePeak
			}).ToList();
		}

		private static int Average(long sum, int readings) => (int)Math.Round((double)sum / readings, MidpointRounding.AwayFromZero);

		public Task<List<FactionDay>> ReadFactionDays(AppDbContext db, string game, DateOnly since, CancellationToken cancellationToken = default)
		{
			return db.FactionDays.AsNoTracking().Where(d => d.Game == game && d.Day >= since)
				.OrderBy(d => d.Day).ThenBy(d => d.Side).ToListAsync(cancellationToken);
		}
	}
}
