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

	// The day, the month and the year a moment falls in
	public static IEnumerable<(string Period, DateOnly Start)> Of(DateTime utc)
	{
		yield return (Day, DayStart(utc));
		yield return (Month, MonthStart(utc));
		yield return (Year, YearStart(utc));
	}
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
}
