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
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// The staff clan pages of /admin without a database: the limits both sides share and who may call the routes
public class StaffClanPagesTests
{
	[Fact]
	public void ThePortalChecksTheSameLimitsAsTheClanRules()
	{
		Assert.Equal(Database.Chat.MaximumGroupNameLength, PortalClanRules.NameMaxLength);
		Assert.Equal(Database.GroupStore.TagMinLength, PortalClanRules.TagMinLength);
		Assert.Equal(Database.GroupStore.TagMaxLength, PortalClanRules.TagMaxLength);
		Assert.Equal(Database.GroupStore.DescriptionMaxLength, PortalClanRules.DescriptionMaxLength);
		Assert.True(GroupRules.IsValidMemberLimit(PortalClanRules.MemberLimitMin));
		Assert.False(GroupRules.IsValidMemberLimit(PortalClanRules.MemberLimitMin - 1));
		Assert.True(GroupRules.IsValidMemberLimit(PortalClanRules.MemberLimitMax));
		Assert.False(GroupRules.IsValidMemberLimit(PortalClanRules.MemberLimitMax + 1));

		// the portal lets through every tag the rules take, and turns away what is plainly too short, too long or ends in punctuation
		foreach (string tag in new[] { "NR", "B0B", "A.B", "Xyz", "ABCDE", "AB.", "(AB)" })
		{
			Assert.True(GroupRules.IsTagFormat(tag), tag);
			Assert.True(PortalClanRules.IsTagShape(tag), tag);
		}
		foreach (string tag in new[] { "N", "ABCDEF", "", " AB", "A B", "[AB]" })
		{
			Assert.False(PortalClanRules.IsTagShape(tag), tag);
		}
	}

	[Fact]
	public void TheStaffClanReadsNeedGroupsManageAndTheChangesAcceptTheSignInCookie()
	{
		AuthorizeAttribute authorize = typeof(StaffClansController).GetCustomAttribute<AuthorizeAttribute>()!;
		Assert.Equal(PermissionPolicies.For(Permissions.GroupsManage), authorize.Policy);
		Assert.NotNull(typeof(StaffClansController).GetCustomAttribute<AllowSignInCookieAttribute>());
		Assert.Equal([Permissions.GroupsManage], typeof(StaffClansController).GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);

		// the routes the clan page calls, and no other group route, admit the cookie
		string[] cookie = typeof(GroupsController).GetMethods().Where(m => m.GetCustomAttribute<AllowSignInCookieAttribute>() != null).Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();
		Assert.Equal(["Disband", "RemoveMember", "SetMemberLimit", "UpdateClan"], cookie);
		Assert.NotNull(typeof(StaffClansController).GetMethod(nameof(StaffClansController.Create)));
	}

