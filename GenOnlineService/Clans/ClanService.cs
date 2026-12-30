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
	// A player's own clan page: the clan with its members, and for who may invite the open invites and the friends still to invite; without a
	// clan the invites received. Names holds everyone listed
	public sealed record ClanOverview(Database.GroupInfo? Clan, List<ChatGroupMember> Members, List<ChatGroupInvite> Sent, List<long> Invitable, List<Database.GroupStore.OpenInvite> Received,
		Dictionary<long, (string Name, int Tag)> Names);

	public sealed class ClanService
	{
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly GroupRepository m_groups;
		private readonly GroupChanges m_changes;
		private readonly Identity.UserRepository m_users;
		private readonly Names.DisplayNameRepository m_names;
		private readonly SocialRepository m_social;
		private readonly TextRules.TextRuleService m_textRules;
		private readonly GroupLocks m_locks;
		private readonly IGroupNotices m_notices;
		private readonly SanctionRepository m_sanctions;

		public ClanService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, Names.LiveNames liveNames, GroupRepository groups, GroupChanges changes, Identity.UserRepository users, Names.DisplayNameRepository names, SocialRepository social, TextRules.TextRuleService textRules, GroupLocks locks, IGroupNotices notices, SanctionRepository sanctions)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_sanctions = sanctions;
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_groups = groups;
			m_changes = changes;
			m_users = users;
			m_names = names;
			m_social = social;
			m_textRules = textRules;
			m_locks = locks;
			m_notices = notices;
		}

		public async Task<long?> ClanIdOfAsync(long userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_groups.ClanOf(db, userID);
		}

		public async Task<Database.GroupInfo?> ClanOfAsync(long userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await ClanOfAsync(db, userID);
		}

		private async Task<Database.GroupInfo?> ClanOfAsync(AppDbContext db, long userID)
		{
			long? clanID = await m_groups.ClanOf(db, userID);
			return clanID == null ? null : await m_groups.GetGroup(db, clanID.Value);
		}

		// The invites the player can still answer, none while they are in a clan
		public async Task<int> OpenInviteCountAsync(long userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_groups.ClanOf(db, userID) != null ? 0 : await m_groups.OpenInviteCountOf(db, userID, DateTime.UtcNow);
		}

		public async Task<ClanOverview> OverviewAsync(long userID)
		{
			DateTime now = DateTime.UtcNow;
			List<ChatGroupMember> members = new();
			List<ChatGroupInvite> sent = new();
			List<Database.GroupStore.OpenInvite> received = new();
			List<long> invitable = new();
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Database.GroupInfo? clan = await ClanOfAsync(db, userID);
			List<long> everyone = new();
			if (clan != null)
			{
				members = await m_groups.MembersOf(db, clan.Group.ID);
				everyone.AddRange(members.Select(m => m.UserID));
				if (GroupRules.CanInvite(clan.RankOf(userID)))
				{
					sent = await m_groups.OpenInvitesOf(db, clan.Group.ID, now);
					everyone.AddRange(sent.Select(i => i.UserID));
					HashSet<long> friends = await m_social.GetFriends(db, userID);
					HashSet<long> blocked = await m_social.BlockedEitherWay(db, userID);
					HashSet<long> inAClan = await m_groups.UsersInAClan(db, friends);
					HashSet<long> invited = sent.Select(i => i.UserID).ToHashSet();
					invitable = friends.Where(f => !blocked.Contains(f) && !inAClan.Contains(f) && !invited.Contains(f)).ToList();
					everyone.AddRange(invitable);
				}
			}
			else
			{
				received = await m_groups.GetInvitesOf(db, userID, now);
				everyone.AddRange(received.Select(r => r.Invite.InvitedBy));
			}
			return new ClanOverview(clan, members, sent, invitable, received, await m_names.GetBulk(db, everyone.Distinct().ToList()));
		}

		public async Task<Result<CreateGroupResponse>> CreateAsync(GroupCaller caller, CreateGroupRequest request)
		{
			if (!m_staffRoles.HasPermission(caller.Me, Permissions.ClansCreate))
			{
				return Result.Forbidden(Permissions.ClansCreate);
			}
			return await CreateCoreAsync(caller, caller.Me, request);
		}

		// Staff with groups.manage found a clan for another player, who must meet every rule a player founding a clan meets
		public async Task<Result<CreateGroupResponse>> CreateForAsync(GroupCaller caller, Int64 owner, CreateGroupRequest request)
		{
			if (!caller.Manage)
			{
				return Result.Forbidden(Permissions.GroupsManage);
			}
			if (owner <= 0)
			{
				return Result.Invalid("owner_id");
			}
			return await CreateCoreAsync(caller, owner, request);
		}

		// The reserved tag and account age bypasses follow the caller, the mute, ban and clan slot follow the owner
		private async Task<Result<CreateGroupResponse>> CreateCoreAsync(GroupCaller caller, Int64 me, CreateGroupRequest request)
		{
			if (request.Name == null || !GroupService.IsValidGroupName(request.Name))
			{
				return Result.Invalid("name");
			}
			if (m_textRules.Current.NameRefusal(request.Name) is Failure nameRefused)
			{
				return nameRefused;
			}
			if (!GroupRules.IsValidDescription(request.Description))
			{
				return Result.Invalid("description");
			}
			if (GroupRules.CheckTag(request.Tag, ReservedTagKeys(), m_staffRoles.HasPermission(caller.Me, Permissions.ClansTagsUnrestricted), TagTextRefusal) is Failure tagRefused)
			{
				return tagRefused;
			}

			Database.GroupStore.ClanResult created;
			Dictionary<long, (string Name, int Tag)> names;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				DateTime? createdAt = (await m_users.Find(db, me))?.CreatedAt;
				if (createdAt == null)
				{
					return Result.NotFound("user");
				}
				if (!m_staffRoles.HasPermission(caller.Me, Permissions.ClansAgeUnrestricted) && GroupRules.CheckAccountAge(createdAt.Value, DateTime.UtcNow, GroupRules.ClanMinAccountAgeDays) is Failure tooNew)
				{
					return tooNew;
				}
				if (await m_sanctions.GetActiveMute(db, me) is Sanction mute)
				{
					return RealtimeHub.MutedFailure(mute);
				}
				if (await m_sanctions.GetActivePlayBan(db, me) != null)
				{
					return Result.Fail(ErrorCodes.ModerationBanned);
				}

				created = await m_changes.CreateClan(db, me, request.Name, request.Tag!, request.Description ?? String.Empty, GroupRules.ClanMaxMembers);
				if (created.Group == null)
				{
					return Result.Fail(created.Error!);
				}
				names = await m_liveNames.OfAsync(db, created.Group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupCreate, created.Group.Group.ID, me == caller.Me ? new { kind = "clan", name = request.Name, tag = request.Tag } : new { kind = "clan", name = request.Name, tag = request.Tag, owner = me });
			}

			Database.GroupInfo group = created.Group;
			m_notices.ClanChanged(me, new ClanRef { Id = group.Group.ID, Tag = group.Group.Tag! });
			await m_notices.CreatedAsync([me], group, names);
			return Result.Success(new CreateGroupResponse { GroupId = group.Group.ID });
		}

		// Owner or groups.manage. A missing field keeps the stored value, an empty description clears it.
		public async Task<Result<Empty>> UpdateAsync(GroupCaller caller, Int64 groupID, UpdateClanRequest request)
		{
			Int64 me = caller.Me;
			string? description = request.Description.HasValue ? request.Description.Value ?? String.Empty : null;
			if (request.Name == null && request.Tag == null && description == null)
			{
				return Result.Invalid("name");
			}
			if (request.Name != null)
			{
				if (!GroupService.IsValidGroupName(request.Name))
				{
					return Result.Invalid("name");
				}
				if (m_textRules.Current.NameRefusal(request.Name) is Failure nameRefused)
				{
					return nameRefused;
				}
			}
			if (description != null && description.Length > 0 && !GroupRules.IsValidDescription(description))
			{
				return Result.Invalid("description");
			}
			if (request.Tag != null && GroupRules.CheckTag(request.Tag, ReservedTagKeys(), m_staffRoles.HasPermission(me, Permissions.ClansTagsUnrestricted), TagTextRefusal) is Failure tagRefused)
			{
				return tagRefused;
			}

			Database.GroupInfo group;
			Database.GroupInfo before;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				Failure? denied = CheckClan(current, caller, GroupRank.Owner, allowManage: true);
				if (denied != null)
				{
					return denied.Value;
				}
				before = current!;

				string? tag = request.Tag == before.Group.Tag ? null : request.Tag;
				string? name = request.Name == before.Group.Name ? null : request.Name;
				string? error = await m_changes.UpdateClan(db, groupID, name, tag, description);
				if (error != null)
				{
					return Result.Fail(error);
				}

				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { before = new { name = before.Group.Name, tag = before.Group.Tag, description = before.Group.Description }, after = new { name = group.Group.Name, tag = group.Group.Tag, description = group.Group.Description } });
			}
			finally
			{
				gate.Release();
			}

			if (group.Group.Tag != before.Group.Tag)
			{
				foreach (long userID in group.MemberIDs)
				{
					m_notices.ClanChanged(userID, new ClanRef { Id = groupID, Tag = group.Group.Tag! });
				}
			}
			await m_notices.UpdatedAsync(group.MemberIDs, group, names);
			return Result.Success();
		}

		// Officers and the owner invite any player who is in no clan, the invitee accepts. A player already invited keeps the invite they have.
		public async Task<Result<Empty>> InviteAsync(GroupCaller caller, Int64 groupID, AddGroupMembersRequest request)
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
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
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

				Dictionary<long, (string Name, int Tag)> known = await m_names.GetBulk(db, invitees);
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
				HashSet<long> alreadyInvited = await m_groups.OpenInviteTargets(db, groupID, now);
				if (GroupRules.CheckInvites(await m_social.BlockedEitherWay(db, me), await m_social.GetFriends(db, me), await m_groups.UsersInAClan(db, invitees), alreadyInvited, alreadyInvited.Count, GroupRules.ClanMaxOpenInvites, invitees) is Failure invalid)
				{
					return invalid;
				}

				Database.GroupStore.InviteResult made = await m_changes.AddInvites(db, groupID, me, invitees, now, GroupRules.ClanMaxOpenInvites);
				if (made.Error != null)
				{
					return Result.Fail(made.Error, made.Max > 0 ? new { Max = made.Max } : null);
				}
				created = made.Created;
				names = await m_liveNames.OfAsync(db, [me]);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupInvite, groupID, new { user_ids = created.Select(i => i.UserID).ToArray() });
			}
			finally
			{
				gate.Release();
			}

			foreach (ChatGroupInvite invite in created)
			{
				await m_notices.InvitedAsync(invite, group.Group, names);
			}
			return Result.Success();
		}

		public async Task<Result<Empty>> RevokeInviteAsync(GroupCaller caller, Int64 groupID, Int64 userID)
		{
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				Failure? refused = CheckClan(await m_groups.GetGroup(db, groupID), caller, GroupRank.Officer, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				if (!await m_groups.RemoveInvite(db, groupID, userID))
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupInviteRevoke, groupID, new { user_id = userID });
			}

			await m_notices.InviteRemovedAsync([userID], groupID, GroupInviteRemovedReason.Revoked);
			return Result.Success();
		}

		public async Task<Result<Empty>> AcceptInviteAsync(GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				if (await m_groups.GetOpenInvite(db, groupID, me, DateTime.UtcNow) == null)
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}

				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				if (current == null || current.Group.Kind != GroupKind.Clan)
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				int limit = GroupRules.MemberLimitOf(current.Group);
				if (current.MemberIDs.Count >= limit)
				{
					return Result.Fail(ErrorCodes.GroupFull, new { Max = limit });
				}

				string? error = await m_changes.AddClanMember(db, groupID, me);
				if (error != null)
				{
					return Result.Fail(error, error == ErrorCodes.GroupFull ? new { Max = limit } : null);
				}

				await m_groups.RemoveInvite(db, groupID, me);
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupMemberAdd, groupID, new { user_id = me, via = "invite" });
			}
			finally
			{
				gate.Release();
			}

			m_notices.ClanChanged(me, new ClanRef { Id = groupID, Tag = group.Group.Tag! });
			await m_notices.CreatedAsync([me], group, names);
			await m_notices.InviteRemovedAsync([me], groupID, GroupInviteRemovedReason.Accepted);
			await m_notices.UpdatedAsync(group.MemberIDs.Where(id => id != me), group, names);
			return Result.Success();
		}

		public async Task<Result<Empty>> DeclineInviteAsync(GroupCaller caller, Int64 groupID)
		{
			Int64 me = caller.Me;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				if (!await m_groups.RemoveInvite(db, groupID, me))
				{
					return Result.Fail(ErrorCodes.GroupInviteMissing);
				}
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupInviteDecline, groupID, new { user_id = me });
			}

			await m_notices.InviteRemovedAsync([me], groupID, GroupInviteRemovedReason.Declined);
			return Result.Success();
		}

		// The owner moves a member between member and officer
		public async Task<Result<Empty>> SetRankAsync(GroupCaller caller, Int64 groupID, Int64 userID, SetRankRequest request)
		{
			if (request.Rank is not (GroupRank.Member or GroupRank.Officer))
			{
				return Result.Invalid("rank");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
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

				await m_groups.SetRank(db, groupID, userID, request.Rank!.Value);
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupRank, groupID, new { user_id = userID, rank = request.Rank.Value.ToString().ToLowerInvariant() });
			}
			finally
			{
				gate.Release();
			}

			await m_notices.UpdatedAsync(group.MemberIDs, group, names);
			return Result.Success();
		}

		// The owner hands the clan to another member and becomes an officer
		public async Task<Result<Empty>> TransferAsync(GroupCaller caller, Int64 groupID, TransferOwnerRequest request)
		{
			Int64 me = caller.Me;
			if (request.UserId <= 0 || request.UserId == me)
			{
				return Result.Invalid("user_id");
			}

			Database.GroupInfo group;
			Dictionary<long, (string Name, int Tag)> names;
			SemaphoreSlim gate = m_locks.Of(groupID);
			await gate.WaitAsync();
			try
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
				Database.GroupInfo? current = await m_groups.GetGroup(db, groupID);
				Failure? refused = CheckClan(current, caller, GroupRank.Owner, allowManage: false);
				if (refused != null)
				{
					return refused.Value;
				}
				if (!current!.MemberIDs.Contains(request.UserId))
				{
					return Result.NotFound("user");
				}

				if (!await m_changes.TransferOwnership(db, groupID, me, request.UserId))
				{
					return Result.Fail(ErrorCodes.GroupNotOwner);
				}
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupTransfer, groupID, new { from = me, to = request.UserId });
			}
			finally
			{
				gate.Release();
			}

			await m_notices.UpdatedAsync(group.MemberIDs, group, names);
			return Result.Success();
		}

		// Clan: the owner or groups.manage. Staff group: groups.manage. A friend group chat ends when its last member leaves.
		public async Task<Result<Empty>> DisbandAsync(GroupCaller caller, Int64 groupID)
		{
			Database.GroupInfo group;
			IReadOnlyList<long> audience;
			List<long> invitees;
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
				audience = GroupAudience.Of(m_staffRoles, group);
				invitees = await m_groups.InviteTargets(db, groupID);
				await m_changes.Disband(db, groupID);
				await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupDisband, groupID, new { kind = group.Group.Kind.ToString().ToLowerInvariant(), name = group.Group.Name, tag = group.Group.Tag, members = group.MemberIDs.Count });
			}
			finally
			{
				gate.Release();
			}

			if (group.Group.Kind == GroupKind.Clan)
			{
				foreach (long userID in group.MemberIDs)
				{
					m_notices.ClanChanged(userID, null);
				}
			}
			await m_notices.RemovedAsync(audience, groupID, GroupRemovedReason.Removed);
			await m_notices.InviteRemovedAsync(invitees, groupID, GroupInviteRemovedReason.Revoked);
			return Result.Success();
		}

		// groups.manage only: any kind of group
		public async Task<Result<Empty>> SetMemberLimitAsync(GroupCaller caller, Int64 groupID, MemberLimitRequest request)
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

				// friend group chats keep the limit of the service, and a limit never drops under the members already there
				if (current.Group.Kind == GroupKind.Chat || current.MemberIDs.Count > limit || !await m_changes.SetMemberLimit(db, groupID, limit))
				{
					return Result.Invalid("member_limit");
				}
				group = (await m_groups.GetGroup(db, groupID))!;
				names = await m_liveNames.OfAsync(db, group.MemberIDs);
				if (group.Group.Kind != GroupKind.Chat)
				{
					await m_audit.LogGroupAction(db, caller.Actor, ModerationActions.GroupUpdate, groupID, new { member_limit = new { before = GroupRules.MemberLimitOf(current.Group), after = limit } });
				}
			}
			finally
			{
				gate.Release();
			}

			await m_notices.UpdatedAsync(GroupAudience.Of(m_staffRoles, group), group, names);
			return Result.Success();
		}

		// Sends GroupInviteRemove expired to the invitees whose invite ran out, called on the reconcile tick
		public async Task ExpireInvitesAsync()
		{
			List<ChatGroupInvite> expired;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				expired = await m_groups.TakeExpiredInvites(db, DateTime.UtcNow);
			}
			Database.ModerationActor system = new() { Kind = AuditActorKinds.Automation, Name = "system:group_invites", Source = ModerationSources.Realtime };
			foreach (ChatGroupInvite invite in expired)
			{
				await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
				{
					await m_audit.LogGroupAction(db, system, ModerationActions.GroupInviteExpire, invite.GroupID, new { user_id = invite.UserID, invited_by = invite.InvitedBy });
				}
				await m_notices.InviteRemovedAsync([invite.UserID], invite.GroupID, GroupInviteRemovedReason.Expired);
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

		private IReadOnlySet<string> ReservedTagKeys() => GroupRules.ReservedTagKeys(m_staffRoles.Catalog.Roles.Values.Select(r => (r.Name, r.Tag)));

		private Failure? TagTextRefusal(string tag) => m_textRules.Current.NameRefusal(tag);
	}
}
