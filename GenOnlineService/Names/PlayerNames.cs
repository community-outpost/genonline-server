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

using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;

namespace GenOnlineService.Names
{
	// Every rename (PATCH /api/v1/me, PATCH /api/v1/players/:id, the Discord bot): this environment owns names and tags
	public sealed class PlayerNames
	{
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly DisplayNameRepository m_names;
		private readonly UserRepository m_users;
		private readonly SessionRevocation m_revocation;
		private readonly AccessControl m_access;
		private readonly INameNotices m_notices;
		private readonly TextRules.TextRuleService m_textRules;

		public PlayerNames(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, DisplayNameRepository names, UserRepository users, SessionRevocation revocation, AccessControl access, INameNotices notices, TextRules.TextRuleService textRules)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_textRules = textRules;
			m_users = users;
			m_dbFactory = dbFactory;
			m_names = names;
			m_revocation = revocation;
			m_access = access;
			m_notices = notices;
		}

		// The staff name reset that left the player owing a name, null when no name is owed or a new account owes one
		public async Task<AuditLogEntry?> OwedResetAsync(long userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_users.NameResetEntry(db, userID);
		}

		public async Task<Result<Empty>> RenameSelfAsync(Int64 me, string? requested)
		{
			string name = requested ?? String.Empty;
			Failure? invalid = CheckRules(me, me, name);
			if (invalid != null)
			{
				return invalid.Value;
			}

			(Result<Empty> result, _) = await RenameAsync(me, name, $"user:{me}");
			return result;
		}

