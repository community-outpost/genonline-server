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
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// What a clan operation stores, audits and tells, and that a refused one does none of it
[Collection(AdminAreaCollection.Name)]
public class ClanActionTests
{
	private static GroupCaller Caller(long id, bool manage = false) => new(id, new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = id, Name = $"user:{id}", Source = ModerationSources.Api }, manage);

	private static void Befriend(AppDbContext db, long one, long other) =>
		db.Friendships.Add(new Friendship { UserIdLow = Math.Min(one, other), UserIdHigh = Math.Max(one, other), CreatedAt = DateTime.UtcNow });

	private static Task<string[]> Audited(AppDbContext db, long group) =>
		db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.Group && e.TargetID == group).OrderBy(e => e.ID).Select(e => e.Action).ToArrayAsync();

	private static (string, string)[] Take(List<(string Group, string Method, object? Event)> sent)
	{
		(string, string)[] told = sent.Select(s => (s.Group, s.Method)).ToArray();
		sent.Clear();
		return told;
	}

	private static async Task<long> Clan(AppDbContext db, long owner, string name, string tag, params long[] members)
	{
		Database.GroupStore.ClanResult created = await ProbeServices.GroupChanges.CreateClan(db, owner, name, tag, "About us", 25);
		Assert.Null(created.Error);
		foreach (long member in members)
		{
			Assert.Null(await ProbeServices.GroupChanges.AddClanMember(db, created.Group!.Group.ID, member));
		}
		return created.Group!.Group.ID;
	}

	private static async Task<string> Stored(AppDbContext db) => JsonSerializer.Serialize(new
	{
		Groups = await db.ChatGroups.AsNoTracking().OrderBy(g => g.ID).ToListAsync(),
		Members = await db.ChatGroupMembers.AsNoTracking().OrderBy(m => m.ID).ToListAsync(),
		Invites = await db.ChatGroupInvites.AsNoTracking().OrderBy(i => i.GroupID).ThenBy(i => i.UserID).ToListAsync(),
		Audit = await db.AuditLog.CountAsync()
	});

	private static string Users(params long[] ids) => String.Join(",", ids.Select(RealtimeGroups.User));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedClanOperationStoresNothingAndTellsNobody(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long owner = await LiveControlsRoomProbeTests.AddUser(db, "Leader", 3101);
		long officer = await LiveControlsRoomProbeTests.AddUser(db, "Second", 3102);
		long member = await LiveControlsRoomProbeTests.AddUser(db, "Recruit", 3103);
		long stranger = await LiveControlsRoomProbeTests.AddUser(db, "Drifter", 3104);
		long rival = await LiveControlsRoomProbeTests.AddUser(db, "Rival", 3105);
		await ProbeServices.Roles.RunAsync(db);
		long clan = await Clan(db, owner, "Raiders", "RDR", officer, member);
		await ProbeServices.GroupRows.SetRank(db, clan, officer, GroupRank.Officer);
		await Clan(db, rival, "Others", "OTH");
		(ClanService clans, GroupService groups, StaffGroupService staffGroups) = ProbeServices.GroupServices(new ProbeFactory(probe));
		string before = await Stored(db);

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Assert.Equal(ErrorCodes.GroupNotOwner, (await clans.UpdateAsync(Caller(officer), clan, new UpdateClanRequest { Name = "Mine" })).Code);
			Assert.Equal(ErrorCodes.ClanTagTaken, (await clans.UpdateAsync(Caller(owner), clan, new UpdateClanRequest { Tag = "OTH" })).Code);
			Assert.Equal(ErrorCodes.GroupNotOfficer, (await clans.InviteAsync(Caller(member), clan, new AddGroupMembersRequest { UserIds = [stranger] })).Code);
			Assert.Equal(ErrorCodes.GroupNotMember, (await clans.InviteAsync(Caller(stranger), clan, new AddGroupMembersRequest { UserIds = [rival] })).Code);
			Assert.Equal(ErrorCodes.ClanInviteNotFriends, (await clans.InviteAsync(Caller(owner), clan, new AddGroupMembersRequest { UserIds = [stranger] })).Code);
			Assert.Equal(ErrorCodes.GroupInviteMissing, (await clans.AcceptInviteAsync(Caller(stranger), clan)).Code);
			Assert.Equal(ErrorCodes.GroupInviteMissing, (await clans.RevokeInviteAsync(Caller(officer), clan, stranger)).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await clans.SetRankAsync(Caller(officer), clan, member, new SetRankRequest { Rank = GroupRank.Officer })).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await clans.TransferAsync(Caller(officer), clan, new TransferOwnerRequest { UserId = member })).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await clans.DisbandAsync(Caller(officer), clan)).Code);
			Assert.Equal(ErrorCodes.GroupNotOfficer, (await groups.RemoveMemberAsync(Caller(member), clan, officer)).Code);
			Assert.Equal(ErrorCodes.GroupNotMember, (await groups.RemoveMemberAsync(Caller(stranger), clan, stranger)).Code);

			Assert.Empty(sent);
			Assert.Equal(before, await Stored(db));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAllowedClanOperationIsStoredAuditedAndToldToItsAudience(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long owner = await LiveControlsRoomProbeTests.AddUser(db, "Leader", 3101);
		long member = await LiveControlsRoomProbeTests.AddUser(db, "Recruit", 3103);
		long joiner = await LiveControlsRoomProbeTests.AddUser(db, "Joiner", 3104);
		await ProbeServices.Roles.RunAsync(db);
		// a clan invite goes to friends of the inviter only
		db.Friendships.Add(new Friendship { UserIdLow = Math.Min(owner, joiner), UserIdHigh = Math.Max(owner, joiner), CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		long clan = await Clan(db, owner, "Raiders", "RDR", member);
		(ClanService clans, GroupService groups, StaffGroupService staffGroups) = ProbeServices.GroupServices(new ProbeFactory(probe));

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		(string, string)[] Told()
		{
			(string, string)[] told = sent.Select(s => (s.Group, s.Method)).ToArray();
			sent.Clear();
			return told;
		}
		try
		{
			Assert.True((await clans.UpdateAsync(Caller(owner), clan, new UpdateClanRequest { Tag = "NEW" })).Ok);
			Assert.Equal("NEW", (await db.ChatGroups.AsNoTracking().SingleAsync(g => g.ID == clan)).Tag);
			Assert.Equal(("NEW", "NEW"), (ProbeServices.ClanTags.Of(owner)?.Tag, ProbeServices.ClanTags.Of(member)?.Tag));
			Assert.Equal([(Users(owner, member), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await clans.InviteAsync(Caller(owner), clan, new AddGroupMembersRequest { UserIds = [joiner] })).Ok);
			Assert.Equal([(Users(joiner), nameof(IRealtimeClient.GroupInviteCreate))], Told());

			Assert.True((await clans.AcceptInviteAsync(Caller(joiner), clan)).Ok);
			Assert.Equal("NEW", ProbeServices.ClanTags.Of(joiner)?.Tag);
			Assert.Empty(await db.ChatGroupInvites.AsNoTracking().ToListAsync());
			Assert.Equal([(Users(joiner), nameof(IRealtimeClient.GroupCreate)), (Users(joiner), nameof(IRealtimeClient.GroupInviteRemove)), (Users(owner, member), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await groups.RemoveMemberAsync(Caller(owner), clan, member)).Ok);
			Assert.Null(ProbeServices.ClanTags.Of(member));
			Assert.Equal([(Users(member), nameof(IRealtimeClient.GroupRemoved)), (Users(owner, joiner), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await clans.DisbandAsync(Caller(owner), clan)).Ok);
			Assert.Null(ProbeServices.ClanTags.Of(owner));
			Assert.False(await db.ChatGroups.AnyAsync(g => g.ID == clan));
			Assert.Equal([(Users(owner, joiner), nameof(IRealtimeClient.GroupRemoved))], Told());

			Assert.Equal([ModerationActions.GroupUpdate, ModerationActions.GroupInvite, ModerationActions.GroupMemberAdd, ModerationActions.GroupMemberRemove, ModerationActions.GroupDisband],
				await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.Group && e.TargetID == clan).OrderBy(e => e.ID).Select(e => e.Action).ToArrayAsync());
		}
		finally
		{
			RealtimeOut.Initialize(null!);
			foreach (long user in new[] { owner, member, joiner })
			{
				ProbeServices.ClanTags.Set(user, null);
			}
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task RanksInvitesTheLimitAndLeavingAreStoredAuditedAndTold(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long owner = await LiveControlsRoomProbeTests.AddUser(db, "Leader", 3101);
		long heir = await LiveControlsRoomProbeTests.AddUser(db, "Second", 3102);
		long joiner = await LiveControlsRoomProbeTests.AddUser(db, "Joiner", 3104);
		await ProbeServices.Roles.RunAsync(db);
		Befriend(db, owner, joiner);
		await db.SaveChangesAsync();
		long clan = await Clan(db, owner, "Raiders", "RDR", heir);
		(ClanService clans, GroupService groups, StaffGroupService staffGroups) = ProbeServices.GroupServices(new ProbeFactory(probe));

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			(string, string)[] updated = [(Users(owner, heir), nameof(IRealtimeClient.GroupUpdate))];
			Assert.True((await clans.SetRankAsync(Caller(owner), clan, heir, new SetRankRequest { Rank = GroupRank.Officer })).Ok);
			Assert.Equal(updated, Take(sent));
			Assert.True((await clans.SetRankAsync(Caller(owner), clan, heir, new SetRankRequest { Rank = GroupRank.Officer })).Ok);
			Assert.Empty(sent);

			Assert.True((await clans.TransferAsync(Caller(owner), clan, new TransferOwnerRequest { UserId = heir })).Ok);
			Assert.Equal(updated, Take(sent));
			Assert.Equal(heir, (await db.ChatGroups.AsNoTracking().SingleAsync(g => g.ID == clan)).OwnerID);

			Assert.Equal(ErrorCodes.Forbidden, (await clans.SetMemberLimitAsync(Caller(heir), clan, new MemberLimitRequest { MemberLimit = 30 })).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await clans.SetMemberLimitAsync(Caller(heir, manage: true), clan, new MemberLimitRequest { MemberLimit = 1 })).Code);
			Assert.Empty(sent);
			Assert.True((await clans.SetMemberLimitAsync(Caller(heir, manage: true), clan, new MemberLimitRequest { MemberLimit = 30 })).Ok);
			Assert.Equal(updated, Take(sent));

			// the officer invites a friend, who declines; a second invite runs out
			var invite = new AddGroupMembersRequest { UserIds = [joiner] };
			Assert.True((await clans.InviteAsync(Caller(owner), clan, invite)).Ok);
			Assert.True((await clans.DeclineInviteAsync(Caller(joiner), clan)).Ok);
			(string, string)[] invitedAndGone = [(Users(joiner), nameof(IRealtimeClient.GroupInviteCreate)), (Users(joiner), nameof(IRealtimeClient.GroupInviteRemove))];
			Assert.Equal(invitedAndGone, Take(sent));
			Assert.True((await clans.InviteAsync(Caller(owner), clan, invite)).Ok);
			await clans.ExpireInvitesAsync();
			Assert.Equal([invitedAndGone[0]], Take(sent));
			await db.ChatGroupInvites.ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
			await clans.ExpireInvitesAsync();
			Assert.Equal(GroupInviteRemovedReason.Expired, ((GroupInviteRemoveEvent)sent.Single().Event!).Reason);
			Assert.Equal([invitedAndGone[1]], Take(sent));

			// the owner leaving hands the clan on, and the last one out ends it with its open invites
			Assert.True((await clans.InviteAsync(Caller(owner), clan, invite)).Ok);
			sent.Clear();
			Assert.True((await groups.RemoveMemberAsync(Caller(heir), clan, heir)).Ok);
			Assert.Equal([(Users(heir), nameof(IRealtimeClient.GroupRemoved)), (Users(owner), nameof(IRealtimeClient.GroupUpdate))], Take(sent));
			Assert.Equal(owner, (await db.ChatGroups.AsNoTracking().SingleAsync(g => g.ID == clan)).OwnerID);
			Assert.True((await groups.RemoveMemberAsync(Caller(owner), clan, owner)).Ok);
			Assert.Equal([(Users(owner), nameof(IRealtimeClient.GroupRemoved)), (Users(joiner), nameof(IRealtimeClient.GroupInviteRemove))], Take(sent));
			Assert.False(await db.ChatGroups.AnyAsync(g => g.ID == clan));

			Assert.Equal([ModerationActions.GroupRank, ModerationActions.GroupTransfer, ModerationActions.GroupUpdate, ModerationActions.GroupInvite, ModerationActions.GroupInviteDecline, ModerationActions.GroupInvite,
				ModerationActions.GroupInviteExpire, ModerationActions.GroupInvite, ModerationActions.GroupMemberRemove, ModerationActions.GroupMemberRemove, ModerationActions.GroupDisband], await Audited(db, clan));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
			ProbeServices.ClanTags.Set(owner, null);
			ProbeServices.ClanTags.Set(heir, null);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStaffGroupReachesItsMembersAndTheHoldersOfItsRoles(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long chief = await LiveControlsRoomProbeTests.AddUser(db, "Chief", 3101, StaffRoles.Admin);
		long warden = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 3102, StaffRoles.Moderator);
		long guest = await LiveControlsRoomProbeTests.AddUser(db, "Guest", 3103);
		long second = await LiveControlsRoomProbeTests.AddUser(db, "Visitor", 3104);
		await ProbeServices.Roles.RunAsync(db);
		(ClanService clans, GroupService groups, StaffGroupService staffGroups) = ProbeServices.GroupServices(new ProbeFactory(probe));
		GroupCaller manager = Caller(chief, manage: true);
		string before = await Stored(db);

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			var request = new CreateGroupRequest { Kind = GroupKind.Staff, Name = "Watch", Roles = [StaffRoles.Moderator], UserIds = [guest] };
			Assert.Equal(ErrorCodes.Forbidden, (await groups.CreateAsync(Caller(chief), request)).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await groups.CreateAsync(manager, request with { Roles = ["nonsense"] })).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await groups.CreateAsync(manager, request with { UserIds = [987654321] })).Code);
			Assert.Empty(sent);
			Assert.Equal(before, await Stored(db));

			long group = (await groups.CreateAsync(manager, request)).Data!.GroupId;
			Assert.Equal([(Users(guest, warden), nameof(IRealtimeClient.GroupCreate))], Take(sent));

			string made = await Stored(db);
			Assert.Equal(ErrorCodes.Forbidden, (await groups.AddMembersAsync(Caller(guest), group, new AddGroupMembersRequest { UserIds = [second] })).Code);
			Assert.Equal(ErrorCodes.Forbidden, (await staffGroups.SetRolesAsync(Caller(guest), group, new SetGroupRolesRequest { Roles = [StaffRoles.Admin] })).Code);
			Assert.Equal(ErrorCodes.Forbidden, (await groups.RenameAsync(Caller(guest), group, new RenameGroupRequest { Name = new Optional<string?>("Mine") })).Code);
			Assert.Equal(ErrorCodes.Forbidden, (await clans.DisbandAsync(Caller(guest), group)).Code);
			Assert.Empty(sent);
			Assert.Equal(made, await Stored(db));

			Assert.True((await groups.AddMembersAsync(manager, group, new AddGroupMembersRequest { UserIds = [second] })).Ok);
			Assert.Equal([(Users(second), nameof(IRealtimeClient.GroupCreate)), (Users(guest, warden), nameof(IRealtimeClient.GroupUpdate))], Take(sent));

			Assert.True((await staffGroups.SetRolesAsync(manager, group, new SetGroupRolesRequest { Roles = [StaffRoles.Admin] })).Ok);
			Assert.Equal([(Users(chief), nameof(IRealtimeClient.GroupCreate)), (Users(warden), nameof(IRealtimeClient.GroupRemoved)), (Users(guest, second), nameof(IRealtimeClient.GroupUpdate))], Take(sent));

			Assert.True((await groups.RenameAsync(manager, group, new RenameGroupRequest { Name = new Optional<string?>("Night watch") })).Ok);
			Assert.Equal([(Users(guest, second, chief), nameof(IRealtimeClient.GroupUpdate))], Take(sent));

			Assert.True((await groups.RemoveMemberAsync(manager, group, guest)).Ok);
			Assert.Equal([(Users(guest), nameof(IRealtimeClient.GroupRemoved)), (Users(second, chief), nameof(IRealtimeClient.GroupUpdate))], Take(sent));

			Assert.True((await clans.DisbandAsync(manager, group)).Ok);
			Assert.Equal([(Users(second, chief), nameof(IRealtimeClient.GroupRemoved))], Take(sent));
			Assert.Equal([ModerationActions.GroupCreate, ModerationActions.GroupMemberAdd, ModerationActions.GroupUpdate, ModerationActions.GroupUpdate, ModerationActions.GroupMemberRemove, ModerationActions.GroupDisband],
				await Audited(db, group));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFriendChatIsForFriendsAndLeavesNoAuditRow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long me = await LiveControlsRoomProbeTests.AddUser(db, "Host", 3101);
		long friend = await LiveControlsRoomProbeTests.AddUser(db, "Buddy", 3102);
		long other = await LiveControlsRoomProbeTests.AddUser(db, "Mate", 3103);
		long stranger = await LiveControlsRoomProbeTests.AddUser(db, "Drifter", 3104);
		await ProbeServices.Roles.RunAsync(db);
		Befriend(db, me, friend);
		Befriend(db, me, other);
		await db.SaveChangesAsync();
		(ClanService clans, GroupService groups, StaffGroupService staffGroups) = ProbeServices.GroupServices(new ProbeFactory(probe));

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Assert.Equal(ErrorCodes.ChatNotFriends, (await groups.CreateAsync(Caller(me), new CreateGroupRequest { Name = "Crew", UserIds = [friend, stranger] })).Code);
			Assert.Empty(sent);
			long group = (await groups.CreateAsync(Caller(me), new CreateGroupRequest { Name = "Crew", UserIds = [friend] })).Data!.GroupId;
			Assert.Equal([(Users(me, friend), nameof(IRealtimeClient.GroupCreate))], Take(sent));

			string made = await Stored(db);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await groups.AddMembersAsync(Caller(friend), group, new AddGroupMembersRequest { UserIds = [other] })).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await groups.RenameAsync(Caller(friend), group, new RenameGroupRequest { Name = new Optional<string?>("Mine") })).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await clans.DisbandAsync(Caller(me), group)).Code);
			Assert.Empty(sent);
			Assert.Equal(made, await Stored(db));

			Assert.True((await groups.AddMembersAsync(Caller(me), group, new AddGroupMembersRequest { UserIds = [other] })).Ok);
			Assert.Equal([(Users(other), nameof(IRealtimeClient.GroupCreate)), (Users(me, friend), nameof(IRealtimeClient.GroupUpdate))], Take(sent));
			Assert.True((await groups.RenameAsync(Caller(me), group, new RenameGroupRequest { Name = new Optional<string?>(null) })).Ok);
			Assert.Equal([(Users(me, friend, other), nameof(IRealtimeClient.GroupUpdate))], Take(sent));

			Assert.True((await groups.RemoveMemberAsync(Caller(me), group, me)).Ok);
			Assert.Equal([(Users(me), nameof(IRealtimeClient.GroupRemoved)), (Users(friend, other), nameof(IRealtimeClient.GroupUpdate))], Take(sent));
			Assert.Equal(friend, (await db.ChatGroups.AsNoTracking().SingleAsync(g => g.ID == group)).OwnerID);
			Assert.Empty(await Audited(db, group));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}
}