	[Fact]
	public void TheAgeBypassNeedsNoSecondFactorLikeCreateAndStaysOutOfTheStaffAreaPages()
	{
		Assert.Equal("clans.age_unrestricted", Permissions.ClansAgeUnrestricted);
		Assert.Equal(Permissions.ClansAgeUnrestricted, PermissionNames.ClansAgeUnrestricted);
		Assert.DoesNotContain(Permissions.ClansAgeUnrestricted, Permissions.TwoFactorRequired);
		Assert.Contains(Permissions.ClansAgeUnrestricted, Permissions.Human);
		Assert.DoesNotContain(Permissions.ClansAgeUnrestricted, RoleCatalog.Defaults.Roles[RoleCatalog.Everyone].Permissions);
		Assert.DoesNotContain(Permissions.ClansAgeUnrestricted, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
		Assert.Contains(Permissions.ClansAgeUnrestricted, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.Equal(PermissionNames.GroupsManage, PortalPages.Clans.Permission);
	}
}

// The staff clan pages: the reads of /api/v1/admin/clans and the group routes they call with the sign-in cookie
[Collection(AdminAreaCollection.Name)]
public class StaffClanPagesProbeTests
{
	private static GroupCaller Caller(long id, bool manage) => new(id, new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = id, Name = $"user:{id}", Source = ModerationSources.Api }, manage);

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffCreateAClanForAnotherOwnerUnderTheRulesOfAPlayerAndTheAgeAndTagBypassesFollowTheActingStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		User chief = await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		User warden = await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		await new AdminBrowser(probe).SignUp("Newcomer", "newcomer@example.org");
		User newcomer = (await PasswordPagesTests.UserByEmail(probe, "newcomer@example.org"))!;
		await new AdminBrowser(probe).SignUp("Veteran", "veteran@example.org");
		User veteran = (await PasswordPagesTests.UserByEmail(probe, "veteran@example.org"))!;
		await new AdminBrowser(probe).SignUp("Settled", "settled@example.org");
		User settled = (await PasswordPagesTests.UserByEmail(probe, "settled@example.org"))!;
		await using (AppDbContext db = probe.Open())
		{
			await db.Users.Where(u => u.ID == veteran.ID || u.ID == settled.ID).ExecuteUpdateAsync(set => set.SetProperty(u => u.CreatedAt, DateTime.UtcNow.AddDays(-60)));
			await StaffRoles.Reload(db);
		}
		await Clan(probe, settled.ID, "Settlers", "SET");
		var factory = new ProbeFactory(probe);
		string route = "/" + PortalRoutes.Clans;

		// without groups.manage the route is closed and nothing is stored
		Dictionary<string, string> moderatorCsrf = await moderator.Csrf();
		Assert.Equal(403, (await moderator.SendJson("POST", route, new { name = "Vets", tag = "VET", owner_id = veteran.ID }, moderatorCsrf)).Status);
		Assert.Equal(ErrorCodes.Forbidden, (await ClanActions.CreateForAsync(factory, Caller(warden.ID, manage: false), veteran.ID, new CreateGroupRequest { Name = "Vets", Tag = "VET" })).Code);

		// the page's CSRF header is needed with the cookie
		Assert.Equal(400, (await admin.SendJson("POST", route, new { name = "Vets", tag = "VET", owner_id = veteran.ID })).Status);
		Dictionary<string, string> csrf = await admin.Csrf();

		// an owner who is in a clan already is refused, and so is a missing owner
		Assert.Equal(ErrorCodes.ClanAlreadyMember, AdminArea.ErrorOf(await admin.SendJson("POST", route, new { name = "Twice", tag = "TWO", owner_id = settled.ID }, csrf)));
		Assert.Equal(ErrorCodes.NotFound, AdminArea.ErrorOf(await admin.SendJson("POST", route, new { name = "Ghosts", tag = "GH", owner_id = 987654321 }, csrf)));
		Assert.Equal(ErrorCodes.InvalidArgument, AdminArea.ErrorOf(await admin.SendJson("POST", route, new { name = "Ghosts", tag = "GH" }, csrf)));
		Assert.Equal(ErrorCodes.ClanTagTaken, AdminArea.ErrorOf(await admin.SendJson("POST", route, new { name = "Vets", tag = "set", owner_id = veteran.ID }, csrf)));

		// staff holding the age bypass found a clan for an account that is too new, which a manager without it cannot
		Assert.Equal(ErrorCodes.ClanAccountTooNew, (await ClanActions.CreateForAsync(factory, Caller(warden.ID, manage: true), newcomer.ID, new CreateGroupRequest { Name = "Fresh", Tag = "NEW" })).Code);
		// and the reserved tag bypass follows the acting staff member too
		Assert.Equal(ErrorCodes.ClanTagReserved, (await ClanActions.CreateForAsync(factory, Caller(warden.ID, manage: true), veteran.ID, new CreateGroupRequest { Name = "Fake", Tag = "ADMIN" })).Code);

		PageResponse made = await admin.SendJson("POST", route, new { name = "Fresh Faces", tag = "NEW", description = "New here", owner_id = newcomer.ID }, csrf);
		Assert.Equal(200, made.Status);
		long clanID = JsonDocument.Parse(made.Body).RootElement.GetProperty("group_id").GetInt64();
		PortalClanDetail detail = JsonSerializer.Deserialize<PortalClanDetail>((await admin.Get($"/{PortalRoutes.Clans}/{clanID}")).Body, PortalJson.Options)!;
		Assert.Equal([(newcomer.ID, "owner")], detail.Members.Select(m => (m.Player.Id, m.Rank)).ToArray());
		Assert.Equal(("Fresh Faces", "NEW", "New here"), (detail.Clan.Name, detail.Clan.Tag, detail.Clan.Description));
		await using (AppDbContext db = probe.Open())
		{
			AuditLogEntry row = await db.AuditLog.AsNoTracking().SingleAsync(a => a.TargetKind == AuditTargetKinds.Group && a.TargetID == clanID);
			Assert.Equal((ModerationActions.GroupCreate, chief.ID), (row.Action, row.ActorID));
			Assert.Equal(newcomer.ID, JsonDocument.Parse(row.Details!).RootElement.GetProperty("owner").GetInt64());
		}

		// a player founding a clan for themselves follows the same rule: a new account is refused without the bypass and allowed with it
		Assert.Equal(ErrorCodes.ClanAccountTooNew, (await ClanActions.CreateAsync(factory, Caller(warden.ID, manage: false), new CreateGroupRequest { Kind = GroupKind.Clan, Name = "Wardens", Tag = "WRD" })).Code);
		Assert.True((await ClanActions.CreateAsync(factory, Caller(chief.ID, manage: true), new CreateGroupRequest { Kind = GroupKind.Clan, Name = "Chiefs", Tag = "CHF" })).Ok);
	}

