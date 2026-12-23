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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// The live counts of a game over one interval: sums over the readings for the average, and the highest reading. Players and
// lobbies are shared by both games. The same readings are kept per 5 minutes, hour and UTC day.
public class ActivityRollup
{
	public string Game { get; set; } = ClientGames.ZeroHour;
	public int IntervalSeconds { get; set; }
	public DateTime StartedAt { get; set; } = DateTime.UnixEpoch;
	public int Readings { get; set; }
	public long PlayersSum { get; set; }
	public int PlayersPeak { get; set; }
	public long LobbiesSum { get; set; }
	public int LobbiesPeak { get; set; }
	public long InMatchSum { get; set; }
	public int InMatchPeak { get; set; }
	public long InQueueSum { get; set; }
	public int InQueuePeak { get; set; }
}

public class ActivityRollupConfiguration : IEntityTypeConfiguration<ActivityRollup>
{
	public void Configure(EntityTypeBuilder<ActivityRollup> builder)
	{
		builder.ToTable("activity_rollups");
		builder.HasKey(e => new { e.Game, e.IntervalSeconds, e.StartedAt });
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(e => e.IntervalSeconds).HasColumnName("interval_seconds").ValueGeneratedNever();
		builder.Property(e => e.StartedAt).HasColumnName("started_at");
		builder.Property(e => e.Readings).HasColumnName("readings");
		builder.Property(e => e.PlayersSum).HasColumnName("players_sum");
		builder.Property(e => e.PlayersPeak).HasColumnName("players_peak");
		builder.Property(e => e.LobbiesSum).HasColumnName("lobbies_sum");
		builder.Property(e => e.LobbiesPeak).HasColumnName("lobbies_peak");
		builder.Property(e => e.InMatchSum).HasColumnName("in_match_sum");
		builder.Property(e => e.InMatchPeak).HasColumnName("in_match_peak");
		builder.Property(e => e.InQueueSum).HasColumnName("in_queue_sum");
		builder.Property(e => e.InQueuePeak).HasColumnName("in_queue_peak");
	}
}

public sealed record ActivityReading(string Game, int Players, int Lobbies, int InMatch, int InQueue);

// Matches and wins of one army on one finished UTC day; a stored day holds every army, the ones nobody played too
public class FactionDay
{
	public string Game { get; set; } = ClientGames.ZeroHour;
	public DateOnly Day { get; set; }
	public int Side { get; set; }
	public int Matches { get; set; }
	public int Wins { get; set; }
}

public class FactionDayConfiguration : IEntityTypeConfiguration<FactionDay>
{
	public void Configure(EntityTypeBuilder<FactionDay> builder)
	{
		builder.ToTable("faction_days");
		builder.HasKey(e => new { e.Game, e.Day, e.Side });
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(e => e.Day).HasColumnName("day");
		builder.Property(e => e.Side).HasColumnName("side").ValueGeneratedNever();
		builder.Property(e => e.Matches).HasColumnName("matches");
		builder.Property(e => e.Wins).HasColumnName("wins");
	}
}

public sealed record ActivityPoint
{
	public DateTime At { get; init; }
	public int Players { get; init; }
	public int PlayersPeak { get; init; }
	public int Lobbies { get; init; }
	public int LobbiesPeak { get; init; }
	public int PlayersInMatch { get; init; }
	public int PlayersInMatchPeak { get; init; }
	public int PlayersInQueue { get; init; }
	public int PlayersInQueuePeak { get; init; }
}

namespace Database
{
	// Collects the readings of this copy between two writes
	public sealed class ActivityRecorder
	{
		private readonly object m_lock = new();
		private Dictionary<(string Game, DateTime StartedAt), ActivityRollup> m_open = new();

		public void Add(DateTime utcNow, IEnumerable<ActivityReading> readings)
		{
			DateTime startedAt = StatsHistory.Floor(utcNow, StatsHistory.Finest);
			foreach (ActivityReading r in readings)
			{
				Merge(new ActivityRollup
				{
					Game = r.Game, StartedAt = startedAt, Readings = 1,
					PlayersSum = r.Players, PlayersPeak = r.Players, LobbiesSum = r.Lobbies, LobbiesPeak = r.Lobbies,
					InMatchSum = r.InMatch, InMatchPeak = r.InMatch, InQueueSum = r.InQueue, InQueuePeak = r.InQueue
				});
			}
		}

