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

using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// Staff groups: the audience is the explicit members plus every holder of a linked role, all managed with groups.manage
	public sealed class StaffGroupService
	{
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly GroupRepository m_groups;
		private readonly GroupChanges m_changes;
		private readonly Names.DisplayNameRepository m_names;
		private readonly GroupLocks m_locks;
		private readonly IGroupNotices m_notices;

		public StaffGroupService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, Names.LiveNames liveNames, GroupRepository groups, GroupChanges changes, Names.DisplayNameRepository names, GroupLocks locks, IGroupNotices notices)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_groups = groups;
			m_changes = changes;
			m_names = names;
			m_locks = locks;
			m_notices = notices;
		}

		public async Task<Result<CreateGroupResponse>> CreateAsync(GroupCaller caller, CreateGroupRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}
			if (request.Name == null || !GroupService.IsValidGroupName(request.Name))
			{
				return Result.Invalid("name");
			}

			string[] roles = (request.Roles ?? []).Distinct(StringComparer.Ordinal).ToArray();
			if (!AreKnownRoles(m_staffRoles, roles))
			{
				return Result.Invalid("roles");
			}
			long[] userIds = (request.UserIds ?? []).Distinct().ToArray();
			if (roles.Length == 0 && userIds.Length == 0)
			{
				return Result.Invalid("roles");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				if (userIds.Length > 0 && (await m_names.GetBulk(db, userIds)).Count != userIds.Length)
				{
					return Result.Invalid("user_ids");
				}

				group = await m_changes.CreateStaffGroup(db, caller.Me, request.Name, roles, userIds);
				m_notices.RolesLinked(group.Group.ID, roles);
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupCreate, group.Group.ID, new { kind = "staff", name = request.Name, roles, user_ids = userIds });
			}

			await m_notices.CreatedAsync(GroupAudience.Of(m_staffRoles, group), group, names);
			return Result.Success(new CreateGroupResponse { GroupId = group.Group.ID });
		}

		// Replaces the linked roles. Holders gained by the new list get the group, holders lost by it lose it, everyone else gets the update.
		public async Task<Result<Empty>> SetRolesAsync(GroupCaller caller, Int64 groupID, SetGroupRolesRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}

			string[] roles = (request.Roles ?? []).Distinct(StringComparer.Ordinal).ToArray();
			if (!AreKnownRoles(m_staffRoles, roles))
			{
				return Result.Invalid("roles");
			}

			Database.GroupInfo before;
			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current == null)
				{
					return Result.NotFound("group");
				}
				if (current.Group.Kind != GroupKind.Staff)
				{
					return Result.Invalid("kind");
				}
				if (roles.Length == 0 && current.MemberIDs.Count == 0)
				{
					return Result.Invalid("roles");
				}

				before = current;
				await m_changes.SetRoles(db, groupID, roles);
				m_notices.RolesLinked(groupID, roles);
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { roles = new { before = before.LinkedRoles, after = group.LinkedRoles } });
			}
			finally
			{
				gate.Release();
			}

			await AnnounceAudienceChangeAsync(before, group, names);
			return Result.Success();
		}

		// groups.manage adds explicit members to a staff group, who need no friendship and no invite
		public async Task<Result<Empty>> AddMembersAsync(GroupCaller caller, Int64 groupID, AddGroupMembersRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}

			long[] requested = (request.UserIds ?? []).Distinct().ToArray();
			if (requested.Length == 0)
			{
				return Result.Invalid("user_ids");
			}

			Database.GroupInfo before;
			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current == null)
				{
					return Result.NotFound("group");
				}
				if (current.Group.Kind != GroupKind.Staff)
				{
					return Result.Invalid("kind");
				}
				if ((await m_names.GetBulk(db, requested)).Count != requested.Length)
				{
					return Result.Invalid("user_ids");
				}

				long[] added = requested.Where(id => !current.MemberIDs.Contains(id)).ToArray();
				if (added.Length == 0)
				{
					return Result.Success();
				}
				int limit = GroupRules.MemberLimitOf(current.Group);
				if (current.MemberIDs.Count + added.Length > limit)
				{
					return Result.Fail(ErrorCodes.GroupFull, new { Max = limit });
				}

				before = current;
				await m_groups.AddGroupMembers(db, groupID, added);
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupMemberAdd, groupID, new { user_ids = added, via = "staff" });
			}
			finally
			{
				gate.Release();
			}

			await AnnounceAudienceChangeAsync(before, group, names);
			return Result.Success();
		}

		// The audience of a staff group changed: new audience members get the group, lost ones lose it, the rest get the update
		private async Task AnnounceAudienceChangeAsync(Database.GroupInfo before, Database.GroupInfo after, IReadOnlyDictionary<long, (string Name, int Tag)> names)
		{
			IReadOnlyList<long> audienceBefore = GroupAudience.Of(m_staffRoles, before);
			IReadOnlyList<long> audienceAfter = GroupAudience.Of(m_staffRoles, after);
			(IReadOnlyList<long> gained, IReadOnlyList<long> lost) = StaffGroupAudience.Between(audienceBefore, audienceAfter);

			await m_notices.CreatedAsync(gained, after, names);
			await m_notices.RemovedAsync(lost, after.Group.ID, GroupRemovedReason.Removed);
			await m_notices.UpdatedAsync(audienceAfter.Where(id => !gained.Contains(id)), after, names);
		}

		// Only roles the service knows may be linked, a typo never creates an audience nobody holds
		internal static bool AreKnownRoles(StaffRoleMap staffRoles, IEnumerable<string> roles) => roles.All(staffRoles.IsKnown);
	}
}
