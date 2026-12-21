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
	// Clans: one per player, ranks member, officer and owner, joined by an invite the player accepts
	public static class ClanActions
	{
		public static async Task<Result<CreateGroupResponse>> CreateAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, CreateGroupRequest request)
		{
			if (!StaffRoles.HasPermission(caller.Me, Permissions.ClansCreate))
			{
				return Result.Forbidden(Permissions.ClansCreate);
			}
			return await CreateCoreAsync(dbFactory, caller, caller.Me, request);
		}

		// Staff with groups.manage found a clan for another player, who must meet every rule a player founding a clan meets
		public static async Task<Result<CreateGroupResponse>> CreateForAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 owner, CreateGroupRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}
			if (owner <= 0)
			{
				return Result.Invalid("owner_id");
			}
			return await CreateCoreAsync(dbFactory, caller, owner, request);
		}

		// The reserved tag and account age bypasses follow the caller, the mute, ban and clan slot follow the owner
		private static async Task<Result<CreateGroupResponse>> CreateCoreAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 me, CreateGroupRequest request)
		{
			if (request.Name == null || !GroupActions.IsValidGroupName(request.Name))
			{
				return Result.Invalid("name");
			}
			if (TextRules.TextChecks.NameRefusal(request.Name) is Failure nameRefused)
			{
				return nameRefused;
			}
			if (!GroupRules.IsValidDescription(request.Description))
			{
				return Result.Invalid("description");
			}
			if (GroupRules.CheckTag(request.Tag, ReservedTagKeys(), StaffRoles.HasPermission(caller.Me, Permissions.ClansTagsUnrestricted), TagTextRefusal) is Failure tagRefused)
			{
				return tagRefused;
			}

			Database.GroupStore.ClanResult created;
			Dictionary<long, (string Name, int Tag)> names;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				DateTime? createdAt = await db.Users.AsNoTracking().Where(u => u.ID == me).Select(u => (DateTime?)u.CreatedAt).FirstOrDefaultAsync();
				if (createdAt == null)
				{
					return Result.NotFound("user");
				}
				if (!StaffRoles.HasPermission(caller.Me, Permissions.ClansAgeUnrestricted) && GroupRules.CheckAccountAge(createdAt.Value, DateTime.UtcNow, GroupRules.ClanMinAccountAgeDays) is Failure tooNew)
				{
					return tooNew;
				}
				if (await Database.Moderation.GetActiveMute(db, me) is Sanction mute)
				{
					return RealtimeHub.MutedFailure(mute);
				}
				if (await Database.Moderation.GetActivePlayBan(db, me) != null)
				{
					return Result.Fail(ErrorCodes.ModerationBanned);
				}

				created = await Database.GroupStore.CreateClan(db, me, request.Name, request.Tag!, request.Description ?? String.Empty, GroupRules.ClanMaxMembers);
				if (created.Group == null)
				{
					return Result.Fail(created.Error!);
				}
				names = await RealtimeHub.NamesAsync(db, created.Group.MemberIDs);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupCreate, created.Group.Group.ID, me == caller.Me ? new { kind = "clan", name = request.Name, tag = request.Tag } : new { kind = "clan", name = request.Name, tag = request.Tag, owner = me });
			}

			Database.GroupInfo group = created.Group;
			RealtimeNames.PublishClan(me, new ClanRef { Id = group.Group.ID, Tag = group.Group.Tag! });
			await RealtimeOut.User(me).GroupCreate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success(new CreateGroupResponse { GroupId = group.Group.ID });
		}

		// Owner or groups.manage. A missing field keeps the stored value, an empty description clears it.
		public static async Task<Result<Empty>> UpdateAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, UpdateClanRequest request)
		{
			Int64 me = caller.Me;
			string? description = request.Description.HasValue ? request.Description.Value ?? String.Empty : null;
			if (request.Name == null && request.Tag == null && description == null)
			{
				return Result.Invalid("name");
			}
			if (request.Name != null)
			{
				if (!GroupActions.IsValidGroupName(request.Name))
				{
					return Result.Invalid("name");
				}
				if (TextRules.TextChecks.NameRefusal(request.Name) is Failure nameRefused)
				{
					return nameRefused;
				}
			}
			if (description != null && description.Length > 0 && !GroupRules.IsValidDescription(description))
			{
				return Result.Invalid("description");
			}
			if (request.Tag != null && GroupRules.CheckTag(request.Tag, ReservedTagKeys(), StaffRoles.HasPermission(me, Permissions.ClansTagsUnrestricted), TagTextRefusal) is Failure tagRefused)
			{
				return tagRefused;
			}

			Database.GroupInfo group;
			Database.GroupInfo before;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				Failure? denied = CheckClan(current, caller, GroupRank.Owner, allowManage: true);
				if (denied != null)
				{
					return denied.Value;
				}
				before = current!;

				string? tag = request.Tag == before.Group.Tag ? null : request.Tag;
				string? name = request.Name == before.Group.Name ? null : request.Name;
				string? error = await Database.GroupStore.UpdateClan(db, groupID, name, tag, description);
				if (error != null)
				{
					return Result.Fail(error);
				}

				group = (await Database.Chat.GetGroup(db, groupID))!;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { before = new { name = before.Group.Name, tag = before.Group.Tag, description = before.Group.Description }, after = new { name = group.Group.Name, tag = group.Group.Tag, description = group.Group.Description } });
			}
			finally
			{
				gate.Release();
			}

			if (group.Group.Tag != before.Group.Tag)
			{
				foreach (long userID in group.MemberIDs)
				{
					RealtimeNames.PublishClan(userID, new ClanRef { Id = groupID, Tag = group.Group.Tag! });
				}
			}
			await RealtimeOut.Users(group.MemberIDs).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success();
		}

		// Officers and the owner invite any player who is in no clan, the invitee accepts. A player already invited keeps the invite they have.
		public static async Task<Result<Empty>> InviteAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, AddGroupMembersRequest request)
		{
			Int64 me = caller.Me;
			Int64[] requested = (request.UserIds ?? []).Where(id => id != me).Distinct().ToArray();
			if (requested.Length == 0)
			{
				return Result.Invalid("user_ids");
			}

			List<ChatGroupInvite> created;
			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				Failure? refused = CheckClan(current, caller, GroupRank.Officer, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				group = current!;

				// players already in this clan need no invite
				long[] invitees = requested.Where(id => !group.MemberIDs.Contains(id)).ToArray();
				if (invitees.Length == 0)
				{
					return Result.Success();
				}

				Dictionary<long, (string Name, int Tag)> known = await Database.DisplayNames.GetBulk(db, invitees);
				if (invitees.Any(id => !known.ContainsKey(id)))
				{
					return Result.NotFound("user");
				}

				int limit = GroupRules.MemberLimitOf(group.Group);
				if (group.MemberIDs.Count >= limit)
				{
					return Result.Fail(ErrorCodes.GroupFull, new { Max = limit });
				}

				DateTime now = DateTime.UtcNow;
				HashSet<long> alreadyInvited = await Database.GroupStore.OpenInviteTargets(db, groupID, now);
				if (GroupRules.CheckInvites(await RealtimeHub.BlockedEitherWayAsync(db, me), await Database.Social.GetFriends(db, me), await Database.GroupStore.UsersInAClan(db, invitees), alreadyInvited, alreadyInvited.Count, GroupRules.ClanMaxOpenInvites, invitees) is Failure invalid)
				{
					return invalid;
				}

				Database.GroupStore.InviteResult made = await Database.GroupStore.AddInvites(db, groupID, me, invitees, now, GroupRules.ClanMaxOpenInvites);
				if (made.Error != null)
				{
					return Result.Fail(made.Error, made.Max > 0 ? new { Max = made.Max } : null);
				}
				created = made.Created;
				names = await RealtimeHub.NamesAsync(db, [me]);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupInvite, groupID, new { user_ids = created.Select(i => i.UserID).ToArray() });
			}
			finally
			{
				gate.Release();
			}

			foreach (ChatGroupInvite invite in created)
			{
				await RealtimeOut.User(invite.UserID).GroupInviteCreate(new GroupInviteCreateEvent { Invite = ToWireInvite(invite, group.Group, names) });
			}
			return Result.Success();
		}

		public static async Task<Result<Empty>> RevokeInviteAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, Int64 userID)
		{
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				Failure? refused = CheckClan(await Database.Chat.GetGroup(db, groupID), caller, GroupRank.Officer, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				if (!await Database.GroupStore.RemoveInvite(db, groupID, userID))
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupInviteRevoke, groupID, new { user_id = userID });
			}

			await RealtimeOut.User(userID).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Revoked });
			return Result.Success();
		}

		public static async Task<Result<Empty>> AcceptInviteAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				if (await Database.GroupStore.GetOpenInvite(db, groupID, me, DateTime.UtcNow) == null)
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}

				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				if (current == null || current.Group.Kind != GroupKind.Clan)
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				int limit = GroupRules.MemberLimitOf(current.Group);
				if (current.MemberIDs.Count >= limit)
				{
					return Result.Fail(ErrorCodes.GroupFull, new { Max = limit });
				}

				string? error = await Database.GroupStore.AddClanMember(db, groupID, me);
				if (error != null)
				{
					return Result.Fail(error, error == ErrorCodes.GroupFull ? new { Max = limit } : null);
				}

				await Database.GroupStore.RemoveInvite(db, groupID, me);
				group = (await Database.Chat.GetGroup(db, groupID))!;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupMemberAdd, groupID, new { user_id = me, via = "invite" });
			}
			finally
			{
				gate.Release();
			}

			RealtimeNames.PublishClan(me, new ClanRef { Id = groupID, Tag = group.Group.Tag! });
			Group wire = RealtimeHub.ToWireGroup(group, names);
			await RealtimeOut.User(me).GroupCreate(new GroupEvent { Group = wire });
			await RealtimeOut.User(me).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Accepted });
			await RealtimeOut.Users(group.MemberIDs.Where(id => id != me)).GroupUpdate(new GroupEvent { Group = wire });
			return Result.Success();
		}

		public static async Task<Result<Empty>> DeclineInviteAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				if (!await Database.GroupStore.RemoveInvite(db, groupID, me))
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupInviteDecline, groupID, new { user_id = me });
			}

			await RealtimeOut.User(me).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Declined });
			return Result.Success();
		}

		// The owner moves a member between member and officer
		public static async Task<Result<Empty>> SetRankAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, Int64 userID, SetRankRequest request)
		{
			if (request.Rank is not (GroupRank.Member or GroupRank.Officer))
			{
				return Result.Invalid("rank");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				Failure? refused = CheckClan(current, caller, GroupRank.Owner, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				if (!current!.MemberIDs.Contains(userID))
				{
					return Result.NotFound("user");
				}
				if (!GroupRules.CanSetRank(current.RankOf(caller.Me), current.RankOf(userID)))
				{
					return Result.Fail(ErrorCodes.GroupNotOwner);
				}
				if (current.RankOf(userID) == request.Rank)
				{
					return Result.Success();
				}

				await Database.GroupStore.SetRank(db, groupID, userID, request.Rank!.Value);
				group = (await Database.Chat.GetGroup(db, groupID))!;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupRank, groupID, new { user_id = userID, rank = request.Rank.Value.ToString().ToLowerInvariant() });
			}
			finally
			{
				gate.Release();
			}

			await RealtimeOut.Users(group.MemberIDs).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success();
		}

		// The owner hands the clan to another member and becomes an officer
		public static async Task<Result<Empty>> TransferAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, TransferOwnerRequest request)
		{
			Int64 me = caller.Me;
			if (request.UserId <= 0 || request.UserId == me)
			{
				return Result.Invalid("user_id");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				Failure? refused = CheckClan(current, caller, GroupRank.Owner, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				if (!current!.MemberIDs.Contains(request.UserId))
				{
					return Result.NotFound("user");
				}

				if (!await Database.GroupStore.TransferOwnership(db, groupID, me, request.UserId))
				{
					return Result.Fail(ErrorCodes.GroupNotOwner);
				}
				group = (await Database.Chat.GetGroup(db, groupID))!;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupTransfer, groupID, new { from = me, to = request.UserId });
			}
			finally
			{
				gate.Release();
			}

			await RealtimeOut.Users(group.MemberIDs).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success();
		}

		// Clan: the owner or groups.manage. Staff group: groups.manage. A friend group chat ends when its last member leaves.
		public static async Task<Result<Empty>> DisbandAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID)
		{
			Database.GroupInfo group;
			IReadOnlyList<long> audience;
			List<long> invitees;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				if (current == null)
				{
					return Result.Fail(ErrorCodes.GroupNotMember);
				}
				if (current.Group.Kind == GroupKind.Chat)
				{
					return Result.Invalid("kind");
				}
				if (current.Group.Kind == GroupKind.Staff)
				{
					if (!caller.Manage)
					{
						return Result.Forbidden(Permissions.GroupsManage);
					}
				}
				else if (CheckClan(current, caller, GroupRank.Owner, allowManage: true) is Failure refused)
				{
					return refused;
				}

				group = current;
				audience = GroupAudience.Of(group);
				invitees = (await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupID).Select(i => i.UserID).ToListAsync()).ToList();
				await Database.GroupStore.Disband(db, groupID);
				await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupDisband, groupID, new { kind = group.Group.Kind.ToString().ToLowerInvariant(), name = group.Group.Name, tag = group.Group.Tag, members = group.MemberIDs.Count });
			}
			finally
			{
				gate.Release();
			}

			if (group.Group.Kind == GroupKind.Clan)
			{
				foreach (long userID in group.MemberIDs)
				{
					RealtimeNames.PublishClan(userID, null);
				}
			}
			await RealtimeOut.Users(audience).GroupRemoved(new GroupRemovedEvent { GroupId = groupID, Reason = GroupRemovedReason.Removed });
			await RealtimeOut.Users(invitees).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = GroupInviteRemovedReason.Revoked });
			return Result.Success();
		}

		// groups.manage only: any kind of group
		public static async Task<Result<Empty>> SetMemberLimitAsync(IDbContextFactory<AppDbContext> dbFactory, GroupCaller caller, Int64 groupID, MemberLimitRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}
			if (request.MemberLimit is not int limit || !GroupRules.IsValidMemberLimit(limit))
			{
				return Result.Invalid("member_limit");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = GroupActions.GroupLock(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await Database.Chat.GetGroup(db, groupID);
				if (current == null)
				{
					return Result.NotFound("group");
				}

				// friend group chats keep the limit of the service, and a limit never drops under the members already there
				if (current.Group.Kind == GroupKind.Chat || current.MemberIDs.Count > limit || !await Database.GroupStore.SetMemberLimit(db, groupID, limit))
				{
					return Result.Invalid("member_limit");
				}
				group = (await Database.Chat.GetGroup(db, groupID))!;
				names = await RealtimeHub.NamesAsync(db, group.MemberIDs);
				if (group.Group.Kind != GroupKind.Chat)
				{
					await GroupAudit.LogAsync(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { member_limit = new { before = GroupRules.MemberLimitOf(current.Group), after = limit } });
				}
			}
			finally
			{
				gate.Release();
			}

			await RealtimeOut.Users(GroupAudience.Of(group)).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(group, names) });
			return Result.Success();
		}

		// Sends GroupInviteRemove expired to the invitees whose invite ran out, called on the reconcile tick
		public static async Task ExpireInvitesAsync(IDbContextFactory<AppDbContext> dbFactory)
		{
			List<ChatGroupInvite> expired;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				expired = await Database.GroupStore.TakeExpiredInvites(db, DateTime.UtcNow);
			}
			Database.ModerationActor system = new() { Kind = AuditActorKinds.Automation, Name = "system:group_invites", Source = ModerationSources.Realtime };
			foreach (ChatGroupInvite invite in expired)
			{
				await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
				{
					await GroupAudit.LogAsync(db, system, ModerationActions.GroupInviteExpire, invite.GroupID, new { user_id = invite.UserID, invited_by = invite.InvitedBy });
				}
				await RealtimeOut.User(invite.UserID).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = invite.GroupID, Reason = GroupInviteRemovedReason.Expired });
			}
		}

		// The clan must exist and be one, then the caller needs the rank. A member below the rank is not_officer or not_owner, a stranger not_member.
		internal static Failure? CheckClan(Database.GroupInfo? group, GroupCaller caller, GroupRank needed, bool allowManage)
		{
			if (group == null)
			{
				return Result.Fail(ErrorCodes.GroupNotMember);
			}
			if (group.Group.Kind != GroupKind.Clan)
			{
				return Result.Invalid("kind");
			}
			if (allowManage && caller.Manage)
			{
				return null;
			}
			if (!group.MemberIDs.Contains(caller.Me))
			{
				return Result.Fail(ErrorCodes.GroupNotMember);
			}
			if (group.RankOf(caller.Me) >= needed)
			{
				return null;
			}
			return Result.Fail(needed == GroupRank.Owner ? ErrorCodes.GroupNotOwner : ErrorCodes.GroupNotOfficer);
		}

		internal static GroupInvite ToWireInvite(ChatGroupInvite invite, ChatGroup group, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new()
		{
			GroupId = group.ID,
			Name = group.Name ?? String.Empty,
			Tag = group.Tag ?? String.Empty,
			InvitedBy = RealtimeMembers.Of(invite.InvitedBy, names),
			ExpiresAt = invite.ExpiresAt
		};

		private static IReadOnlySet<string> ReservedTagKeys() => GroupRules.ReservedTagKeys(StaffRoles.Catalog.Roles.Values.Select(r => (r.Name, r.Tag)));

		private static Failure? TagTextRefusal(string tag) => TextRules.TextChecks.NameRefusal(tag);
	}
}