		internal async Task<Result<Empty>> KeepImportedNameAsync(long userId)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await m_names.KeepImportedName(db, userId))
				return Result.Fail(ErrorCodes.NameReserved);
			await m_access.NameChosen(userId);
			return Result.Success();
		}

		public async Task<Result<Empty>> ChooseAsync(Int64 me, string? requested)
		{
			string name = (requested ?? String.Empty).Trim();
			Failure? invalid = CheckRules(me, me, name);
			if (invalid != null)
			{
				return invalid.Value;
			}
			// the placeholder's own shape would settle the debt and still look owed
			if (Database.DisplayNames.IsPlaceholderShaped(name))
			{
				return Result.Fail(ErrorCodes.NameReserved, new { Category = TextRules.TextCategories.Reserved });
			}

			bool found;
			NameChange? change;
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				(found, change) = await m_names.Choose(db, me, name, $"user:{me}");
			}
			catch (NameTagsExhaustedException)
			{
				return Result.Fail(ErrorCodes.NameTaken);
			}

			if (!found)
			{
				return Result.NotFound("user");
			}
			await m_access.NameChosen(me);
			if (change != null)
			{
				await m_notices.RenamedAsync(change);
			}
			return Result.Success();
		}

		// moderation.rename is checked by the caller
		public async Task<Result<Empty>> RenameByStaffAsync(Database.ModerationActor actor, Int64 target, string? requested, string? reason)
		{
			int actorRank = actor.UserID is Int64 actorID ? m_staffRoles.Rank(actorID) : StaffRoles.AdminRank;
			Failure? failure = CheckStaff(actor.UserID, actorRank, target, m_staffRoles.Rank(target), reason);
			if (failure != null)
			{
				return failure.Value;
			}

			string name = requested ?? String.Empty;
			Failure? invalid = CheckRules(target, actor.UserID, name);
			if (invalid != null)
			{
				return invalid.Value;
			}

			(string Name, int Tag)? before;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				before = await m_names.Get(db, target);
			}
			if (before == null)
			{
				return Result.NotFound("user");
			}

			(Result<Empty> result, bool renamed) = await RenameAsync(target, name, actor.Name);

			// renaming to the current name changes nothing and leaves no audit row
			if (result.Ok && renamed)
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				(string Name, int Tag)? after = await m_names.Get(db, target);
				await m_audit.LogAction(db, actor, ModerationActions.Rename, AuditTargetKinds.User, target, String.IsNullOrEmpty(reason) ? null : reason, new
				{
					from = Database.DisplayNames.Format(before.Value.Name, before.Value.Tag),
					to = after == null ? name : Database.DisplayNames.Format(after.Value.Name, after.Value.Tag)
				});
			}
			return result;
		}

		// moderation.rename is checked by the caller. Sets a neutral placeholder, the player owes a new name and every sign-in ends; audited with both names.
		// live is false outside the running service (the CLI), which can only revoke the stored sign-ins.
		public async Task<Result<Empty>> ResetNameByStaffAsync(Database.ModerationActor actor, Int64 target, string? reason, bool live = true)
		{
			int actorRank = actor.UserID is Int64 actorID ? m_staffRoles.Rank(actorID) : StaffRoles.AdminRank;
			Failure? failure = CheckStaff(actor.UserID, actorRank, target, m_staffRoles.Rank(target), reason);
			if (failure != null)
			{
				return failure.Value;
			}

			NameChange? change;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				change = await m_names.ResetName(db, target, actor.Name);
				if (change == null)
				{
					return Result.NotFound("user");
				}

				await m_audit.LogAction(db, actor, ModerationActions.NameReset, AuditTargetKinds.User, target, String.IsNullOrEmpty(reason) ? null : reason, new
				{
					from = Database.DisplayNames.Format(change.OldName, change.OldTag),
					to = Database.DisplayNames.Format(change.NewName, change.NewTag)
				});

				if (!live)
				{
					await SignInRevocation.RevokeStored(db, target);
				}
			}

			if (live)
			{
				await m_notices.RenamedAsync(change);
				await m_revocation.RevokeUser(target, false, "name reset", notice: ResetNotice(reason));
			}
			return Result.Success();
		}

		public static ModerationNoticeEvent ResetNotice(string? reason) =>
			new ModerationNoticeEvent { Action = ModerationAction.NameReset, Reason = String.IsNullOrEmpty(reason) ? null : reason };

		public static Failure? CheckStaff(Int64? actorID, int actorRank, Int64 target, int targetRank, string? reason)
		{
			if (target <= 0 || target == actorID)
			{
				return Result.Invalid("id");
			}
			if (reason != null && reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}
			if (actorRank <= targetRank)
			{
				return Result.Fail(ErrorCodes.ModerationTargetOutranks);
			}
			return null;
		}

		// reserved words apply unless the owner holds names.protected or the chooser (owner or renaming staff) holds names.unrestricted,
		// which still never allows the name of an erased account
		private Failure? CheckRules(Int64 owner, Int64? actor, string name)
		{
			Failure? invalid = ProfileActions.CheckNameRules(name);
			if (invalid != null)
			{
				return invalid;
			}
			bool unrestricted = actor is Int64 actorID && m_staffRoles.HasPermission(actorID, Permissions.NamesUnrestricted);
			if (unrestricted && !AccountErasure.IsTombstoneShaped(name))
			{
				return null;
			}
			if (!m_staffRoles.HasPermission(owner, Permissions.NamesProtected))
			{
				if (ProfileActions.ReservedNameRefusal(m_textRules.Current, name, owner) is Failure reserved)
				{
					return reserved;
				}
			}
			return null;
		}

		private async Task<(Result<Empty> Result, bool Renamed)> RenameAsync(Int64 userID, string name, string changedBy)
		{
			LocalRenameOutcome outcome;
			NameChange? change;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				(outcome, change) = await m_names.Rename(db, userID, name, changedBy);
			}

			switch (outcome)
			{
				case LocalRenameOutcome.NotFound:
					return (Result.NotFound("user"), false);
				case LocalRenameOutcome.Taken:
					return (Result.Fail(ErrorCodes.NameTaken), false);
				case LocalRenameOutcome.Unchanged:
					return (Result.Success(), false);
			}

			// any new name settles one the player owed
			await m_access.NameChosen(userID);
			await m_notices.RenamedAsync(change!);
			return (Result.Success(), true);
		}
	}
}
