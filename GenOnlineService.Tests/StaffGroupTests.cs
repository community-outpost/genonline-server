using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

// A staff group reaches its explicit members and every holder of a linked role
public class StaffGroupTests
{
	private const long Admin = 1;
	private const long Moderator = 2;
	private const long Player = 3;
	private const long Explicit = 4;

	private static Dictionary<long, HashSet<string>> Roles(params (long User, string[] Roles)[] rows) =>
		rows.ToDictionary(r => r.User, r => r.Roles.ToHashSet(StringComparer.Ordinal));

	private static Database.GroupInfo Staff(string[] linked, params long[] explicitMembers) => new(
		new ChatGroup { ID = 5, Kind = GroupKind.Staff, Name = "Staff", OwnerID = 0 },
		explicitMembers.ToList(),
		explicitMembers.ToDictionary(id => id, _ => GroupRank.Member),
		linked.ToList());

	[Fact]
	public void TheAudienceIsTheExplicitMembersPlusTheHoldersOfLinkedRoles()
	{
		Dictionary<long, HashSet<string>> roles = Roles((Admin, ["admin"]), (Moderator, ["moderator"]), (Player, ["caster"]));

		Assert.Equal([Admin, Moderator, Explicit], GroupAudience.Of([Explicit], roles, ["admin", "moderator"]).Order().ToArray());
		Assert.Equal([Admin, Explicit], GroupAudience.Of([Explicit, Admin], roles, ["admin"]).Order().ToArray());
		Assert.Equal([Explicit], GroupAudience.Of([Explicit], roles, []));
		Assert.Empty(GroupAudience.HoldersOf(roles, []));
	}

	[Fact]
	public void AHolderOfAnyLinkedRoleIsInTheAudienceAndAPlayerWithoutOneIsNot()
	{
		Database.GroupInfo staff = Staff(["admin", "moderator"], Explicit);

		Assert.True(GroupAudience.Contains(staff, Explicit, []));
		Assert.True(GroupAudience.Contains(staff, Moderator, ["moderator"]));
		Assert.True(GroupAudience.Contains(staff, Admin, ["caster", "admin"]));
		Assert.False(GroupAudience.Contains(staff, Player, ["caster"]));
		Assert.False(GroupAudience.Contains(staff, Player, []));
	}

	[Fact]
	public void RolesOpenNothingInAFriendChatOrAClan()
	{
		foreach (GroupKind kind in new[] { GroupKind.Chat, GroupKind.Clan })
		{
			Database.GroupInfo group = new(new ChatGroup { ID = 6, Kind = kind, OwnerID = 9 }, [9], new Dictionary<long, GroupRank> { [9] = GroupRank.Owner }, ["admin"]);
			Assert.False(GroupAudience.Contains(group, Admin, ["admin"]));
			Assert.True(GroupAudience.Contains(group, 9, []));
			Assert.Equal([9L], GroupAudience.Of(ProbeServices.StaffRoleMap, group));
		}
	}

	[Fact]
	public void AGrantedRoleGainsTheGroupAndARevokedRoleLosesIt()
	{
		Dictionary<long, HashSet<string>> before = Roles((Admin, ["admin"]), (Moderator, ["moderator"]));
		Dictionary<long, HashSet<string>> after = Roles((Admin, ["admin"]), (Player, ["moderator"]));
		Dictionary<long, HashSet<string>> linked = new() { [5] = new HashSet<string> { "admin", "moderator" } };
		Dictionary<long, StaffGroupState> groups = new() { [5] = new StaffGroupState(new HashSet<long> { Explicit }, new HashSet<string> { "admin", "moderator" }) };

		StaffGroupChange change = Assert.Single(StaffGroupAudience.Changes(before, after, linked, groups));
		Assert.Equal(5, change.GroupID);
		Assert.Equal([Player], change.Gained);
		Assert.Equal([Moderator], change.Lost);
	}

	[Fact]
	public void NothingChangesWhenNoHolderOfALinkedRoleChanges()
	{
		Dictionary<long, HashSet<string>> same = Roles((Admin, ["admin"]));
		Dictionary<long, HashSet<string>> unlinked = Roles((Admin, ["admin"]), (Player, ["caster"]));
		Dictionary<long, HashSet<string>> linked = new() { [5] = new HashSet<string> { "admin" } };
		Dictionary<long, StaffGroupState> groups = new() { [5] = new StaffGroupState(new HashSet<long>(), new HashSet<string> { "admin" }) };

		Assert.Empty(StaffGroupAudience.Changes(same, same, linked, groups));
		Assert.Empty(StaffGroupAudience.Changes(same, unlinked, linked, groups));
	}

