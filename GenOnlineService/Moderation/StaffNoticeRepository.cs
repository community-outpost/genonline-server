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
	// The messages to single staff members about case events
	public sealed class StaffNoticeRepository
	{
		// Unseen first, then the newest seen ones up to Shown
		public async Task<List<StaffNotice>> Recent(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			List<StaffNotice> unseen = await db.StaffNotices.AsNoTracking().Where(n => n.UserID == userID && n.SeenAt == null).OrderByDescending(n => n.ID).ToListAsync(cancellationToken);
			List<StaffNotice> seen = await db.StaffNotices.AsNoTracking().Where(n => n.UserID == userID && n.SeenAt != null).OrderByDescending(n => n.ID).Take(Math.Max(0, Database.StaffNotices.Shown - unseen.Count)).ToListAsync(cancellationToken);
			return [.. unseen, .. seen];
		}

		public Task<int> Unseen(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.StaffNotices.AsNoTracking().CountAsync(n => n.UserID == userID && n.SeenAt == null, cancellationToken);

		public Task<int> MarkSeen(AppDbContext db, long userID, DateTime now, CancellationToken cancellationToken = default) =>
			db.StaffNotices.Where(n => n.UserID == userID && n.SeenAt == null).ExecuteUpdateAsync(set => set.SetProperty(n => n.SeenAt, now), cancellationToken);

		public Task<int> Purge(AppDbContext db, DateTime now, CancellationToken cancellationToken = default) =>
			db.StaffNotices.Where(n => n.CreatedAt < now - Database.StaffNotices.Kept).ExecuteDeleteAsync(cancellationToken);
	}
}