	private static async Task<long> Clan(ProbeDatabase probe, long owner, string name, string tag, params long[] members)
	{
		await using AppDbContext db = probe.Open();
		Database.GroupStore.ClanResult created = await Database.GroupStore.CreateClan(db, owner, name, tag, "About us", 25);
		Assert.Null(created.Error);
		foreach (long member in members)
		{
			Assert.Null(await Database.GroupStore.AddClanMember(db, created.Group!.Group.ID, member));
		}
		return created.Group!.Group.ID;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffWithGroupsManageListOpenAndChangeAClanAndEachChangeIsAudited(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		User chief = await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var player = new AdminBrowser(probe);
		await player.SignUp("Leader", "leader@example.org");
		User leader = (await PasswordPagesTests.UserByEmail(probe, "leader@example.org"))!;
		var other = new AdminBrowser(probe);
		await other.SignUp("Rookie", "rookie@example.org");
		User rookie = (await PasswordPagesTests.UserByEmail(probe, "rookie@example.org"))!;
		await using (AppDbContext db = probe.Open())
		{
			await StaffRoles.Reload(db);
		}

		long raiders = await Clan(probe, leader.ID, "Night Raiders", "NR", rookie.ID);
		await Clan(probe, chief.ID, "Bystanders", "BY");

		// the reads need groups.manage, which a moderator does not hold
		Assert.Equal(403, (await player.Get("/" + PortalRoutes.Clans)).Status);
		Assert.Equal(403, (await moderator.Get("/" + PortalRoutes.Clans)).Status);
		Assert.Equal(403, (await moderator.Get($"/{PortalRoutes.Clans}/{raiders}")).Status);

		PageResponse all = await admin.Get("/" + PortalRoutes.Clans);
		Assert.Equal(200, all.Status);
		Assert.Equal("2", all.Headers!["X-Total"].ToString());
		PortalClanList listed = JsonSerializer.Deserialize<PortalClanList>(all.Body, PortalJson.Options)!;
		Assert.Equal(["Bystanders", "Night Raiders"], listed.Clans.Select(c => c.Name).ToArray());
		PortalClanSummary row = listed.Clans[1];
		Assert.Equal((raiders, "NR", 2, 25, leader.ID, "Leader"), (row.Id, row.Tag, row.MemberCount, row.MemberLimit, row.Owner.Id, row.Owner.Name));

		// a search finds a part of the name, a tag that looks the same and the clan of a member
		foreach (string query in new[] { "raid", "nr", "Nr", rookie.ID.ToString(CultureInfo.InvariantCulture), raiders.ToString(CultureInfo.InvariantCulture) })
		{
			PortalClanList found = JsonSerializer.Deserialize<PortalClanList>((await admin.Get("/" + PortalRoutes.Clans + "?query=" + Uri.EscapeDataString(query))).Body, PortalJson.Options)!;
			Assert.Equal([raiders], found.Clans.Select(c => c.Id).ToArray());
		}
		Assert.Equal(400, (await admin.Get("/" + PortalRoutes.Clans + "?query=" + new string('x', 65))).Status);
		Assert.Equal(404, (await admin.Get($"/{PortalRoutes.Clans}/{raiders + 100}")).Status);

		PortalClanDetail detail = JsonSerializer.Deserialize<PortalClanDetail>((await admin.Get($"/{PortalRoutes.Clans}/{raiders}")).Body, PortalJson.Options)!;
		Assert.Equal([(leader.ID, "owner"), (rookie.ID, "member")], detail.Members.Select(m => (m.Player.Id, m.Rank)).ToArray());
		Assert.True(detail.TagsUnrestricted);
		Assert.Equal(GroupRules.ClanMaxMembers, detail.DefaultMemberLimit);

		// both pages open for staff
		foreach (string page in new[] { PortalRoutes.ClansPage, PortalRoutes.ClanPage(raiders) })
		{
			int status = (await admin.Get(page)).Status;
			Assert.True(status == 200, $"{page} answered {status}");
		}

		// the changes need the page's CSRF header with the cookie
		PageResponse forged = await admin.Patch($"/{PortalRoutes.Groups}/{raiders}/clan", new { name = "Nope" });
		Assert.Equal((400, ApiAuthentication.CsrfError), (forged.Status, AdminArea.ErrorOf(forged)));
		Dictionary<string, string> csrf = await admin.Csrf();

		// an admin may give a tag kept for staff, rename and clear the description without being a member
		Assert.Equal(204, (await admin.Patch($"/{PortalRoutes.Groups}/{raiders}/clan", new { name = "Day Raiders", tag = "MOD", description = "" }, csrf)).Status);
		ChatGroup renamed;
		await using (AppDbContext db = probe.Open())
		{
			renamed = (await Database.Chat.GetGroup(db, raiders))!.Group;
		}
		Assert.Equal(("Day Raiders", "MOD", (string?)null), (renamed.Name, renamed.Tag, renamed.Description));
		PageResponse taken = await admin.Patch($"/{PortalRoutes.Groups}/{raiders}/clan", new { tag = "by" }, csrf);
		Assert.Equal(ErrorCodes.ClanTagTaken, AdminArea.ErrorOf(taken));

		// the member limit never drops under the members there
		Assert.Equal(400, (await admin.SendJson("PUT", $"/{PortalRoutes.Groups}/{raiders}/member_limit", new { member_limit = 1 }, csrf)).Status);
		Assert.Equal(204, (await admin.SendJson("PUT", $"/{PortalRoutes.Groups}/{raiders}/member_limit", new { member_limit = 40 }, csrf)).Status);

		// a moderator changes nothing
		Dictionary<string, string> moderatorCsrf = await moderator.Csrf();
		Assert.Equal(403, (await moderator.SendJson("PUT", $"/{PortalRoutes.Groups}/{raiders}/member_limit", new { member_limit = 30 }, moderatorCsrf)).Status);
		Assert.Equal(ErrorCodes.GroupNotMember, AdminArea.ErrorOf(await moderator.SendJson("DELETE", $"/{PortalRoutes.Groups}/{raiders}/members/{rookie.ID}", new { }, moderatorCsrf)));

		Assert.Equal(204, (await admin.SendJson("DELETE", $"/{PortalRoutes.Groups}/{raiders}/members/{rookie.ID}", new { }, csrf)).Status);
		Assert.Equal(204, (await admin.SendJson("DELETE", $"/{PortalRoutes.Groups}/{raiders}", new { }, csrf)).Status);
		Assert.Equal(404, (await admin.Get($"/{PortalRoutes.Clans}/{raiders}")).Status);

		await using (AppDbContext db = probe.Open())
		{
			List<AuditLogEntry> rows = await db.AuditLog.AsNoTracking().Where(a => a.TargetKind == AuditTargetKinds.Group && a.TargetID == raiders).OrderBy(a => a.ID).ToListAsync();
			Assert.Equal([ModerationActions.GroupUpdate, ModerationActions.GroupUpdate, ModerationActions.GroupMemberRemove, ModerationActions.GroupDisband], rows.Select(r => r.Action).ToArray());
			Assert.All(rows, r => Assert.Equal(chief.ID, r.ActorID));
			Assert.False(await db.ChatGroupMembers.AnyAsync(m => m.GroupID == raiders));
		}
	}
}
