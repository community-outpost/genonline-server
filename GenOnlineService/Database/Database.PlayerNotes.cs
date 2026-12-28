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
	}
}
