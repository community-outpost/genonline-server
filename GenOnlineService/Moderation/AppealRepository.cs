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
	// The appeals of players against their sanctions; which sanction may be appealed is Database.Appeals.CanAppeal
	public sealed class AppealRepository
	{
		public Task<int> OpenCountOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Appeals.AsNoTracking().CountAsync(a => a.UserID == userID && a.Status == AppealStatuses.Open, cancellationToken);

		public async Task<Appeal?> Get(AppDbContext db, Int64 appealID, CancellationToken cancellationToken = default)
		{
			return await db.Appeals.AsNoTracking().FirstOrDefaultAsync(a => a.ID == appealID, cancellationToken);
		}

		public async Task<Dictionary<Int64, Appeal>> ForSanctions(AppDbContext db, IReadOnlyCollection<Int64> sanctionIDs, CancellationToken cancellationToken = default)
		{
			return await db.Appeals.AsNoTracking().Where(a => sanctionIDs.Contains(a.SanctionID)).ToDictionaryAsync(a => a.SanctionID, cancellationToken);
		}

		public async Task<List<Appeal>> Queue(AppDbContext db, string? status, int skip, int take, CancellationToken cancellationToken = default)
		{
			IQueryable<Appeal> query = db.Appeals.AsNoTracking();
			if (status != null)
			{
				query = query.Where(a => a.Status == status);
			}
			return await query.OrderBy(a => a.CreatedAt).ThenBy(a => a.ID).Skip(skip).Take(take).ToListAsync(cancellationToken);
		}

		public Task<int> Count(AppDbContext db, string? status, CancellationToken cancellationToken = default) =>
			db.Appeals.AsNoTracking().Where(a => status == null || a.Status == status).CountAsync(cancellationToken);

		public async Task<(AppealOutcome Outcome, Appeal? Appeal)> Open(AppDbContext db, Int64 userID, Int64 sanctionID, string text, DateTime now, CancellationToken cancellationToken = default)
		{
			Sanction? sanction = await db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID && s.UserID == userID, cancellationToken);
			if (sanction == null)
			{
				return (AppealOutcome.SanctionNotFound, null);
			}
			if (!Database.Appeals.CanAppeal(sanction, now))
			{
				return (AppealOutcome.NotAppealable, null);
			}

			Appeal appeal = new Appeal { SanctionID = sanctionID, UserID = userID, Text = text, CreatedAt = now };
			Database.ModerationActor actor = new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = userID, Name = $"user:{userID}", Source = ModerationSources.Api };
			db.Appeals.Add(appeal);
			db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.AppealOpen, AuditTargetKinds.User, userID, null, new { sanction_id = sanctionID }, now));
			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			catch (DbUpdateException)
			{
				// the unique index on sanction_id: a second appeal, also a concurrent one
				db.ChangeTracker.Clear();
				if (await db.Appeals.AsNoTracking().AnyAsync(a => a.SanctionID == sanctionID, cancellationToken))
				{
					return (AppealOutcome.AlreadyAppealed, null);
				}
				throw;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return (AppealOutcome.Done, appeal);
		}

		// Claimed with one conditional update, so two reviewers never both decide it.
		public async Task<AppealOutcome> Decide(AppDbContext db, Int64 appealID, string status, string reason, DateTime? expiresAt, Database.ModerationActor actor, DateTime now, CancellationToken cancellationToken = default)
		{
			Appeal? appeal = await db.Appeals.AsNoTracking().FirstOrDefaultAsync(a => a.ID == appealID, cancellationToken);
			if (appeal == null)
			{
				return AppealOutcome.AppealNotFound;
			}
			Sanction? sanction = await db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == appeal.SanctionID, cancellationToken);
			if (sanction == null)
			{
				return AppealOutcome.SanctionNotFound;
			}

			// The end changes on the tracked row now and is saved only with a successful claim, an ended sanction keeps its end
			bool active = Database.SanctionRules.IsActive(sanction, now);
			if (status == AppealStatuses.Shortened
				&& (expiresAt == null || (sanction.ExpiresAt != null && expiresAt >= sanction.ExpiresAt) || !(active ? Database.SanctionRules.TrySetExpiry(sanction, expiresAt, now) : expiresAt > now)))
			{
				db.ChangeTracker.Clear();
				return AppealOutcome.InvalidExpiry;
			}

			int claimed = await db.Appeals
				.Where(a => a.ID == appealID && a.Status == AppealStatuses.Open)
				.ExecuteUpdateAsync(s => s
					.SetProperty(a => a.Status, status)
					.SetProperty(a => a.DecidedAt, now)
					.SetProperty(a => a.DecidedByID, actor.UserID)
					.SetProperty(a => a.DecisionReason, reason), cancellationToken);
			if (claimed == 0)
			{
				db.ChangeTracker.Clear();
				return AppealOutcome.AlreadyDecided;
			}

			if (status == AppealStatuses.Lifted && active)
			{
				Database.SanctionRules.Lift(sanction, reason, actor, now);
			}

			db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.AppealDecide, AuditTargetKinds.User, appeal.UserID, reason,
				new { appeal_id = appealID, sanction_id = sanction.ID, type = sanction.Type, decision = status, expires_at = status == AppealStatuses.Shortened ? expiresAt : null }, now));
			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return AppealOutcome.Done;
		}
	}
}
