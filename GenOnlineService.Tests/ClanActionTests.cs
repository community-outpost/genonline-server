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
	private static GroupCaller Caller(long id) => new(id, new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = id, Name = $"user:{id}", Source = ModerationSources.Api }, false);

	private static async Task<long> Clan(AppDbContext db, long owner, string name, string tag, params long[] members)
	{
		Database.GroupStore.ClanResult created = await Database.GroupStore.CreateClan(db, owner, name, tag, "About us", 25);
		Assert.Null(created.Error);
		foreach (long member in members)
		{
			Assert.Null(await Database.GroupStore.AddClanMember(db, created.Group!.Group.ID, member));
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
		await StaffRoles.Reload(db);
		long clan = await Clan(db, owner, "Raiders", "RDR", officer, member);
		await Database.GroupStore.SetRank(db, clan, officer, GroupRank.Officer);
		await Clan(db, rival, "Others", "OTH");
		var factory = new ProbeFactory(probe);
		string before = await Stored(db);

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Assert.Equal(ErrorCodes.GroupNotOwner, (await ClanActions.UpdateAsync(factory, Caller(officer), clan, new UpdateClanRequest { Name = "Mine" })).Code);
			Assert.Equal(ErrorCodes.ClanTagTaken, (await ClanActions.UpdateAsync(factory, Caller(owner), clan, new UpdateClanRequest { Tag = "OTH" })).Code);
			Assert.Equal(ErrorCodes.GroupNotOfficer, (await ClanActions.InviteAsync(factory, Caller(member), clan, new AddGroupMembersRequest { UserIds = [stranger] })).Code);
			Assert.Equal(ErrorCodes.GroupNotMember, (await ClanActions.InviteAsync(factory, Caller(stranger), clan, new AddGroupMembersRequest { UserIds = [rival] })).Code);
			Assert.Equal(ErrorCodes.ClanInviteNotFriends, (await ClanActions.InviteAsync(factory, Caller(owner), clan, new AddGroupMembersRequest { UserIds = [stranger] })).Code);
			Assert.Equal(ErrorCodes.GroupInviteMissing, (await ClanActions.AcceptInviteAsync(factory, Caller(stranger), clan)).Code);
			Assert.Equal(ErrorCodes.GroupInviteMissing, (await ClanActions.RevokeInviteAsync(factory, Caller(officer), clan, stranger)).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await ClanActions.SetRankAsync(factory, Caller(officer), clan, member, new SetRankRequest { Rank = GroupRank.Officer })).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await ClanActions.TransferAsync(factory, Caller(officer), clan, new TransferOwnerRequest { UserId = member })).Code);
			Assert.Equal(ErrorCodes.GroupNotOwner, (await ClanActions.DisbandAsync(factory, Caller(officer), clan)).Code);
			Assert.Equal(ErrorCodes.GroupNotOfficer, (await GroupActions.RemoveMemberAsync(factory, Caller(member), clan, officer)).Code);
			Assert.Equal(ErrorCodes.GroupNotMember, (await GroupActions.RemoveMemberAsync(factory, Caller(stranger), clan, stranger)).Code);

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
		await StaffRoles.Reload(db);
		// a clan invite goes to friends of the inviter only
		db.Friendships.Add(new Friendship { UserIdLow = Math.Min(owner, joiner), UserIdHigh = Math.Max(owner, joiner), CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		long clan = await Clan(db, owner, "Raiders", "RDR", member);
		var factory = new ProbeFactory(probe);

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
			Assert.True((await ClanActions.UpdateAsync(factory, Caller(owner), clan, new UpdateClanRequest { Tag = "NEW" })).Ok);
			Assert.Equal("NEW", (await db.ChatGroups.AsNoTracking().SingleAsync(g => g.ID == clan)).Tag);
			Assert.Equal(("NEW", "NEW"), (ClanDirectory.Of(owner)?.Tag, ClanDirectory.Of(member)?.Tag));
			Assert.Equal([(Users(owner, member), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await ClanActions.InviteAsync(factory, Caller(owner), clan, new AddGroupMembersRequest { UserIds = [joiner] })).Ok);
			Assert.Equal([(Users(joiner), nameof(IRealtimeClient.GroupInviteCreate))], Told());

			Assert.True((await ClanActions.AcceptInviteAsync(factory, Caller(joiner), clan)).Ok);
			Assert.Equal("NEW", ClanDirectory.Of(joiner)?.Tag);
			Assert.Empty(await db.ChatGroupInvites.AsNoTracking().ToListAsync());
			Assert.Equal([(Users(joiner), nameof(IRealtimeClient.GroupCreate)), (Users(joiner), nameof(IRealtimeClient.GroupInviteRemove)), (Users(owner, member), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await GroupActions.RemoveMemberAsync(factory, Caller(owner), clan, member)).Ok);
			Assert.Null(ClanDirectory.Of(member));
			Assert.Equal([(Users(member), nameof(IRealtimeClient.GroupRemoved)), (Users(owner, joiner), nameof(IRealtimeClient.GroupUpdate))], Told());

			Assert.True((await ClanActions.DisbandAsync(factory, Caller(owner), clan)).Ok);
			Assert.Null(ClanDirectory.Of(owner));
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
				ClanDirectory.Set(user, null);
			}
		}
	}
}
