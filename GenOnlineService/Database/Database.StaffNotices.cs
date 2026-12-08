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

public static class StaffNoticeKinds
{
	// another staff member took over a claim of the reader
	public const string ClaimTaken = "claim_taken";
	// a senior handed an escalated case back to the reader, who escalated it
	public const string CaseReturned = "case_returned";
}

// A message to one staff member about a case event they took no part in, shown in the portal until marked seen
public class StaffNotice
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Kind { get; set; } = String.Empty;
	public Int64 PlayerID { get; set; }
	public Int64? CaseID { get; set; }
	public Int64? ActorID { get; set; }
	public string? Note { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime? SeenAt { get; set; }
}

public class StaffNoticeConfiguration : IEntityTypeConfiguration<StaffNotice>
{
	public void Configure(EntityTypeBuilder<StaffNotice> builder)
	{
		builder.ToTable("staff_notices");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.SeenAt }).HasDatabaseName("ix_staff_notices_user");
		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_staff_notices_created_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(32);
		builder.Property(e => e.PlayerID).HasColumnName("player_id");
		builder.Property(e => e.CaseID).HasColumnName("case_id");
		builder.Property(e => e.ActorID).HasColumnName("actor_id");
		builder.Property(e => e.Note).HasColumnName("note").HasMaxLength(GenOnlineService.ModerationManager.MaximumReasonLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.SeenAt).HasColumnName("seen_at");
	}
}

namespace Database
{
	public static class StaffNotices
	{
		public const int Shown = 20;
		public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

		// Unseen first, then the newest seen ones up to Shown
		public static async Task<List<StaffNotice>> Recent(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			List<StaffNotice> unseen = await db.StaffNotices.AsNoTracking().Where(n => n.UserID == userID && n.SeenAt == null).OrderByDescending(n => n.ID).ToListAsync(cancellationToken);
			List<StaffNotice> seen = await db.StaffNotices.AsNoTracking().Where(n => n.UserID == userID && n.SeenAt != null).OrderByDescending(n => n.ID).Take(Math.Max(0, Shown - unseen.Count)).ToListAsync(cancellationToken);
			return [.. unseen, .. seen];
		}

		public static Task<int> Unseen(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.StaffNotices.AsNoTracking().CountAsync(n => n.UserID == userID && n.SeenAt == null, cancellationToken);

		public static Task<int> MarkSeen(AppDbContext db, long userID, DateTime now, CancellationToken cancellationToken = default) =>
			db.StaffNotices.Where(n => n.UserID == userID && n.SeenAt == null).ExecuteUpdateAsync(set => set.SetProperty(n => n.SeenAt, now), cancellationToken);

		public static Task<int> Purge(AppDbContext db, DateTime now, CancellationToken cancellationToken = default) =>
			db.StaffNotices.Where(n => n.CreatedAt < now - Kept).ExecuteDeleteAsync(cancellationToken);
	}
}
