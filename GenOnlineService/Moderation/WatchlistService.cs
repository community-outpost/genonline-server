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
using GenOnlineService.Identity;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The players staff keep an eye on; the caller has checked the permission
	public sealed class WatchlistService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, PlayerWatchRepository watches, UserRepository users, DisplayNameRepository nameRows)
	{
		public const int FeedPage = 50;

		private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

		public async Task<WatchlistResponse> ListAsync(CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<PlayerWatch> rows = await watches.List(db, cancellationToken);
			long[] ids = rows.Select(w => w.UserID).ToArray();
			Dictionary<long, DateTime?> seen = await users.LastSignInOf(db, ids, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.SelectMany(w => new[] { w.UserID, w.AddedByID }).ToHashSet());
			return new WatchlistResponse
			{
				Players = rows.Select(w => new WatchView
				{
					Player = RealtimeMembers.StaffOf(w.UserID, names),
					AddedBy = RealtimeMembers.StaffOf(w.AddedByID, names),
					Reason = w.Reason,
					CreatedAt = Utc(w.CreatedAt),
					LastSignInAt = seen.GetValueOrDefault(w.UserID) is DateTime last ? Utc(last) : null
				}).ToArray()
			};
		}

		// shortcut: the page cursor is a time, so events sharing the exact time of the last row on a page can be skipped; add the id to the cursor if that is ever seen
		// With signIns each player whose sign-ins are shown gets an inspection audit row, as on the player page
		public async Task<WatchFeedResponse> FeedAsync(Database.ModerationActor actor, DateTime before, bool signIns, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<Database.WatchFeedRow> rows = await watches.Feed(db, before, FeedPage, signIns, cancellationToken);
			foreach (long inspected in rows.Where(r => r.Kind == Database.WatchFeedKinds.SignIn).Select(r => r.UserID).Distinct())
			{
				await audit.LogInspection(db, actor, inspected, DateTime.UtcNow, StaffPlayerActions.InspectionAuditWindow);
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.Select(r => r.UserID).ToHashSet());
			return new WatchFeedResponse
			{
				Items = rows.Select(r => new WatchFeedItem
				{
					Kind = r.Kind,
					Id = r.ID,
					At = Utc(r.At),
					Player = RealtimeMembers.StaffOf(r.UserID, names),
					Category = r.Report?.Category,
					Reason = r.Report?.Reason ?? r.Sanction?.Reason,
					Type = r.Sanction?.Type,
					ExpiresAt = r.Sanction?.ExpiresAt is DateTime end ? Utc(end) : null,
					Result = r.SignIn?.Kind == SessionEventKinds.Denied ? SessionEventKinds.Denied : r.SignIn?.Result,
					Client = r.SignIn?.Client,
					Country = r.SignIn?.Country
				}).ToArray()
			};
		}

		// Null when the player is not watched
		public async Task<WatchView?> GetAsync(long userID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			PlayerWatch? watch = await watches.Get(db, userID, cancellationToken);
			if (watch == null)
			{
				return null;
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new HashSet<long> { watch.UserID, watch.AddedByID });
			return new WatchView
			{
				Player = RealtimeMembers.StaffOf(watch.UserID, names), AddedBy = RealtimeMembers.StaffOf(watch.AddedByID, names), Reason = watch.Reason, CreatedAt = Utc(watch.CreatedAt)
			};
		}

		// reason is the checked reason of WatchlistActions.Validate; false when there is no such player
		public async Task<bool> WatchAsync(Database.ModerationActor actor, long userID, long me, string reason, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await users.Exists(db, userID))
			{
				return false;
			}
			await watches.Watch(db, actor, userID, me, reason, DateTime.UtcNow);
			return true;
		}

		// False when the player was not watched
		public async Task<bool> UnwatchAsync(Database.ModerationActor actor, long userID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await watches.Unwatch(db, actor, userID, DateTime.UtcNow);
		}
	}
}
