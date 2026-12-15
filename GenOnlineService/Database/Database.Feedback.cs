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
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public static class FeedbackCategories
{
	public const string Bug = "bug";
	public const string Balance = "balance";
	public const string Feature = "feature";
	public const string Feedback = "feedback";

	public static readonly string[] All = { Bug, Balance, Feature, Feedback };
}

public static class FeedbackFactions
{
	public const string Usa = "usa";
	public const string China = "china";
	public const string Gla = "gla";
	public const string None = "none";

	public static readonly string[] All = { Usa, China, Gla, None };
}

// A report a player sent from the feedback screen of the game, with what the client knew about its build and match
public class FeedbackReport
{
	public Int64 ID { get; set; }
	public Int64 ReporterID { get; set; }
	public string Category { get; set; } = String.Empty;
	public string Faction { get; set; } = String.Empty;
	public string Description { get; set; } = String.Empty;

	public string ClientVersion { get; set; } = String.Empty;
	public string Game { get; set; } = String.Empty;

	// The checksums of the executable and the INI data, which tell apart the builds and the balance patch a player has
	public Int64 ExeCrc { get; set; }
	public Int64 IniCrc { get; set; }

	// Set when the report was sent in or after a match
	public Int64? MatchID { get; set; }
	public string? Map { get; set; }
	public string? Army { get; set; }

	// The logic frame of the match when the player opened the screen, 60 a second
	public Int64? Frame { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class FeedbackReportConfiguration : IEntityTypeConfiguration<FeedbackReport>
{
	public void Configure(EntityTypeBuilder<FeedbackReport> builder)
	{
		builder.ToTable("feedback_reports");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.ReporterID).HasDatabaseName("ix_feedback_reports_reporter_id");
		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_feedback_reports_created_at");
		builder.HasIndex(e => new { e.Category, e.CreatedAt }).HasDatabaseName("ix_feedback_reports_category_created_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.ReporterID).HasColumnName("reporter_id");
		builder.Property(e => e.Category).HasColumnName("category").HasMaxLength(16);
		builder.Property(e => e.Faction).HasColumnName("faction").HasMaxLength(16);
		builder.Property(e => e.Description).HasColumnName("description").HasMaxLength(global::Database.Feedback.MaximumDescriptionLength);
		builder.Property(e => e.ClientVersion).HasColumnName("client_version").HasMaxLength(64);
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(e => e.ExeCrc).HasColumnName("exe_crc");
		builder.Property(e => e.IniCrc).HasColumnName("ini_crc");
		builder.Property(e => e.MatchID).HasColumnName("match_id");
		builder.Property(e => e.Map).HasColumnName("map").HasMaxLength(128);
		builder.Property(e => e.Army).HasColumnName("army").HasMaxLength(64);
		builder.Property(e => e.Frame).HasColumnName("frame");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

namespace Database
{
	public static class Feedback
	{
		public const int MaximumDescriptionLength = 2000;

		// Long enough to follow a report across a few releases
		public static readonly TimeSpan Retention = TimeSpan.FromDays(365);

		public static async Task<long> Add(AppDbContext db, FeedbackReport report, CancellationToken cancellationToken = default)
		{
			report.CreatedAt = new DateTime(DateTime.UtcNow.Ticks - (DateTime.UtcNow.Ticks % 10), DateTimeKind.Utc);
			db.FeedbackReports.Add(report);
			try
			{
				await db.SaveChangesAsync(cancellationToken);
				return report.ID;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public static async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - Retention;
			return await db.FeedbackReports.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		public static async Task<int> DeleteUserData(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			return await db.FeedbackReports.Where(e => e.ReporterID == userId).ExecuteDeleteAsync(cancellationToken);
		}
	}
}