		// A failed write puts its readings back, so an outage of the database loses none
		public async Task Write(AppDbContext db, CancellationToken cancellationToken = default)
		{
			Dictionary<(string, DateTime), ActivityRollup> taken;
			lock (m_lock)
			{
				taken = m_open;
				m_open = new();
			}
			if (taken.Count == 0)
			{
				return;
			}
			try
			{
				await StatsHistory.Store(db, taken.Values, cancellationToken);
			}
			catch
			{
				foreach (ActivityRollup rollup in taken.Values)
				{
					Merge(rollup);
				}
				throw;
			}
		}

		private void Merge(ActivityRollup add)
		{
			lock (m_lock)
			{
				if (!m_open.TryGetValue((add.Game, add.StartedAt), out ActivityRollup? open))
				{
					m_open[(add.Game, add.StartedAt)] = add;
					return;
				}
				open.Readings += add.Readings;
				open.PlayersSum += add.PlayersSum;
				open.PlayersPeak = Math.Max(open.PlayersPeak, add.PlayersPeak);
				open.LobbiesSum += add.LobbiesSum;
				open.LobbiesPeak = Math.Max(open.LobbiesPeak, add.LobbiesPeak);
				open.InMatchSum += add.InMatchSum;
				open.InMatchPeak = Math.Max(open.InMatchPeak, add.InMatchPeak);
				open.InQueueSum += add.InQueueSum;
				open.InQueuePeak = Math.Max(open.InQueuePeak, add.InQueuePeak);
			}
		}
	}

	public static class StatsHistory
	{
		public static readonly TimeSpan Finest = TimeSpan.FromMinutes(5);
		private static readonly TimeSpan[] s_intervals = [Finest, TimeSpan.FromHours(1), TimeSpan.FromDays(1)];

		// The hours and days stay
		private static readonly TimeSpan FinestRetention = TimeSpan.FromDays(90);

		public static readonly ActivityRecorder Recorder = new();

		// A day is stored this long after it ends, so matches finishing at midnight have their results
		private static readonly TimeSpan DaySettle = TimeSpan.FromHours(1);

		internal static DateTime Floor(DateTime utc, TimeSpan interval) => new DateTime(utc.Ticks - utc.Ticks % interval.Ticks, DateTimeKind.Utc);

		// Adds the readings to the row of every interval they fall in, all in one transaction
		public static async Task Store(AppDbContext db, IReadOnlyCollection<ActivityRollup> rollups, CancellationToken cancellationToken = default)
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

		public static Task<int> Purge(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime before = utcNow - FinestRetention;
			int finest = (int)Finest.TotalSeconds;
			return db.ActivityRollups.Where(r => r.IntervalSeconds == finest && r.StartedAt < before).ExecuteDeleteAsync(cancellationToken);
		}

		// Stores every finished day since the last stored one, the first run every day since the first match
		public static async Task FillFactionDays(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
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
					FactionStatsStructure stats = await FactionStats.Compute(db, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), game, cancellationToken);
					db.FactionDays.AddRange(Enumerable.Range(0, FactionStatsStructure.numSides).Select(index => new FactionDay
					{
						Game = game, Day = day, Side = FactionStats.FirstSide + index, Matches = stats.matches[index], Wins = stats.wins[index]
					}));
					await db.SaveChangesAsync(cancellationToken);
					db.ChangeTracker.Clear();
				}
			}
		}

		// Averages and peaks per interval, oldest first; an interval the service was down for is left out
		public static async Task<List<ActivityPoint>> ReadActivity(AppDbContext db, string game, DateTime since, TimeSpan interval, CancellationToken cancellationToken = default)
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

		public static Task<List<FactionDay>> ReadFactionDays(AppDbContext db, string game, DateOnly since, CancellationToken cancellationToken = default)
		{
			return db.FactionDays.AsNoTracking().Where(d => d.Game == game && d.Day >= since)
				.OrderBy(d => d.Day).ThenBy(d => d.Side).ToListAsync(cancellationToken);
		}
	}
}
