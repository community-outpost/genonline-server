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

using Database;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	public sealed class ConnectionReportRepository(AuditRepository audit)
	{
		// created_at stays from the first report
		public async Task Upsert(AppDbContext db, ConnectionReport report, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(DateTime.UtcNow);

			for (int attempt = 0; attempt < 2; attempt++)
			{
				int updated = await db.ConnectionReports
					.Where(r => r.ReporterID == report.ReporterID && r.LobbyID == report.LobbyID && r.TargetUserID == report.TargetUserID && r.Attempt == report.Attempt)
					.ExecuteUpdateAsync(s => s
						.SetProperty(r => r.Outcome, report.Outcome)
						.SetProperty(r => r.Transport, report.Transport)
						.SetProperty(r => r.IpVersion, report.IpVersion)
						.SetProperty(r => r.Events, report.Events)
						.SetProperty(r => r.UpdatedAt, now), cancellationToken);

				if (updated > 0)
				{
					return;
				}

				db.ConnectionReports.Add(new ConnectionReport
				{
					ReporterID = report.ReporterID,
					LobbyID = report.LobbyID,
					TargetUserID = report.TargetUserID,
					Attempt = report.Attempt,
					Outcome = report.Outcome,
					Transport = report.Transport,
					IpVersion = report.IpVersion,
					Events = report.Events,
					CreatedAt = now,
					UpdatedAt = now
				});

				try
				{
					await db.SaveChangesAsync(cancellationToken);
					return;
				}
				catch (DbUpdateException ex) when (attempt == 0 && DbHelpers.IsUniqueViolation(ex))
				{
					// Another request created the row first, the update path runs again
				}
				finally
				{
					db.ChangeTracker.Clear();
				}
			}
		}

		public async Task<List<ConnectionReport>> GetByPlayer(AppDbContext db, long userId, int limit = ConnectionReports.ListLimit, CancellationToken cancellationToken = default)
		{
			return await db.ConnectionReports.AsNoTracking()
				.Where(r => r.ReporterID == userId || r.TargetUserID == userId)
				.OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.ID)
				.Take(limit)
				.ToListAsync(cancellationToken);
		}

		public async Task<(List<ConnectionReport> Rows, int Total)> PageByPlayer(AppDbContext db, long userId, int skip, int take, CancellationToken cancellationToken = default)
		{
			IQueryable<ConnectionReport> rows = db.ConnectionReports.AsNoTracking().Where(r => r.ReporterID == userId || r.TargetUserID == userId);
			int total = await rows.CountAsync(cancellationToken);
			List<ConnectionReport> page = await rows.OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.ID).Skip(skip).Take(take).ToListAsync(cancellationToken);
			return (page, total);
		}

		public async Task<List<ConnectionReport>> GetByLobby(AppDbContext db, long lobbyId, int limit = ConnectionReports.ListLimit, CancellationToken cancellationToken = default)
		{
			return await db.ConnectionReports.AsNoTracking()
				.Where(r => r.LobbyID == lobbyId)
				.OrderBy(r => r.ID)
				.Take(limit)
				.ToListAsync(cancellationToken);
		}

		// written before the reports are read; true when a row was written
		public async Task<bool> LogLookup(AppDbContext db, ModerationActor actor, string targetKind, long target, string by, DateTime now, TimeSpan window)
		{
			DateTime since = now - window;
			bool logged = await db.AuditLog.AsNoTracking().AnyAsync(e => e.TargetKind == targetKind && e.TargetID == target
				&& e.Action == ModerationActions.ConnectionLookup && e.ActorKind == actor.Kind && e.ActorID == actor.UserID && e.CreatedAt > since);
			if (logged)
			{
				return false;
			}

			await audit.AddAuditEntry(db, actor, ModerationActions.ConnectionLookup, targetKind, target, null, new { by });
			return true;
		}

		public async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - ConnectionReports.Retention;
			return await db.ConnectionReports.Where(r => r.UpdatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		public async Task<int> DeleteUserData(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			return await db.ConnectionReports.Where(r => r.ReporterID == userId || r.TargetUserID == userId).ExecuteDeleteAsync(cancellationToken);
		}

		// PostgreSQL stores microseconds, so the stored row matches what a later read returns
		private static DateTime TruncateToMicroseconds(DateTime value)
		{
			return new DateTime(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);
		}
	}
}
