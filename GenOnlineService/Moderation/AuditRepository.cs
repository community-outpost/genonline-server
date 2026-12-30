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
	// The filters of the staff audit log beyond the single ids: players by name (users only), a time range [From, To)
	public sealed record AuditFilter(IReadOnlyCollection<long>? ActorIDs, IReadOnlyCollection<long>? TargetUserIDs, DateTime? From, DateTime? To);

	// Writes and reads the staff log
	public sealed class AuditRepository
	{
		private static readonly ILogger s_log = AppLog.For("Database.Moderation"); // the category the class had before it became this one

		// Privacy Policy: the staff log is kept for two years
		public const int RetentionYears = 2;

		// The sanction_edit audit rows about a player, oldest first
		public Task<List<AuditLogEntry>> SanctionEditRowsOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.Action == ModerationActions.SanctionEdit && e.Details != null)
				.OrderBy(e => e.CreatedAt).ThenBy(e => e.ID)
				.ToListAsync(cancellationToken);

		// The audit rows an automated rule wrote about a player at the moments
		public Task<List<AuditLogEntry>> AutomationRowsAt(AppDbContext db, long userID, List<DateTime> times, CancellationToken cancellationToken = default) =>
			db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.ActorKind == AuditActorKinds.Automation && times.Contains(e.CreatedAt))
				.ToListAsync(cancellationToken);

		public async Task<List<AuditLogEntry>> GetAuditEvents(AppDbContext db, Int64? actorID, Int64? targetID, string? action, Int64? afterID, int limit, string? targetKind = null, AuditFilter? filter = null)
		{
			IQueryable<AuditLogEntry> query = db.AuditLog.AsNoTracking();
			if (filter?.ActorIDs is IReadOnlyCollection<long> actors)
			{
				query = query.Where(e => e.ActorID != null && actors.Contains(e.ActorID.Value) && e.ActorKind == AuditActorKinds.User);
			}
			if (filter?.TargetUserIDs is IReadOnlyCollection<long> targets)
			{
				query = query.Where(e => e.TargetID != null && targets.Contains(e.TargetID.Value) && e.TargetKind == AuditTargetKinds.User);
			}
			if (filter?.From is DateTime from)
			{
				query = query.Where(e => e.CreatedAt >= from);
			}
			if (filter?.To is DateTime to)
			{
				query = query.Where(e => e.CreatedAt < to);
			}
			if (actorID != null)
			{
				// actor_id names a user; service account and token rows keep other ids in that column
				query = query.Where(e => e.ActorID == actorID && e.ActorKind == AuditActorKinds.User);
			}
			if (targetID != null)
			{
				query = query.Where(e => e.TargetID == targetID);
			}
			if (targetKind != null)
			{
				query = query.Where(e => e.TargetKind == targetKind);
			}
			if (action != null)
			{
				query = query.Where(e => e.Action == action);
			}
			if (afterID != null)
			{
				query = query.Where(e => e.ID < afterID);
			}
			return await query.OrderByDescending(e => e.ID).Take(limit).ToListAsync();
		}

		// Adds one audit row to the caller's unit of work, which the caller saves
		public void AddAuditRow(AppDbContext db, AuditLogEntry entry) => db.AuditLog.Add(entry);

		// Adds one audit row to the caller's unit of work, which the caller saves
		public void AddEntry(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64? target, string? reason, object? details, DateTime now) =>
			db.AuditLog.Add(AuditEntries.Of(actor, action, targetKind, target, reason, details, now));

		// One row per actor and player inside the window, written before the personal data is read, true when a row was written
		public async Task<bool> LogInspection(AppDbContext db, ModerationActor actor, Int64 target, DateTime now, TimeSpan window)
		{
			DateTime since = now - window;
			bool logged = await db.AuditLog.AsNoTracking().AnyAsync(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == target
				&& e.Action == ModerationActions.PlayerInspect && e.ActorKind == actor.Kind && e.ActorID == actor.UserID && e.CreatedAt > since);
			if (logged)
			{
				return false;
			}

			db.AuditLog.Add(AuditEntries.OfUser(actor, ModerationActions.PlayerInspect, target, null, null, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return true;
		}

		// Writes one audit row for a non user target and throws on failure, for actions that must not happen unlogged
		public async Task AddAuditEntry(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64? target, string? reason, object? details = null)
		{
			db.AuditLog.Add(AuditEntries.Of(actor, action, targetKind, target, reason, details, DateTime.UtcNow));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// Same as AddAuditEntry for an action that already happened, a failed write is only reported
		public async Task LogAction(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64 target, string? reason, object? details = null)
		{
			try
			{
				await AddAuditEntry(db, actor, action, targetKind, target, reason, details);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Moderation.LogAction failed for {Action} on {TargetKind} {TargetId}", action, targetKind, target);
			}
		}

		// Every clan and staff group change leaves a row, ids and rank words only
		public Task LogGroupAction(AppDbContext db, ModerationActor actor, string action, Int64 groupID, object? details = null) =>
			LogAction(db, actor, action, AuditTargetKinds.Group, groupID, null, details);

		public Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow.AddYears(-RetentionYears);
			return db.AuditLog.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}
	}
}
