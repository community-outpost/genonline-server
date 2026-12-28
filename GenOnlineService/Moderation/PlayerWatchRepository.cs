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
	// The watched players and what happened to them since each watch began
	public sealed class PlayerWatchRepository
	{
		public Task<List<PlayerWatch>> List(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.PlayerWatches.AsNoTracking().OrderByDescending(w => w.CreatedAt).ToListAsync(cancellationToken);

		public Task<PlayerWatch?> Get(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerWatches.AsNoTracking().FirstOrDefaultAsync(w => w.UserID == userID, cancellationToken);

		// Watching again replaces the reason and keeps the start, so the feed does not lose what came before
		public async Task Watch(AppDbContext db, Database.ModerationActor actor, long userID, long staffID, string reason, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			PlayerWatch? watch = await db.PlayerWatches.AsTracking().FirstOrDefaultAsync(w => w.UserID == userID);
			if (watch == null)
			{
				db.PlayerWatches.Add(new PlayerWatch { UserID = userID, AddedByID = staffID, Reason = reason, CreatedAt = now });
			}
			else
			{
				watch.Reason = reason;
			}
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.PlayerWatch, AuditTargetKinds.User, userID, reason, null, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
		}

		public async Task<bool> Unwatch(AppDbContext db, Database.ModerationActor actor, long userID, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			if (await db.PlayerWatches.Where(w => w.UserID == userID).ExecuteDeleteAsync() == 0)
			{
				return false;
			}
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.PlayerUnwatch, AuditTargetKinds.User, userID, null, null, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return true;
		}

		// Newest first, older than before, each source joined to the watch so only events since the watch began count.
		// Sign-ins are left out unless signIns is set, because they are inspection data
		public async Task<List<Database.WatchFeedRow>> Feed(AppDbContext db, DateTime before, int limit, bool signIns, CancellationToken cancellationToken = default)
		{
			List<Database.WatchFeedRow> rows = [];
			rows.AddRange((await (from r in db.PlayerReports.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on r.ReportedUserID equals w.UserID
								  where r.CreatedAt >= w.CreatedAt && r.CreatedAt < before
								  orderby r.CreatedAt descending, r.ID descending
								  select r).Take(limit).ToListAsync(cancellationToken))
				.Select(r => new Database.WatchFeedRow(Database.WatchFeedKinds.Report, r.ReportedUserID, r.CreatedAt, r.ID, Report: r)));
			rows.AddRange((await (from s in db.Sanctions.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on s.UserID equals w.UserID
								  where s.CreatedAt >= w.CreatedAt && s.CreatedAt < before
								  orderby s.CreatedAt descending, s.ID descending
								  select s).Take(limit).ToListAsync(cancellationToken))
				.Select(s => new Database.WatchFeedRow(Database.WatchFeedKinds.Sanction, s.UserID, s.CreatedAt, s.ID, Sanction: s)));
			if (!signIns)
			{
				return Merge(rows, limit);
			}
			rows.AddRange((await (from e in db.SessionEvents.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on e.UserID equals w.UserID
								  where (e.Kind == SessionEventKinds.Start || e.Kind == SessionEventKinds.Denied) && e.CreatedAt >= w.CreatedAt && e.CreatedAt < before
								  orderby e.CreatedAt descending, e.ID descending
								  select e).Take(limit).ToListAsync(cancellationToken))
				.Select(e => new Database.WatchFeedRow(Database.WatchFeedKinds.SignIn, e.UserID, e.CreatedAt, e.ID, SignIn: e)));
			return Merge(rows, limit);
		}

		private static List<Database.WatchFeedRow> Merge(List<Database.WatchFeedRow> rows, int limit) =>
			rows.OrderByDescending(r => r.At).ThenBy(r => r.Kind, StringComparer.Ordinal).ThenByDescending(r => r.ID).Take(limit).ToList();
	}
}
