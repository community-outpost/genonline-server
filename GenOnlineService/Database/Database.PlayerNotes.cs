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

// A lasting staff note about a player. A removed note stays as a row so the audit rows that name it still lead somewhere.
public class PlayerNote
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public Int64 AuthorID { get; set; }
	public string Text { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime? DeletedAt { get; set; }
	public Int64? DeletedByID { get; set; }
}

public class PlayerNoteConfiguration : IEntityTypeConfiguration<PlayerNote>
{
	public void Configure(EntityTypeBuilder<PlayerNote> builder)
	{
		builder.ToTable("player_notes");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.DeletedAt }).HasDatabaseName("ix_player_notes_user");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.AuthorID).HasColumnName("author_id");
		builder.Property(e => e.Text).HasColumnName("text").HasMaxLength(Database.PlayerNotes.TextMaxLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
		builder.Property(e => e.DeletedByID).HasColumnName("deleted_by_id");
	}
}

namespace Database
{
	public static class PlayerNotes
	{
		public const int TextMaxLength = 1000;

		public static Task<List<PlayerNote>> List(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().Where(n => n.UserID == userID && n.DeletedAt == null).OrderByDescending(n => n.ID).ToListAsync(cancellationToken);

		public static Task<int> Count(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().CountAsync(n => n.UserID == userID && n.DeletedAt == null, cancellationToken);

		public static Task<PlayerNote?> Get(AppDbContext db, long userID, long noteID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().FirstOrDefaultAsync(n => n.ID == noteID && n.UserID == userID && n.DeletedAt == null, cancellationToken);

		// The note and its audit row are saved together, so no note exists without its audit row
		public static async Task<PlayerNote> Add(AppDbContext db, ModerationActor actor, long userID, long authorID, string text, DateTime now)
		{
			PlayerNote note = new() { UserID = userID, AuthorID = authorID, Text = text, CreatedAt = now };
			await using var transaction = await db.Database.BeginTransactionAsync();
			db.PlayerNotes.Add(note);
			await db.SaveChangesAsync();
			db.AuditLog.Add(Moderation.Entry(actor, ModerationActions.PlayerNoteAdd, AuditTargetKinds.User, userID, null, new { note_id = note.ID }, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return note;
		}

		// False when the note was removed meanwhile
		public static async Task<bool> Remove(AppDbContext db, ModerationActor actor, long userID, long noteID, long removerID, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			int removed = await db.PlayerNotes.Where(n => n.ID == noteID && n.UserID == userID && n.DeletedAt == null)
				.ExecuteUpdateAsync(set => set.SetProperty(n => n.DeletedAt, now).SetProperty(n => n.DeletedByID, removerID));
			if (removed == 0)
			{
				return false;
			}
			db.AuditLog.Add(Moderation.Entry(actor, ModerationActions.PlayerNoteDelete, AuditTargetKinds.User, userID, null, new { note_id = noteID }, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return true;
		}
	}
}
