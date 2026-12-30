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
	// The staff notes about players; each change is saved together with its staff log row
	public sealed class PlayerNoteRepository
	{
		public Task<List<PlayerNote>> List(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().Where(n => n.UserID == userID && n.DeletedAt == null).OrderByDescending(n => n.ID).ToListAsync(cancellationToken);

		public Task<int> Count(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().CountAsync(n => n.UserID == userID && n.DeletedAt == null, cancellationToken);

		public Task<PlayerNote?> Get(AppDbContext db, long userID, long noteID, CancellationToken cancellationToken = default) =>
			db.PlayerNotes.AsNoTracking().FirstOrDefaultAsync(n => n.ID == noteID && n.UserID == userID && n.DeletedAt == null, cancellationToken);

		// The note and its audit row are saved together, so no note exists without its audit row
		public async Task<PlayerNote> Add(AppDbContext db, Database.ModerationActor actor, long userID, long authorID, string text, DateTime now)
		{
			PlayerNote note = new() { UserID = userID, AuthorID = authorID, Text = text, CreatedAt = now };
			await using var transaction = await db.Database.BeginTransactionAsync();
			db.PlayerNotes.Add(note);
			await db.SaveChangesAsync();
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.PlayerNoteAdd, AuditTargetKinds.User, userID, null, new { note_id = note.ID }, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return note;
		}

		// False when the note was removed meanwhile
		public async Task<bool> Remove(AppDbContext db, Database.ModerationActor actor, long userID, long noteID, long removerID, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			int removed = await db.PlayerNotes.Where(n => n.ID == noteID && n.UserID == userID && n.DeletedAt == null)
				.ExecuteUpdateAsync(set => set.SetProperty(n => n.DeletedAt, now).SetProperty(n => n.DeletedByID, removerID));
			if (removed == 0)
			{
				return false;
			}
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.PlayerNoteDelete, AuditTargetKinds.User, userID, null, new { note_id = noteID }, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return true;
		}
	}
}
