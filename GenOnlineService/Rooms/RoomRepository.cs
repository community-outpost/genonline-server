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

using GenOnlineService.Catalog;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rooms
{
	// Every query of chat_rooms by the rooms module
	public sealed class RoomRepository
	{
		public Task<bool> AnyAsync(AppDbContext db) => db.ChatRooms.AnyAsync();

		public Task<bool> ExistsAsync(AppDbContext db, long roomID) => db.ChatRooms.AnyAsync(r => r.ID == roomID);

		public Task<bool> HasEnabledChildrenAsync(AppDbContext db, int roomID) => db.ChatRooms.AnyAsync(r => r.ParentID == roomID && r.Enabled);

		public Task<List<ChatRoomRow>> AllAsync(AppDbContext db) => db.ChatRooms.AsNoTracking().ToListAsync();

		public Task<List<ChatRoomRow>> InOrderAsync(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.ChatRooms.AsNoTracking().OrderBy(r => r.ParentID).ThenBy(r => r.Position).ToListAsync(cancellationToken);

		public Task<List<ChatRoomRow>> AllForUpdateAsync(AppDbContext db) => db.ChatRooms.AsTracking().ToListAsync();

		public Task<ChatRoomRow?> ForUpdateAsync(AppDbContext db, int roomID) => db.ChatRooms.AsTracking().FirstOrDefaultAsync(r => r.ID == roomID);

		// Writes the changes into the tracked rows and saves; the slow mode and the lock stay as they are
		public Task ApplyAsync(AppDbContext db, IReadOnlyList<ChatRoomRow> tracked, IReadOnlyList<(ChatRoomRow? Before, ChatRoomRow After)> changes)
		{
			foreach ((ChatRoomRow? was, ChatRoomRow now) in changes)
			{
				if (was == null)
				{
					db.ChatRooms.Add(now);
				}
				else
				{
					ChatRoomRow row = tracked.First(r => r.ID == now.ID);
					row.Name = now.Name;
					row.IsDefault = now.IsDefault;
					row.Position = now.Position;
					row.Enabled = now.Enabled;
					row.ShowAllMatches = now.ShowAllMatches;
					row.Game = now.Game;
				}
			}
			return db.SaveChangesAsync();
		}

		public async Task SeedAsync(AppDbContext db, IReadOnlyList<ChatRoomRow> rows)
		{
			db.ChatRooms.AddRange(rows);
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another copy seeded at the same moment
				db.ChangeTracker.Clear();
			}
		}
	}
}
