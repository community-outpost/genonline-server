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

	public static class GroupActions
	{
		// Membership changes of one group run one at a time on this copy, so the size limit and the rank checks hold
		private static readonly SemaphoreSlim[] s_groupLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

		public static async Task<Result<CreateGroupResponse>> CreateAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, CreateGroupRequest request)
		{
			switch (request.Kind ?? GroupKind.Chat)
			{
				case GroupKind.Clan:
					return await ClanActions.CreateAsync(dbFactory, caller, request);
				case GroupKind.Staff:
					return await StaffGroupActions.CreateAsync(dbFactory, caller, request);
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
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				Failure? refused = await CheckInviteesAsync(db, me, invited);
				if (refused != null)
				{
					return refused.Value;
				}

				group = await Database.Chat.CreateGroup(db, me, request.Name, invited);
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
			}

			await RealtimeOut.Users(group.MemberIDs).GroupCreate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success(new CreateGroupResponse { GroupId = group.Group.ID });
		}

		public static async Task<Result<Empty>> AddMembersAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, AddGroupMembersRequest request)
		{
			Int64 me = caller.Me;
			Int64[] requested = (request.UserIds ?? []).Where(id => id != me).Distinct().ToArray();
			if (requested.Length == 0)
			{
				return Result.Invalid("user_ids");
			}
			if (await KindOfAsync(dbFactory, groupID) == GroupKind.Staff)
			{
				return await StaffGroupActions.AddMembersAsync(dbFactory, caller, groupID, request);
			}

			Database.GroupInfo group;
			Int64[] added;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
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

				await Database.Chat.AddGroupMembers(db, groupID, added);
				group = await Database.Chat.GetGroup(db, groupID) ?? current;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
			}
			finally
			{
				gate.Release();
			}

			// new members get the whole group and read its stored history through GetHistory
			Group wire = RealtimeHub.ToWireGroup(group, names);
			await RealtimeOut.Users(added).GroupCreate(new GroupEvent { Group = wire });
			await RealtimeOut.Users(group.MemberIDs.Where(id => !added.Contains(id))).GroupUpdate(new GroupEvent { Group = wire });
			return Result.Success();
		}

		// The caller's own id leaves the group, another member's id is a removal: by the owner of a friend chat, by rank in a clan
		public static async Task<Result<Empty>> RemoveMemberAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, Int64 userID)
		{
			if (userID == caller.Me)
			{
				return await LeaveAsync(dbFactory, caller, groupID);
			}

			Database.GroupInfo? remaining;
			GroupKind kind;
			List<long> invitees = new();
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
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
					invitees = await Database.GroupStore.InviteTargets(db, groupID);
				}
				remaining = (await Database.Chat.LeaveGroup(db, groupID, userID)).Remaining;
				names = remaining == null ? new Dictionary<long, (string Name, int Tag)>() : await RealtimeHub.NamesAsync(db, remaining.MemberIDs);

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
				RealtimeNames.PublishClan(userID, null);
			}
			await AnnounceDepartureAsync(groupID, userID, GroupRemovedReason.Removed, remaining, names);
			if (remaining == null)
			{
				await RealtimeOut.Users(invitees).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Revoked });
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

		public static async Task<Result<Empty>> RenameAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, RenameGroupRequest request)
		{
			if (!request.Name.HasValue || !IsValidGroupName(request.Name.Value))
			{
				return Result.Invalid("name");
			}

			Int64 me = caller.Me;
			Database.GroupInfo? group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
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
					Failure? invalid = request.Name.Value == null ? Result.Invalid("name") : TextRules.TextChecks.NameRefusal(request.Name.Value);
					if (invalid != null)
					{
						return invalid.Value;
					}
				}

				await Database.Chat.RenameGroup(db, groupID, request.Name.Value);
				group = await Database.Chat.GetGroup(db, groupID);
				if (group == null)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				if (group.Group.Kind != GroupKind.Chat)
				{
					await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { name = request.Name.Value });
				}
			}
			finally
			{
				gate.Release();
			}

			await RealtimeOut.Users(GroupAudience.Of(group)).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success();
		}

		private static async Task<Result<Empty>> LeaveAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			Database.GroupLeaveResult result;
			GroupKind kind;
			List<long> invitees = new();
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				kind = await db.ChatGroups.AsNoTracking().Where(g => g.ID == groupID).Select(g => g.Kind).FirstOrDefaultAsync();

				if (kind == GroupKind.Clan)
				{
					invitees = await Database.GroupStore.InviteTargets(db, groupID);
				}

				// the oldest officer or member left becomes owner, the last member to leave deletes the group
				result = await Database.Chat.LeaveGroup(db, groupID, me);
				if (!result.WasMember)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				names = result.Remaining == null ? new Dictionary<long, (string Name, int Tag)>() : await RealtimeHub.NamesAsync(db, result.Remaining.MemberIDs);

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
				RealtimeNames.PublishClan(me, null);
			}
			await AnnounceDepartureAsync(groupID, me, GroupRemovedReason.Left, result.Remaining, names);
			if (result.Remaining == null)
			{
				await RealtimeOut.Users(invitees).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Revoked });
			}
			return Result.Success();
		}

		// The one who went hears GroupRemoved unless a linked role still keeps them in a staff group, everyone left hears the update
		private static async Task AnnounceDepartureAsync(Int64 groupID, Int64 userID, GroupRemovedReason reason, Database.GroupInfo? remaining, IReadOnlyDictionary<long, (string Name, int Tag)> names)
		{
			IReadOnlyList<long> audience = remaining == null ? [] : GroupAudience.Of(remaining);
			if (!audience.Contains(userID))
			{
				await RealtimeOut.User(userID).GroupRemoved(new GroupRemovedEvent { GroupId = groupID, Reason = reason });
			}
			if (remaining != null)
			{
				await RealtimeOut.Users(audience).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(remaining, names) });
			}
		}

		private static async Task<GroupKind> KindOfAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 groupID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await db.ChatGroups.AsNoTracking().Where(g => g.ID == groupID).Select(g => g.Kind).FirstOrDefaultAsync();
		}

		// a block is reported before a missing friendship
		internal static async Task<Failure?> CheckInviteesAsync(AppDbContext db, Int64 me, IReadOnlyCollection<Int64> invitees)
		{
			HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, me);
			HashSet<long> friends = await Database.Social.GetFriends(db, me);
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

		internal static SemaphoreSlim GroupLock(Int64 groupID) => s_groupLocks[(int)((UInt64)groupID % (UInt64)s_groupLocks.Length)];
	}

	// Every clan and staff group change leaves an audit row, ids and rank words only
	internal static class GroupAudit
	{
		public static Task LogAsync(AppDbContext db, Database.ModerationActor actor, string action, Int64 groupID, object? details = null) =>
			Database.Moderation.LogAction(db, actor, action, AuditTargetKinds.Group, groupID, null, details);
	}
}
