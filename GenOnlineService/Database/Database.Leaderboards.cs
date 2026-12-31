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

public static class LeaderboardPeriods
{
	public const string Day = "day";
	public const string Month = "month";
	public const string Year = "year";

	public static DateOnly DayStart(DateTime utc) => DateOnly.FromDateTime(utc);
	public static DateOnly MonthStart(DateTime utc) => new DateOnly(utc.Year, utc.Month, 1);
	public static DateOnly YearStart(DateTime utc) => new DateOnly(utc.Year, 1, 1);
}

// period_start is the first day of that day, month or year
public class LeaderboardEntry
{
	public string Game { get; set; } = ClientGames.ZeroHour;
	public string Period { get; set; } = LeaderboardPeriods.Day;
	public DateOnly PeriodStart { get; set; }
	public long UserId { get; set; }
	public int Points { get; set; }
	public int Wins { get; set; }
	public int Losses { get; set; }
}

public class LeaderboardEntryConfiguration : IEntityTypeConfiguration<LeaderboardEntry>
{
	public void Configure(EntityTypeBuilder<LeaderboardEntry> builder)
	{
		builder.ToTable("leaderboard_entries");

		builder.HasKey(x => new { x.Game, x.Period, x.PeriodStart, x.UserId });
		builder.HasIndex(x => x.UserId).HasDatabaseName("ix_leaderboard_entries_user_id");

		// The default keeps the inserts of a release without games working while both run
		builder.Property(x => x.Game).HasColumnName("game").HasMaxLength(16).HasDefaultValue(ClientGames.ZeroHour);
		builder.Property(x => x.Period).HasColumnName("period").HasMaxLength(8);
		builder.Property(x => x.PeriodStart).HasColumnName("period_start");
		builder.Property(x => x.UserId).HasColumnName("user_id");
		builder.Property(x => x.Points).HasColumnName("points");
		builder.Property(x => x.Wins).HasColumnName("wins");
		builder.Property(x => x.Losses).HasColumnName("losses");
	}
}

namespace Database
{
	public readonly record struct PeriodRankedPlayer(long UserID, string Name, int NameTag, int Points, int Wins, int Losses);

	public static class Leaderboards
	{
		private static readonly ILogger s_log = AppLog.For(typeof(Leaderboards));

		public struct LeaderboardPoints
		{
			public int daily;
			public int daily_matches;
			public int monthly;
			public int monthly_matches;
			public int yearly;
			public int yearly_matches;
		}

		public static async Task CreateUserEntriesIfNotExists(AppDbContext db, string game, long playerId)
		{
			try
			{
				DateTime now = DateTime.UtcNow;
				int basePoints = EloConfig.BaseRating;

				// One idempotent insert per period, so an existing row in one period cannot stop the others
				foreach ((string period, DateOnly start) in Periods(now))
				{
					await db.Database.ExecuteSqlInterpolatedAsync($@"
							INSERT INTO leaderboard_entries (game, period, period_start, user_id, points, wins, losses)
							VALUES ({game}, {period}, {start}, {playerId}, {basePoints}, 0, 0)
							ON CONFLICT (game, period, period_start, user_id) DO NOTHING");
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "CreateUserEntriesIfNotExists failed");
			}
		}

		public static IEnumerable<(string Period, DateOnly Start)> Periods(DateTime utc)
		{
			yield return (LeaderboardPeriods.Day, LeaderboardPeriods.DayStart(utc));
			yield return (LeaderboardPeriods.Month, LeaderboardPeriods.MonthStart(utc));
			yield return (LeaderboardPeriods.Year, LeaderboardPeriods.YearStart(utc));
		}

		// Visible users with at least one match in that period, most points first, ties by user id
		public static async Task<(int Total, List<PeriodRankedPlayer> Page)> GetRankedPeriod(AppDbContext db, string game, string period, DateOnly start, int skip, int take)
		{
			var ranked =
				from entry in db.LeaderboardEntries.AsNoTracking()
				join user in PublicPlayers.Visible(db) on entry.UserId equals user.ID
				where entry.Game == game && entry.Period == period && entry.PeriodStart == start && entry.Wins + entry.Losses > 0
				select new { entry.UserId, user.Username, user.NameTag, entry.Points, entry.Wins, entry.Losses };

			int total = await ranked.CountAsync();
			List<PeriodRankedPlayer> page = await ranked
				.OrderByDescending(r => r.Points)
				.ThenBy(r => r.UserId)
				.Skip(skip)
				.Take(take)
				.Select(r => new PeriodRankedPlayer(r.UserId, r.Username, r.NameTag, r.Points, r.Wins, r.Losses))
				.ToListAsync();
			return (total, page);
		}

		// A failed read throws, because empty points in its place would overwrite the stored ones
		public static async ValueTask<Dictionary<long, LeaderboardPoints>> GetBulkLeaderboardData(AppDbContext db, string game, List<long> playerIDs, DateTime matchTimeUtc)
		{
			var results = new Dictionary<long, LeaderboardPoints>();

			if (playerIDs == null || playerIDs.Count == 0)
				return results;

			foreach (var id in playerIDs)
				results[id] = new LeaderboardPoints();

			DateOnly day = LeaderboardPeriods.DayStart(matchTimeUtc);
			DateOnly month = LeaderboardPeriods.MonthStart(matchTimeUtc);
			DateOnly year = LeaderboardPeriods.YearStart(matchTimeUtc);

			var rows = await db.LeaderboardEntries.AsNoTracking()
				.Where(x => x.Game == game && playerIDs.Contains(x.UserId) &&
					((x.Period == LeaderboardPeriods.Day && x.PeriodStart == day) ||
					 (x.Period == LeaderboardPeriods.Month && x.PeriodStart == month) ||
					 (x.Period == LeaderboardPeriods.Year && x.PeriodStart == year)))
				.ToListAsync();

			foreach (var row in rows)
			{
				var entry = results[row.UserId];
				int matches = row.Wins + row.Losses;

				switch (row.Period)
				{
					case LeaderboardPeriods.Day:
						entry.daily = row.Points;
						entry.daily_matches = matches;
						break;
					case LeaderboardPeriods.Month:
						entry.monthly = row.Points;
						entry.monthly_matches = matches;
						break;
					case LeaderboardPeriods.Year:
						entry.yearly = row.Points;
						entry.yearly_matches = matches;
						break;
				}

				results[row.UserId] = entry;
			}

			return results;
		}

		// The new points of a player in one period, and the match added to its wins or losses
		public static Task<int> AddResult(AppDbContext db, string game, long userId, string period, DateOnly start, int points, int wins, int losses) =>
			db.LeaderboardEntries
				.Where(x => x.Game == game && x.UserId == userId && x.Period == period && x.PeriodStart == start)
				.ExecuteUpdateAsync(s => s
					.SetProperty(x => x.Points, points)
					.SetProperty(x => x.Wins, x => x.Wins + wins)
					.SetProperty(x => x.Losses, x => x.Losses + losses));
	}
}