	[Fact]
	public void AnExplicitMemberKeepsTheGroupWhenTheRoleGoes()
	{
		Dictionary<long, HashSet<string>> before = Roles((Explicit, ["moderator"]));
		Dictionary<long, HashSet<string>> after = Roles();
		Dictionary<long, HashSet<string>> linked = new() { [5] = new HashSet<string> { "moderator" } };
		Dictionary<long, StaffGroupState> groups = new() { [5] = new StaffGroupState(new HashSet<long> { Explicit }, new HashSet<string> { "moderator" }) };

		Assert.Empty(StaffGroupAudience.Changes(before, after, linked, groups));
	}

	[Fact]
	public void ADeletedRoleTakesItsHoldersOutOfTheAudience()
	{
		Dictionary<long, HashSet<string>> before = Roles((Moderator, ["helper"]));
		Dictionary<long, HashSet<string>> after = Roles();
		Dictionary<long, HashSet<string>> linkedBefore = new() { [5] = new HashSet<string> { "helper" } };
		Dictionary<long, StaffGroupState> groupsNow = new() { [5] = new StaffGroupState(new HashSet<long>(), new HashSet<string>()) };

		StaffGroupChange change = Assert.Single(StaffGroupAudience.Changes(before, after, linkedBefore, groupsNow));
		Assert.Equal([Moderator], change.Lost);
		Assert.Empty(change.Gained);
	}

	[Fact]
	public void AGroupCreatedSinceTheLastReloadCountsWithItsCurrentRolesOnBothSides()
	{
		Dictionary<long, HashSet<string>> roles = Roles((Admin, ["admin"]));
		Dictionary<long, StaffGroupState> groups = new() { [8] = new StaffGroupState(new HashSet<long>(), new HashSet<string> { "admin" }) };

		Assert.Empty(StaffGroupAudience.Changes(roles, roles, new Dictionary<long, HashSet<string>>(), groups));
	}

	[Fact]
	public void AHolderWithAnotherLinkedRoleKeepsTheGroup()
	{
		Dictionary<long, HashSet<string>> before = Roles((Admin, ["admin", "moderator"]));
		Dictionary<long, HashSet<string>> after = Roles((Admin, ["admin"]));
		Dictionary<long, HashSet<string>> linked = new() { [5] = new HashSet<string> { "admin", "moderator" } };
		Dictionary<long, StaffGroupState> groups = new() { [5] = new StaffGroupState(new HashSet<long>(), new HashSet<string> { "admin", "moderator" }) };

		Assert.Empty(StaffGroupAudience.Changes(before, after, linked, groups));
	}

	[Fact]
	public void TheDifferenceOfTwoAudiencesNamesWhoGainedAndWhoLost()
	{
		(IReadOnlyList<long> gained, IReadOnlyList<long> lost) = StaffGroupAudience.Between([1, 2, 3], [2, 3, 4, 4]);
		Assert.Equal([4L], gained);
		Assert.Equal([1L], lost);
	}

	private static GroupCaller Caller(long me, bool manage) => new(me, new Database.ModerationActor(), manage);

	[Fact]
	public void OnlyGroupsManageRemovesAMemberOfAStaffGroup()
	{
		Database.GroupInfo staff = Staff(["admin"], Explicit, Player);

		Assert.Null(GroupService.CheckKick(staff, Caller(Admin, manage: true), Explicit));
		Assert.Equal("forbidden", GroupService.CheckKick(staff, Caller(Explicit, manage: false), Player)?.Code);
		Assert.Equal("not_found", GroupService.CheckKick(staff, Caller(Admin, manage: true), Moderator)?.Code);
	}

	[Fact]
	public void ALinkChangedByItsActionIsWhatTheNextReloadComparesWith()
	{
		var links = new StaffGroupLinks();
		links.Note(1, ["admin"]);
		Dictionary<long, HashSet<string>> first = new() { [1] = ["moderator"] };
		Assert.Same(first, links.Replace(first));

		links.Note(1, ["admin", "caster"]);
		Assert.Equal(["admin", "caster"], links.Replace(new() { [1] = ["admin", "caster"] })[1].Order());
	}

