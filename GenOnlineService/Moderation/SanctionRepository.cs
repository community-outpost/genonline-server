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
	// The sanctions, their device and address targets and what goes with a sanction when it is lifted or deleted
	public sealed class SanctionRepository(SanctionEvidenceRepository evidenceRows)
	{
		// Privacy Policy: a sanction is kept until two years after it ended
		public const int RetentionYears = 2;

		// A sanction ended when it was lifted or expired, whichever came first; an active permanent ban never ends. No foreign key
		// refers to a sanction row, but appeals, evidence, held identifier hashes and case decisions carry its id, and audit rows
		// only name it in their details text. DeleteSanctionRecord removes all of those, and this purge removes the appeals only.
		public async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow.AddYears(-RetentionYears);

			await db.Appeals
				.Where(a => db.Sanctions.Any(s => s.ID == a.SanctionID && ((s.LiftedAt != null && s.LiftedAt < cutoff) || (s.ExpiresAt != null && s.ExpiresAt < cutoff))))
				.ExecuteDeleteAsync(cancellationToken);

			return await db.Sanctions
				.Where(s => (s.LiftedAt != null && s.LiftedAt < cutoff) || (s.ExpiresAt != null && s.ExpiresAt < cutoff))
				.ExecuteDeleteAsync(cancellationToken);
		}

		public Task<List<Sanction>> SanctionsOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID).ToListAsync(cancellationToken);

		public Task<List<Sanction>> LiftedOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.LiftedAt != null).ToListAsync(cancellationToken);

		// Null when there is no such sanction
		public Task<string?> TypeOf(AppDbContext db, long sanctionID) => db.Sanctions.AsNoTracking().Where(s => s.ID == sanctionID).Select(s => s.Type).FirstOrDefaultAsync();

		// The player's sanctions given to linked accounts in one step
		public Task<List<Sanction>> GroupedOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.GroupID != null).ToListAsync(cancellationToken);

		public Task<List<Sanction>> OthersInGroups(AppDbContext db, List<Guid?> groups, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => groups.Contains(s.GroupID) && s.UserID != userID).ToListAsync(cancellationToken);

		public Task<Dictionary<long, Sanction>> SanctionsByID(AppDbContext db, IReadOnlyCollection<long?> sanctionIDs, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => sanctionIDs.Contains(s.ID)).ToDictionaryAsync(s => s.ID, cancellationToken);

		public Task<Dictionary<long, Sanction>> SanctionsByID(AppDbContext db, IReadOnlyCollection<long> sanctionIDs, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => sanctionIDs.Contains(s.ID)).ToDictionaryAsync(s => s.ID, cancellationToken);

		// The newest sanctions; the primary key orders by creation without an index on created_at
		public Task<List<Sanction>> Newest(AppDbContext db, int take, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().OrderByDescending(s => s.ID).Take(take).ToListAsync(cancellationToken);

		// the player's sanctions made in the window, oldest first, leaving one out
		public Task<List<Sanction>> SanctionsBetween(AppDbContext db, long userID, DateTime since, DateTime until, long? except, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.CreatedAt >= since && s.CreatedAt <= until && s.ID != except).OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);

		// points a sanction at the report it came from, unless it already points at one
		public Task<int> LinkReport(AppDbContext db, long sanctionID, long reportID, CancellationToken cancellationToken = default) =>
			db.Sanctions.Where(s => s.ID == sanctionID && s.ReportID == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReportID, reportID), cancellationToken);

		public async Task<HashSet<long>> ActiveAmong(AppDbContext db, string type, long[] ids, DateTime now, CancellationToken cancellationToken = default) =>
			(await ActiveSanctions(db, type, now).Where(s => ids.Contains(s.UserID)).Select(s => s.UserID).ToListAsync(cancellationToken)).ToHashSet();

		public static IQueryable<Sanction> ActiveSanctions(AppDbContext db, string type, DateTime now)
		{
			return db.Sanctions.AsNoTracking().Where(s => s.Type == type && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
		}

		public async Task<List<Int64>> GetPlayBannedUserIDs(AppDbContext db)
		{
			return await ActiveSanctions(db, SanctionTypes.Ban, DateTime.UtcNow).Select(s => s.UserID).Distinct().ToListAsync();
		}

		public Task<Sanction?> GetActivePlayBan(AppDbContext db, Int64 userID) => LongestActive(db, SanctionTypes.Ban, userID);

		public Task<Sanction?> GetActiveMute(AppDbContext db, Int64 userID) => LongestActive(db, SanctionTypes.Mute, userID);

		public Task<Sanction?> GetActiveRoomMute(AppDbContext db, Int64 userID, long roomID) =>
			ActiveSanctions(db, SanctionTypes.RoomMute, DateTime.UtcNow)
				.Where(s => s.UserID == userID && s.RoomID == roomID)
				.OrderByDescending(s => s.ExpiresAt)
				.FirstOrDefaultAsync();

		// The one a lift without an id means: the newest running sanction this service gave
		public Task<long?> NewestActive(AppDbContext db, string type, Int64 userID) =>
			ActiveSanctions(db, type, DateTime.UtcNow)
				.Where(s => s.UserID == userID && s.Source == AuthoritySources.Local)
				.OrderByDescending(s => s.ID)
				.Select(s => (long?)s.ID)
				.FirstOrDefaultAsync();

		private async Task<Sanction?> LongestActive(AppDbContext db, string type, Int64 userID)
		{
			return await ActiveSanctions(db, type, DateTime.UtcNow)
				.Where(s => s.UserID == userID)
				.OrderByDescending(s => s.ExpiresAt == null)
				.ThenByDescending(s => s.ExpiresAt)
				.FirstOrDefaultAsync();
		}

		// Targets are unsaved rows without their sanction id, a ban's only
		public async Task<Sanction> AddSanction(AppDbContext db, Int64 userID, string type, string? reason, DateTime? expiresAt, Database.ModerationActor actor, Int16? roomID = null, IReadOnlyList<SanctionTarget>? targets = null)
		{
			DateTime now = DateTime.UtcNow;
			var sanction = new Sanction { UserID = userID, Type = type, Source = AuthoritySources.Local, Reason = String.IsNullOrEmpty(reason) ? null : reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = expiresAt, OffenceID = actor.Offence?.OffenceID, RoomID = roomID, GroupID = actor.Group?.ID };
			targets ??= [];

			db.Sanctions.Add(sanction);
			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, type, userID, reason, targets.Count > 0 ? new
			{
				type,
				expires_at = expiresAt,
				devices = targets.Where(t => t.ValueHmac != null).Select(t => new { kind = t.Kind, key = Database.StaffInspection.KeyOf(t.ValueHmac!) }).ToList(),
				addresses = targets.Where(t => t.Ip != null).Select(t => new { ip = t.Ip, expires_at = t.ExpiresAt }).ToList()
			} : roomID == null ? (object)new { type, expires_at = expiresAt } : new { type, expires_at = expiresAt, room_id = roomID }, now));
			// the targets need the sanction id, so both saves are one change unless the caller already holds a transaction
			await using var transaction = targets.Count > 0 && db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
			try
			{
				await db.SaveChangesAsync();
				if (targets.Count > 0)
				{
					foreach (SanctionTarget target in targets)
					{
						target.SanctionID = sanction.ID;
						target.CreatedAt = now;
					}
					db.SanctionTargets.AddRange(targets);
					await db.SaveChangesAsync();
				}
				if (transaction != null)
				{
					await transaction.CommitAsync();
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return sanction;
		}

		public IQueryable<SanctionTarget> ActiveDeviceTargets(AppDbContext db, DateTime now) =>
			db.SanctionTargets.AsNoTracking().Where(t => t.ValueHmac != null && ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID));

		// The device targets of active bans on these hashes with the owner and end of each ban, by target ID; exceptOwner's bans are left out
		public async Task<List<(SanctionTarget Target, Int64 Owner, DateTime? BanExpiresAt)>> BansOnDevices(AppDbContext db, DateTime now, List<byte[]> hashes, Int64? exceptOwner = null)
		{
			var rows = from t in ActiveDeviceTargets(db, now)
				join s in db.Sanctions on t.SanctionID equals s.ID
				where hashes.Contains(t.ValueHmac!)
				select new { Target = t, s.UserID, s.ExpiresAt };
			if (exceptOwner is Int64 owner)
			{
				rows = rows.Where(r => r.UserID != owner);
			}
			return (await rows.OrderBy(r => r.Target.ID).ToListAsync()).Select(r => (r.Target, r.UserID, r.ExpiresAt)).ToList();
		}

		// The latest end of an address block on this IP that holds back an account made at created, null when none does
		public Task<DateTime?> AddressBlockUntil(AppDbContext db, string ip, Int64 userID, DateTime created, DateTime now) =>
			db.SanctionTargets.AsNoTracking()
				.Where(t => t.Kind == SanctionTargetKinds.Ip && t.Ip == ip && t.ExpiresAt > now && t.CreatedAt <= created
					&& ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID && s.UserID != userID))
				.MaxAsync(t => t.ExpiresAt);

		// The player's own warnings that wait for the player to close them, oldest first
		public Task<List<Sanction>> UnacknowledgedWarnings(AppDbContext db, Int64 userID) =>
			db.Sanctions.AsNoTracking()
				.Where(s => s.UserID == userID && s.Type == SanctionTypes.Warn && s.AcknowledgedAt == null)
				.OrderBy(s => s.CreatedAt).ThenBy(s => s.ID)
				.ToListAsync();

		// Closes the player's own warning, false when the player has no such warning; closing it again changes nothing
		public async Task<bool> AcknowledgeWarning(AppDbContext db, Int64 userID, Int64 sanctionID, DateTime now)
		{
			IQueryable<Sanction> own = db.Sanctions.Where(s => s.ID == sanctionID && s.UserID == userID && s.Type == SanctionTypes.Warn);
			return await own.Where(s => s.AcknowledgedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.AcknowledgedAt, now)) > 0 || await own.AnyAsync();
		}

		// Of these sanctions, the ones that target a device
		public async Task<HashSet<long>> WithDeviceTargets(AppDbContext db, List<long> ids) =>
			(await db.SanctionTargets.Where(t => ids.Contains(t.SanctionID) && t.ValueHmac != null).Select(t => t.SanctionID).Distinct().ToListAsync()).ToHashSet();

		// Of these sanctions, the ones with an address block that has not ended
		public async Task<HashSet<long>> WithAddressBlocks(AppDbContext db, List<long> ids, DateTime now) =>
			(await db.SanctionTargets.Where(t => ids.Contains(t.SanctionID) && t.Ip != null && t.ExpiresAt > now).Select(t => t.SanctionID).Distinct().ToListAsync()).ToHashSet();

		public Task<bool> IsBan(AppDbContext db, Int64 sanctionID) => db.Sanctions.AnyAsync(s => s.ID == sanctionID && s.Type == SanctionTypes.Ban);

		public Task<Sanction?> GetBan(AppDbContext db, Int64 sanctionID) => db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID && s.Type == SanctionTypes.Ban);

		// Tracked, for an edit the caller saves
		public Task<Sanction?> GetTracked(AppDbContext db, Int64 sanctionID) => db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);

		public Task<List<SanctionTarget>> TargetsOf(AppDbContext db, Int64 sanctionID) => db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == sanctionID).OrderBy(t => t.ID).ToListAsync();

		public Task<List<SanctionTarget>> DeviceTargetsOf(AppDbContext db, Int64 sanctionID) => db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == sanctionID && t.ValueHmac != null).ToListAsync();

		public Task<SanctionTarget?> GetTarget(AppDbContext db, Int64 sanctionID, Int64 targetID) => db.SanctionTargets.AsNoTracking().FirstOrDefaultAsync(t => t.ID == targetID && t.SanctionID == sanctionID);

		// The number deleted, lower when a concurrent removal got there first
		public Task<int> DeleteTargets(AppDbContext db, List<Int64> targetIDs) => db.SanctionTargets.Where(t => targetIDs.Contains(t.ID)).ExecuteDeleteAsync();

		// Targets of a ban that ended, and address targets past their own end
		public Task<int> PurgeEndedTargets(AppDbContext db, DateTime now, CancellationToken cancellationToken = default) =>
			db.SanctionTargets.Where(t => (t.ExpiresAt != null && t.ExpiresAt <= now) || !ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID))
				.ExecuteDeleteAsync(cancellationToken);

		// Lifted sanctions stay in the table as history, the count is how many were active
		public async Task<int> LiftActiveSanctions(AppDbContext db, Int64 userID, string type, string reason, Database.ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;

			// every context defaults to no tracking, so the rows must be tracked for the lift to be saved
			List<Sanction> active = await db.Sanctions
				.AsTracking()
				.Where(s => s.UserID == userID && s.Type == type && s.Source == AuthoritySources.Local && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
				.ToListAsync();

			if (active.Count == 0)
			{
				return 0;
			}

			foreach (Sanction sanction in active)
			{
				Database.SanctionRules.Lift(sanction, reason, actor, now);
			}

			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, LiftAction(type), userID, reason, new { type, lifted = active.Count }, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return active.Count;
		}

		private static string LiftAction(string type) => type switch
		{
			SanctionTypes.Mute => ModerationActions.Unmute,
			SanctionTypes.RoomMute => ModerationActions.RoomUnmute,
			_ => ModerationActions.Unban
		};

		// Stores a kick with its audit row before it is applied, a failed write throws so the kick is never applied
		public Task<Sanction> AddKick(AppDbContext db, Int64 userID, string reason, Database.ModerationActor actor) => AddEnded(db, userID, SanctionTypes.Kick, ModerationActions.Kick, reason, actor);

		public Task<Sanction> AddWarning(AppDbContext db, Int64 userID, string reason, Database.ModerationActor actor) => AddEnded(db, userID, SanctionTypes.Warn, ModerationActions.Warn, reason, actor);

		// A sanction that ends as it starts, so it never restricts the player
		private async Task<Sanction> AddEnded(AppDbContext db, Int64 userID, string type, string action, string reason, Database.ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			var sanction = new Sanction { UserID = userID, Type = type, Source = AuthoritySources.Local, Reason = String.IsNullOrEmpty(reason) ? null : reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = now, OffenceID = actor.Offence?.OffenceID, GroupID = actor.Group?.ID };
			try
			{
				db.Sanctions.Add(sanction);
				db.AuditLog.Add(Database.AuditEntries.OfUser(actor, action, userID, reason, null, now));
				await db.SaveChangesAsync();
				return sanction;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public async Task<Sanction?> GetSanction(AppDbContext db, Int64 sanctionID)
		{
			return await db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
		}

		// Every sanction of a user newest first, active only leaves out lifted and expired ones and therefore every kick
		public async Task<List<Sanction>> GetSanctions(AppDbContext db, Int64 userID, bool activeOnly)
		{
			DateTime now = DateTime.UtcNow;
			IQueryable<Sanction> query = db.Sanctions.AsNoTracking().Where(s => s.UserID == userID);
			if (activeOnly)
			{
				query = query.Where(s => s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
			}
			return await query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.ID).ToListAsync();
		}

		// Lifts an active local mute and adds the ban that replaces it under one audit row, null when the mute is no longer such a mute.
		// The row lock makes a second escalation of the same mute wait for the first and then find it lifted.
		public async Task<Sanction?> EscalateMute(AppDbContext db, Int64 muteID, string reason, DateTime? banExpiresAt, string changeReason, Database.ModerationActor actor)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM sanctions WHERE id = {muteID} FOR UPDATE");
			DateTime now = DateTime.UtcNow;
			try
			{
				Sanction? mute = await db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == muteID);
				if (mute == null || mute.Type != SanctionTypes.Mute || mute.Source != AuthoritySources.Local || !Database.SanctionRules.IsActive(mute, now))
				{
					return null;
				}

				Database.SanctionRules.Lift(mute, Database.SanctionRules.EscalatedLiftReason, actor, now);
				var ban = new Sanction { UserID = mute.UserID, Type = SanctionTypes.Ban, Source = AuthoritySources.Local, Reason = reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = banExpiresAt, ReplacesID = mute.ID };
				db.Sanctions.Add(ban);
				await db.SaveChangesAsync();

				// the audit row names the ban, whose ID exists only after the insert
				db.AuditLog.Add(Database.AuditEntries.OfUser(actor, ModerationActions.SanctionEscalate, mute.UserID, changeReason, new { mute_id = mute.ID, ban_id = ban.ID, expires_at = banExpiresAt }, now));
				await db.SaveChangesAsync();
				await transaction.CommitAsync();
				return ban;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// Lifts one mute or ban, a sanction that already ended still gets its audit row, true when it was active
		public async Task<bool> LiftSanction(AppDbContext db, Int64 sanctionID, string reason, Database.ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			Sanction? sanction = await db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
			if (sanction == null)
			{
				return false;
			}

			bool active = sanction.LiftedAt == null && (sanction.ExpiresAt == null || sanction.ExpiresAt > now);
			if (active)
			{
				Database.SanctionRules.Lift(sanction, reason, actor, now);
			}

			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, LiftAction(sanction.Type), sanction.UserID, reason, new { type = sanction.Type, sanction_id = sanction.ID, lifted = active ? 1 : 0 }, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return active;
		}

		// Removes one sanction with its appeal, evidence rows and copies, held identifier hashes and targets, unlinks the cases that decided it
		// and keeps what the row held in one audit row, or removes nothing and returns false when evidence needs a store that is not there
		public async Task<bool> DeleteSanctionRecord(AppDbContext db, GenOnlineService.Service.IMatchDataStore? store, Int64 sanctionID, string reason, Database.ModerationActor actor)
		{
			Sanction? sanction = await db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
			if (sanction == null)
			{
				return true;
			}
			if (!await CanDeleteSanctionRecord(db, store, sanctionID))
			{
				return false;
			}

			await using var transaction = await db.Database.BeginTransactionAsync();
			bool appeal = await db.Appeals.Where(a => a.SanctionID == sanctionID).ExecuteDeleteAsync() > 0;
			(int evidence, IReadOnlyList<string> released) = await evidenceRows.ReleaseAsync(db, sanctionID);
			int hashes = await db.IdentifierHashes.Where(h => h.SanctionID == sanctionID).ExecuteDeleteAsync();
			int targets = await db.SanctionTargets.Where(t => t.SanctionID == sanctionID).ExecuteDeleteAsync();
			int cases = await db.ModerationCases.Where(c => c.SanctionID == sanctionID).ExecuteUpdateAsync(set => set.SetProperty(c => c.SanctionID, (Int64?)null));
			await db.Sanctions.Where(s => s.ID == sanctionID).ExecuteDeleteAsync();

			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, ModerationActions.SanctionDelete, sanction.UserID, reason, new
			{
				type = sanction.Type,
				sanction_id = sanction.ID,
				original_reason = sanction.Reason,
				created_at = sanction.CreatedAt,
				expires_at = sanction.ExpiresAt,
				lifted_at = sanction.LiftedAt,
				appeal,
				evidence,
				identifier_hashes = hashes,
				targets,
				cases_unlinked = cases
			}, DateTime.UtcNow));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();

			// the copies go only once the rows are gone for good, a copy left behind is removed by the evidence purge
			foreach (string key in released)
			{
				await store!.DeleteAsync(key);
			}
			return true;
		}

		// Evidence copies live in the match data store, so a sanction that holds any needs that store to be deleted
		public async Task<bool> CanDeleteSanctionRecord(AppDbContext db, GenOnlineService.Service.IMatchDataStore? store, Int64 sanctionID) =>
			store != null || !await db.SanctionEvidence.AnyAsync(e => e.SanctionID == sanctionID);
	}
}
