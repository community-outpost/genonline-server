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
	// Who acts on a group: the caller, the audit actor, and whether the caller holds groups.manage
	public sealed record GroupCaller(Int64 Me, Database.ModerationActor Actor, bool Manage);

	// Membership changes of one group run one at a time on this copy, so the size limit and the rank checks hold
	public sealed class GroupLocks
	{
		private readonly SemaphoreSlim[] m_locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

		public SemaphoreSlim Of(Int64 groupID) => m_locks[(int)((UInt64)groupID % (UInt64)m_locks.Length)];
	}

	// Groups of every kind; what only clans or only staff groups do goes to their services
	public sealed class GroupService
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly GroupRepository m_groups;
		private readonly GroupChanges m_changes;
		private readonly SocialRepository m_social;
		private readonly TextRules.TextRuleService m_textRules;
		private readonly ClanService m_clans;
		private readonly StaffGroupService m_staffGroups;
		private readonly GroupLocks m_locks;
		private readonly IGroupNotices m_notices;

		public GroupService(IDbContextFactory<AppDbContext> dbFactory, Names.LiveNames liveNames, GroupRepository groups, GroupChanges changes, SocialRepository social, TextRules.TextRuleService textRules, ClanService clans, StaffGroupService staffGroups, GroupLocks locks, IGroupNotices notices)
		{
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_groups = groups;
			m_changes = changes;
			m_social = social;
			m_textRules = textRules;
			m_clans = clans;
			m_staffGroups = staffGroups;
			m_locks = locks;
			m_notices = notices;
		}

		public async Task<Result<CreateGroupResponse>> CreateAsync(GroupCaller caller, CreateGroupRequest request)
		{
			switch (request.Kind ?? GroupKind.Chat)
			{
				case GroupKind.Clan:
					return await m_clans.CreateAsync(caller, request);
				case GroupKind.Staff:
					return await m_staffGroups.CreateAsync(caller, request);
			}

			Int64 me = caller.Me;
			if (!IsValidGroupName(request.Name))
			{
				return Result.Invalid("name");
			}

			Int64[] invited = (request.UserIds ?? []).Where(id => id != me).Distinct().ToArray();
			if (invited.Length == 0)
			{
				return Result.Invalid("user_ids");
			}
			if (invited.Length + 1 > GroupRules.GroupMaxMembers)
			{
				return Result.Fail(ErrorCodes.GroupFull, new { Max = GroupRules.GroupMaxMembers });
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				Failure? refused = await CheckInviteesAsync(db, me, invited);
				if (refused != null)
				{
					return refused.Value;
				}

				group = await m_changes.CreateGroup(db, me, request.Name, invited);
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
			}

			await m_notices.CreatedAsync(group.MemberIDs, group, names);
			return Result.Success(new CreateGroupResponse { GroupId = group.Group.ID });
		}

		public async Task<Result<Empty>> AddMembersAsync(GroupCaller caller, Int64 groupID, AddGroupMembersRequest request)
		{
			Int64 me = caller.Me;
			Int64[] requested = (request.UserIds ?? []).Where(id => id != me).Distinct().ToArray();
			if (requested.Length == 0)
			{
				return Result.Invalid("user_ids");
			}
			if (await KindOfAsync(groupID) == GroupKind.Staff)
			{
				return await m_staffGroups.AddMembersAsync(caller, groupID, request);
			}

			Database.GroupInfo group;
			Int64[] added;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current == null || !current.MemberIDs.Contains(me))
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}

				// clan members come in through an invite they accept
				if (current.Group.Kind != GroupKind.Chat)
				{
					return Result.Invalid("kind");
				}
				if (current.Group.OwnerID != me)
				{
					return Result.Fail(ErrorCodes.GroupNotOwner);
				}

				added = requested.Where(id => !current.MemberIDs.Contains(id)).ToArray();
				if (added.Length == 0)
				{
					return Result.Success();
				}
				int limit = GroupRules.MemberLimitOf(current.Group);
				if (current.MemberIDs.Count + added.Length > limit)
				{
					return Result.Fail(ErrorCodes.GroupFull, new { Max = limit });
				}

				Failure? refused = await CheckInviteesAsync(db, me, added);
				if (refused != null)
				{
					return refused.Value;
				}

				await m_groups.AddGroupMembers(db, groupID, added);
				group = await m_groups.GetGroup(db, groupID) ?? current;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
			}
			finally
			{
				gate.Release();
			}

			// new members get the whole group and read its stored history through GetHistory
			await m_notices.CreatedAsync(added, group, names);
			await m_notices.UpdatedAsync(group.MemberIDs.Where(id => !added.Contains(id)), group, names);
			return Result.Success();
		}

		// The caller's own id leaves the group, another member's id is a removal: by the owner of a friend chat, by rank in a clan
		public async Task<Result<Empty>> RemoveMemberAsync(GroupCaller caller, Int64 groupID, Int64 userID)
		{
			if (userID == caller.Me)
			{
				return await LeaveAsync(caller, groupID);
			}

			Database.GroupInfo? remaining;
			GroupKind kind;
			List<long> invitees = new();
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current == null)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				kind = current.Group.Kind;

				Failure? refused = CheckKick(current, caller, userID);
				if (refused != null)
				{
					return refused.Value;
				}

				if (kind == GroupKind.Clan)
				{
					invitees = await m_groups.InviteTargets(db, groupID);
				}
				remaining = (await m_changes.LeaveGroup(db, groupID, userID)).Remaining;
				names = remaining == null ? new Dictionary<long, (string Name, int Tag)>() : await m_liveNames.OfAsync(db, remaining.MemberIDs);

				if (kind != GroupKind.Chat)
				{
					await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupMemberRemove, groupID, new { user_id = userID, reason = "removed" });
					if (remaining == null)
					{
						await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupDisband, groupID, new { reason = "last_member_removed" });
					}
				}
			}
			finally
			{
				gate.Release();
			}

			if (kind == GroupKind.Clan)
			{
				m_notices.ClanChanged(userID, null);
			}
			await AnnounceDepartureAsync(groupID, userID, GroupRemovedReason.Removed, remaining, names);
			if (remaining == null)
			{
				await m_notices.InviteRemovedAsync(invitees, groupID, GroupInviteRemovedReason.Revoked);
			}
			return Result.Success();
		}

		// The rank rules of removing another member, null when the caller may. groups.manage kicks in any clan without being a member.
		internal static Failure? CheckKick(Database.GroupInfo group, GroupCaller caller, Int64 targetID)
		{
			if (group.Group.Kind == GroupKind.Staff)
			{
				if (!caller.Manage)
				{
					return Result.Forbidden(Permissions.GroupsManage);
				}
				return group.MemberIDs.Contains(targetID) ? null : Result.NotFound("user");
			}

			bool clan = group.Group.Kind == GroupKind.Clan;
			if (!(clan && caller.Manage) && !group.MemberIDs.Contains(caller.Me))
			{
				return Result.Fail(ErrorCodes.GroupNotMember);
			}
			if (!group.MemberIDs.Contains(targetID))
			{
				return Result.NotFound("user");
			}
			if (clan)
			{
				GroupRank actor = group.RankOf(caller.Me);
				return caller.Manage || GroupRules.CanKick(actor, group.RankOf(targetID)) ? null : GroupRules.KickRefusal(actor);
			}
			return group.Group.OwnerID == caller.Me ? null : Result.Fail(ErrorCodes.GroupNotOwner);
		}

		public async Task<Result<Empty>> RenameAsync(GroupCaller caller, Int64 groupID, RenameGroupRequest request)
		{
			if (!request.Name.HasValue || !IsValidGroupName(request.Name.Value))
			{
				return Result.Invalid("name");
			}

			Int64 me = caller.Me;
			Database.GroupInfo? group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current != null && current.Group.Kind == GroupKind.Staff)
				{
					// a staff group always has a name, and only groups.manage renames it
					if (!caller.Manage)
					{
						return Result.Forbidden(Permissions.GroupsManage);
					}
					if (request.Name.Value == null)
					{
						return Result.Invalid("name");
					}
				}
				else if (current == null || !(current.MemberIDs.Contains(me) || (current.Group.Kind == GroupKind.Clan && caller.Manage)))
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				else if (current.Group.OwnerID != me && !(current.Group.Kind == GroupKind.Clan && caller.Manage))
				{
					return Result.Fail(ErrorCodes.GroupNotOwner);
				}
				if (current.Group.Kind == GroupKind.Clan)
				{
					Failure? invalid = request.Name.Value == null ? Result.Invalid("name") : m_textRules.Current.NameRefusal(request.Name.Value);
					if (invalid != null)
					{
						return invalid.Value;
					}
				}

				await m_groups.RenameGroup(db, groupID, request.Name.Value);
				group = await m_groups.GetGroup(db, groupID);
				if (group == null)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				if (group.Group.Kind != GroupKind.Chat)
				{
					await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { name = request.Name.Value });
				}
			}
			finally
			{
				gate.Release();
			}

			await m_notices.UpdatedAsync(GroupAudience.Of(group), group, names);
			return Result.Success();
		}

		private async Task<Result<Empty>> LeaveAsync(GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			Database.GroupLeaveResult result;
			GroupKind kind;
			List<long> invitees = new();
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				kind = await m_groups.KindOf(db, groupID);

				if (kind == GroupKind.Clan)
				{
					invitees = await m_groups.InviteTargets(db, groupID);
				}

				// the oldest officer or member left becomes owner, the last member to leave deletes the group
				result = await m_changes.LeaveGroup(db, groupID, me);
				if (!result.WasMember)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				names = result.Remaining == null ? new Dictionary<long, (string Name, int Tag)>() : await m_liveNames.OfAsync(db, result.Remaining.MemberIDs);

				if (kind != GroupKind.Chat)
				{
					await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupMemberRemove, groupID, new { user_id = me, reason = "left" });
					if (result.Remaining == null)
					{
						await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupDisband, groupID, new { reason = "last_member_left" });
					}
				}
			}
			finally
			{
				gate.Release();
			}

			if (kind == GroupKind.Clan)
			{
				m_notices.ClanChanged(me, null);
			}
			await AnnounceDepartureAsync(groupID, me, GroupRemovedReason.Left, result.Remaining, names);
			if (result.Remaining == null)
			{
				await m_notices.InviteRemovedAsync(invitees, groupID, GroupInviteRemovedReason.Revoked);
			}
			return Result.Success();
		}

		// The one who went hears GroupRemoved unless a linked role still keeps them in a staff group, everyone left hears the update
		private async Task AnnounceDepartureAsync(Int64 groupID, Int64 userID, GroupRemovedReason reason, Database.GroupInfo? remaining, IReadOnlyDictionary<long, (string Name, int Tag)> names)
		{
			IReadOnlyList<long> audience = remaining == null ? [] : GroupAudience.Of(remaining);
			if (!audience.Contains(userID))
			{
				await m_notices.RemovedAsync([userID], groupID, reason);
			}
			if (remaining != null)
			{
				await m_notices.UpdatedAsync(audience, remaining, names);
			}
		}

		private async Task<GroupKind> KindOfAsync(Int64 groupID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_groups.KindOf(db, groupID);
		}

		// a block is reported before a missing friendship
		internal async Task<Failure?> CheckInviteesAsync(AppDbContext db, Int64 me, IReadOnlyCollection<Int64> invitees)
		{
			HashSet<long> blocked = await m_social.BlockedEitherWay(db, me);
			HashSet<long> friends = await m_social.GetFriends(db, me);
			return CheckInvitees(blocked, friends, invitees);
		}

		internal static Failure? CheckInvitees(HashSet<long> blocked, HashSet<long> friends, IReadOnlyCollection<long> invitees)
		{
			if (invitees.Any(blocked.Contains))
			{
				return Result.Fail(ErrorCodes.SocialBlocked);
			}
			return invitees.All(friends.Contains) ? null : Result.Fail(ErrorCodes.ChatNotFriends);
		}

		// null means no name
		internal static bool IsValidGroupName(string? name)
		{
			if (name == null)
			{
				return true;
			}

			return name.Length >= 1 && name.Length <= Database.Chat.MaximumGroupNameLength
				&& !String.IsNullOrWhiteSpace(name)
				&& !name.Any(Char.IsControl)
				&& String.Equals(TextSanitizer.Clean(name, Database.Chat.MaximumGroupNameLength), name, StringComparison.Ordinal);
		}
	}

	// Every clan and staff group change leaves an audit row, ids and rank words only
	internal static class GroupAudit
	{
		public static Task LogAsync(AppDbContext db, Database.ModerationActor actor, string action, Int64 groupID, object? details = null) =>
			Database.Moderation.LogAction(db, actor, action, AuditTargetKinds.Group, groupID, null, details);
	}
}
