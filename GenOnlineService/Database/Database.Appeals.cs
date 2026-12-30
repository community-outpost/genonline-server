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

public static class AppealStatuses
{
	public const string Open = "open";
	public const string Upheld = "upheld";
	public const string Lifted = "lifted";
	public const string Shortened = "shortened";
}

// One appeal per sanction, final once decided, purged with the sanction (two years after it ended)
public class Appeal
{
	public Int64 ID { get; set; }
	public Int64 SanctionID { get; set; }
	public Int64 UserID { get; set; }

	public string Text { get; set; } = String.Empty;

	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public string Status { get; set; } = AppealStatuses.Open;
	public DateTime? DecidedAt { get; set; }
	public Int64? DecidedByID { get; set; }

	public string? DecisionReason { get; set; }
}

public class AppealConfiguration : IEntityTypeConfiguration<Appeal>
{
	public void Configure(EntityTypeBuilder<Appeal> builder)
	{
		builder.ToTable("appeals");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.SanctionID).IsUnique().HasDatabaseName("ux_appeals_sanction");
		builder.HasIndex(e => new { e.UserID, e.CreatedAt }).HasDatabaseName("ix_appeals_user_created");
		builder.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_appeals_status_created");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.SanctionID).HasColumnName("sanction_id");
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Text).HasColumnName("text").HasMaxLength(Database.Appeals.MaxTextLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
		builder.Property(e => e.DecidedAt).HasColumnName("decided_at");
		builder.Property(e => e.DecidedByID).HasColumnName("decided_by_id");
		builder.Property(e => e.DecisionReason).HasColumnName("decision_reason").HasMaxLength(ModerationManager.MaximumReasonLength);
	}
}

public enum AppealOutcome
{
	Done,
	SanctionNotFound,
	// A kick, a sanction of a sign-in provider, or one that ended more than 30 days ago
	NotAppealable,
	AlreadyAppealed,
	AppealNotFound,
	AlreadyDecided,
	// shorten needs a time in the future that is earlier than the current end
	InvalidExpiry
}

namespace Database
{
	public static class Appeals
	{
		public const int MaxTextLength = 2000;

		// A player may appeal while the sanction is active and for this long after it ended
		public static readonly TimeSpan Window = TimeSpan.FromDays(30);

		private static DateTime? EndedAt(Sanction s, DateTime now)
		{
			DateTime? ended = s.LiftedAt;
			if (s.ExpiresAt is DateTime expires && expires <= now && (ended == null || expires < ended))
			{
				ended = expires;
			}
			return ended;
		}

		public static bool CanAppeal(Sanction s, DateTime now)
		{
			if (s.Type is SanctionTypes.Kick or SanctionTypes.Warn || s.Source != AuthoritySources.Local)
			{
				return false;
			}
			DateTime? ended = EndedAt(s, now);
			return ended == null || now - ended.Value <= Window;
		}

		// shortcut: for the staff counts and the overview, gone when they take the repository by constructor
		private static readonly AppealRepository s_appeals = new();

		public static Task<int> Count(AppDbContext db, string? status, CancellationToken cancellationToken = default) => s_appeals.Count(db, status, cancellationToken);
	}
}
