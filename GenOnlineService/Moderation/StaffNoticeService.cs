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

using GenOnlineService.Contracts;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// A staff member's own notices
	public sealed class StaffNoticeService(IDbContextFactory<AppDbContext> dbFactory, StaffNoticeRepository notices, DisplayNameRepository nameRows)
	{
		public async Task<StaffNoticesResponse> ListAsync(long me, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<StaffNotice> rows = await notices.Recent(db, me, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.SelectMany(n => new[] { n.PlayerID, n.ActorID ?? 0 }).Where(id => id > 0).ToHashSet());
			return new StaffNoticesResponse
			{
				Unseen = rows.Count(n => n.SeenAt == null),
				Notices = rows.Select(n => new StaffNoticeView
				{
					Id = n.ID,
					Kind = n.Kind,
					Player = RealtimeMembers.StaffOf(n.PlayerID, names),
					CaseId = n.CaseID,
					Actor = n.ActorID is long actor ? RealtimeMembers.StaffOf(actor, names) : null,
					Note = n.Note,
					CreatedAt = DateTime.SpecifyKind(n.CreatedAt, DateTimeKind.Utc),
					Seen = n.SeenAt != null
				}).ToArray()
			};
		}

		public async Task MarkSeenAsync(long me, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			await notices.MarkSeen(db, me, DateTime.UtcNow, cancellationToken);
		}
	}
}