	[Fact]
	public void OnlyKnownRolesMayBeLinked()
	{
		Assert.True(StaffGroupService.AreKnownRoles(ProbeServices.StaffRoleMap, ["owner", "admin", "moderator", "caster"]));
		Assert.False(StaffGroupService.AreKnownRoles(ProbeServices.StaffRoleMap, ["admin", "nonsense"]));
		Assert.False(StaffGroupService.AreKnownRoles(ProbeServices.StaffRoleMap, ["everyone"]));
		Assert.True(StaffGroupService.AreKnownRoles(ProbeServices.StaffRoleMap, []));
	}

	[Fact]
	public void AStaffGroupOnTheWireListsItsExplicitMembersAndItsRoles()
	{
		Database.GroupInfo staff = Staff(["admin", "moderator"], Explicit);
		Group wire = RealtimeHub.ToWireGroup(ProbeServices.Cards, staff, new Dictionary<long, (string Name, int Tag)> { [Explicit] = ("Dee", 4) });

		Assert.Equal(GroupKind.Staff, wire.Kind);
		Assert.Equal([Explicit], wire.Members.Select(m => m.Id).ToArray());
		Assert.Equal(["admin", "moderator"], wire.Roles);
		Assert.Equal(GroupRules.StaffGroupMaxMembers, wire.MemberLimit);
		Assert.Null(wire.Officers);
		Assert.Null(RealtimeHub.ToWireGroup(ProbeServices.Cards, Staff([], Explicit), new Dictionary<long, (string Name, int Tag)>()).Roles);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStaffGroupIsListedForRoleHoldersAndNeverDeletedOrHandedOver(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Database.GroupInfo created = await ProbeServices.GroupChanges.CreateStaffGroup(db, 1, "Casters", ["moderator"], [4, 5]);
		long id = created.Group.ID;
		Assert.Equal(GroupKind.Staff, created.Group.Kind);
		Assert.Equal(["moderator"], created.LinkedRoles);
		Assert.Equal([4L, 5], created.MemberIDs);

		Assert.Contains(id, (await new GroupRepository().GetGroupsOf(db, 7, ["moderator"])).Select(g => g.Group.ID));
		Assert.DoesNotContain(id, (await new GroupRepository().GetGroupsOf(db, 7, ["caster"])).Select(g => g.Group.ID));
		Assert.DoesNotContain(id, (await new GroupRepository().GetGroupsOf(db, 7)).Select(g => g.Group.ID));
		Assert.Contains(id, (await new GroupRepository().GetGroupsOf(db, 4)).Select(g => g.Group.ID));
		Assert.Single(await new GroupRepository().GetGroupsOf(db, 4, ["moderator"]), g => g.Group.ID == id);

		Assert.True(await GroupAudience.IsAudienceAsync(ProbeServices.StaffRoleMap, new GroupRepository(), db, id, 4));
		Assert.False(await GroupAudience.IsAudienceAsync(ProbeServices.StaffRoleMap, new GroupRepository(), db, id, 7));

		await ProbeServices.GroupChanges.LeaveGroup(db, id, 4);
		Database.GroupInfo afterLeave = (await ProbeServices.GroupChanges.LeaveGroup(db, id, 5)).Remaining!;
		Assert.Empty(afterLeave.MemberIDs);
		Assert.Equal(1, afterLeave.Group.OwnerID);

		await ProbeServices.GroupChanges.SetRoles(db, id, ["admin", "owner"]);
		Assert.Equal(["admin", "owner"], (await ProbeServices.GroupRows.GetGroup(db, id))!.LinkedRoles);
		Assert.Contains("owner", (await ProbeServices.GroupRows.LoadStaffGroups(db))[id].Roles);

		// the seeded Staff group links owner as well
		Assert.Equal(2, await ProbeServices.GroupRows.UnlinkRole(db, "owner"));
		Assert.Equal(["admin"], (await ProbeServices.GroupRows.GetGroup(db, id))!.LinkedRoles);

		await ProbeServices.GroupChanges.Disband(db, id);
		Assert.Empty(await db.ChatGroupRoles.Where(r => r.GroupID == id).ToListAsync());
	}
}
