using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The group queries on a real database: friend group chats as they were, and the clan rows with their unique keys
public class ClanProbeTests
{
	private static async Task<long> ClanOf(AppDbContext db, long owner, string tag, string name = "Clan")
	{
		Database.GroupStore.ClanResult created = await ProbeServices.GroupChanges.CreateClan(db, owner, name, tag, "", 25);
		Assert.Null(created.Error);
		return created.Group!.Group.ID;
	}

	private static async Task<List<ChatGroupInvite>> Invites(AppDbContext db, long clan, long[] ids, DateTime now)
	{
		Database.GroupStore.InviteResult result = await ProbeServices.GroupChanges.AddInvites(db, clan, 1, ids, now, 25);
		Assert.Null(result.Error);
		return result.Created;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFriendGroupChatIsCreatedExtendedRenamedAndHandedOverAsBefore(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Database.GroupInfo group = await ProbeServices.GroupChanges.CreateGroup(db, 1, "Friends", [2, 3]);
		Assert.Equal(GroupKind.Chat, group.Group.Kind);
		Assert.Equal([1L, 2, 3], group.MemberIDs);
		Assert.Equal(GroupRank.Owner, group.RankOf(1));
		Assert.Equal(GroupRank.Member, group.RankOf(2));

		await ProbeServices.GroupRows.AddGroupMembers(db, group.Group.ID, [3, 4]);
		Database.GroupInfo added = (await ProbeServices.GroupRows.GetGroup(db, group.Group.ID))!;
		Assert.Equal([1L, 2, 3, 4], added.MemberIDs);
		Assert.All(await db.ChatGroupMembers.ToListAsync(), m => Assert.Null(m.ClanSlot));

		Assert.True(await ProbeServices.GroupRows.RenameGroup(db, group.Group.ID, "Renamed"));
		Assert.Equal("Renamed", (await ProbeServices.GroupRows.GetGroup(db, group.Group.ID))!.Group.Name);

		// the earliest member becomes owner, owner_id and the rank agree
		Database.GroupLeaveResult left = await ProbeServices.GroupChanges.LeaveGroup(db, group.Group.ID, 1);
		Assert.True(left.WasMember);
		Assert.Equal(2, left.Remaining!.Group.OwnerID);
		Assert.Equal(GroupRank.Owner, left.Remaining.RankOf(2));

		Assert.False((await ProbeServices.GroupChanges.LeaveGroup(db, group.Group.ID, 1)).WasMember);
		await ProbeServices.GroupChanges.LeaveGroup(db, group.Group.ID, 2);
		await ProbeServices.GroupChanges.LeaveGroup(db, group.Group.ID, 3);
		Assert.Null((await ProbeServices.GroupChanges.LeaveGroup(db, group.Group.ID, 4)).Remaining);
		Assert.Null(await ProbeServices.GroupRows.GetGroup(db, group.Group.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnePlayerIsInOneClanAndATagIsUniqueByItsLookAlikeKey(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long first = await ClanOf(db, 1, "B0B");
		Database.GroupStore.ClanResult already = await ProbeServices.GroupChanges.CreateClan(db, 1, "Second", "ZZZ", "", 25);
		Assert.Equal("clan.already_member", already.Error);
		Database.GroupStore.ClanResult taken = await ProbeServices.GroupChanges.CreateClan(db, 2, "Second", "bob", "", 25);
		Assert.Equal("clan.tag_taken", taken.Error);
		Assert.False(await db.ChatGroupMembers.AnyAsync(m => m.UserID == 2));

		Assert.Null(await ProbeServices.GroupChanges.AddClanMember(db, first, 2));
		long second = await ClanOf(db, 3, "XYZ");
		Assert.Equal("clan.already_member", await ProbeServices.GroupChanges.AddClanMember(db, second, 2));

		// the unique row itself refuses a second clan slot even when the checks are skipped
		db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = second, UserID = 2, ClanSlot = true, JoinedAt = DateTime.UtcNow });
		await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
		db.ChangeTracker.Clear();

		// a friend group chat does not use the slot
		await ProbeServices.GroupChanges.CreateGroup(db, 2, null, [3]);
		Assert.Equal(2, await db.ChatGroupMembers.CountAsync(m => m.UserID == 2));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WhenTheOwnerLeavesTheOldestOfficerThenTheOldestMemberInheritsAndTheLastOutDeletesTheClan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long clan = await ClanOf(db, 1, "ABC");
		foreach (long user in new long[] { 2, 3, 4 })
		{
			Assert.Null(await ProbeServices.GroupChanges.AddClanMember(db, clan, user));
		}
		await ProbeServices.GroupRows.SetRank(db, clan, 3, GroupRank.Officer);
		await Invites(db, clan, [9], DateTime.UtcNow);

		Database.GroupInfo afterOwner = (await ProbeServices.GroupChanges.LeaveGroup(db, clan, 1)).Remaining!;
		Assert.Equal(3, afterOwner.Group.OwnerID);
		Assert.Equal(GroupRank.Owner, afterOwner.RankOf(3));
		Assert.Null(await db.ChatGroupMembers.Where(m => m.UserID == 1).Select(m => m.ClanSlot).FirstOrDefaultAsync());

		Database.GroupInfo afterSecond = (await ProbeServices.GroupChanges.LeaveGroup(db, clan, 3)).Remaining!;
		Assert.Equal(2, afterSecond.Group.OwnerID);

		await ProbeServices.GroupChanges.LeaveGroup(db, clan, 2);
		Assert.Null((await ProbeServices.GroupChanges.LeaveGroup(db, clan, 4)).Remaining);
		Assert.Empty(await db.ChatGroupInvites.ToListAsync());
		Assert.Null(await ProbeServices.GroupRows.GetGroup(db, clan));

		// the slot is free again
		Assert.Null(await ProbeServices.GroupChanges.AddClanMember(db, await ClanOf(db, 5, "NEW"), 1));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OwnershipTransfersAndATagChangeKeepsTheKeyUnique(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long clan = await ClanOf(db, 1, "ABC");
		await ClanOf(db, 5, "TAKEN");
		await ProbeServices.GroupChanges.AddClanMember(db, clan, 2);

		await ProbeServices.GroupChanges.TransferOwnership(db, clan, 1, 2);
		Database.GroupInfo moved = (await ProbeServices.GroupRows.GetGroup(db, clan))!;
		Assert.Equal(2, moved.Group.OwnerID);
		Assert.Equal(GroupRank.Officer, moved.RankOf(1));
		Assert.Equal(GroupRank.Owner, moved.RankOf(2));

		Assert.Equal("clan.tag_taken", await ProbeServices.GroupChanges.UpdateClan(db, clan, null, "taken", null));
		Assert.Null(await ProbeServices.GroupChanges.UpdateClan(db, clan, "Renamed", "Xyz", "About us"));
		ChatGroup stored = (await ProbeServices.GroupRows.GetGroup(db, clan))!.Group;
		Assert.Equal(("Renamed", "Xyz", "About us"), (stored.Name, stored.Tag, stored.Description));
		Assert.Null(await ProbeServices.GroupChanges.UpdateClan(db, clan, null, null, ""));
		Assert.Null((await ProbeServices.GroupRows.GetGroup(db, clan))!.Group.Description);

		Assert.True(await ProbeServices.GroupChanges.SetMemberLimit(db, clan, 40));
		Assert.Equal(40, GroupRules.MemberLimitOf((await ProbeServices.GroupRows.GetGroup(db, clan))!.Group));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task InvitesAreOnePerPlayerExpireAfterAWeekAndGoWithTheClanOrTheUser(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;

		long clan = await ClanOf(db, 1, "ABC");
		Assert.Equal(2, (await Invites(db, clan, [7, 8], now)).Count);
		Assert.Empty(await Invites(db, clan, [7], now));
		long[] open = (await ProbeServices.GroupRows.OpenInviteTargets(db, clan, now)).Order().ToArray();
		Assert.Equal(new long[] { 7, 8 }, open);
		Assert.Equal(now.AddDays(7), (await ProbeServices.GroupRows.GetOpenInvite(db, clan, 7, now))!.ExpiresAt, TimeSpan.FromSeconds(1));
		Assert.Null(await ProbeServices.GroupRows.GetOpenInvite(db, clan, 7, now.AddDays(7).AddMinutes(1)));
		Assert.Single(await ProbeServices.GroupRows.GetInvitesOf(db, 7, now));

		// an expired row is replaced by a fresh invite
		Assert.Single(await Invites(db, clan, [7], now.AddDays(8)));

		Assert.True(await ProbeServices.GroupRows.RemoveInvite(db, clan, 8));
		Assert.False(await ProbeServices.GroupRows.RemoveInvite(db, clan, 8));

		Assert.Equal(1, await new GroupRepository().PurgeExpiredInvites(db, now.AddDays(30)));
		await Invites(db, clan, [11], now);
		Assert.Single(await ProbeServices.GroupRows.TakeExpiredInvites(db, now.AddDays(8)));
		Assert.Empty(await db.ChatGroupInvites.ToListAsync());

		await Invites(db, clan, [12], now);
		await ProbeServices.DataDeletion.DeleteAsync(db, 12);
		Assert.Empty(await db.ChatGroupInvites.ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ErasingAMemberLeavesTheClanWithANewOwnerAndDisbandRemovesEverything(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long clan = await ClanOf(db, 1, "ABC");
		await ProbeServices.GroupChanges.AddClanMember(db, clan, 2);
		await Invites(db, clan, [3], DateTime.UtcNow);
		await new ChatRepository().SetReadMarker(db, 2, Database.Chat.GroupConversationKey(clan), 0);

		await ProbeServices.DataDeletion.DeleteAsync(db, 1);
		Database.GroupInfo left = (await ProbeServices.GroupRows.GetGroup(db, clan))!;
		Assert.Equal([2L], left.MemberIDs);
		Assert.Equal(2, left.Group.OwnerID);
		Assert.Equal(GroupRank.Owner, left.RankOf(2));

		await ProbeServices.GroupChanges.Disband(db, clan);
		Assert.Null(await ProbeServices.GroupRows.GetGroup(db, clan));
		Assert.Empty(await db.ChatGroupMembers.ToListAsync());
		Assert.Empty(await db.ChatGroupInvites.ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRosterListsEveryClanMemberWithItsTag(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long clan = await ClanOf(db, 1, "ABC");
		await ProbeServices.GroupChanges.AddClanMember(db, clan, 2);
		await ProbeServices.GroupChanges.CreateGroup(db, 5, null, [6]);

		List<Database.GroupStore.ClanMembership> roster = await ProbeServices.GroupRows.LoadClanMemberships(db);
		Assert.Equal([1L, 2], roster.Select(r => r.UserID).Order().ToArray());
		Assert.All(roster, r => Assert.Equal("ABC", r.Tag));
	}
}
