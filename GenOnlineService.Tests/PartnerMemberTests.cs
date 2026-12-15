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


using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace GenOnlineService.Tests;

public class PartnerMemberRouteTests
{
	[Fact]
	public void TheStaffRoutesOfTheMembersNeedTokensManage()
	{
		// the base class adds the plain sign-in requirement; the class itself names the permission
		AuthorizeAttribute policy = Assert.Single(typeof(PartnerMembersController).GetCustomAttributes<AuthorizeAttribute>(inherit: false));
		Assert.Equal(PermissionPolicies.Prefix + Permissions.TokensManage, policy.Policy);
	}

	// A form of the profile pages is only taken with its antiforgery token, which every action checks through PartnerPost
	[Fact]
	public void EveryPartnerFormOfTheProfilePagesGoesThroughTheSharedChecks()
	{
		MethodInfo[] posts = typeof(AccountsController).GetMethods(BindingFlags.Instance | BindingFlags.Public)
			.Where(m => m.GetCustomAttributes<HttpPostAttribute>().Any(a => a.Template != null && a.Template.StartsWith("~" + AccountsController.PartnersPath, StringComparison.Ordinal)))
			.ToArray();

		Assert.Equal(7, posts.Length);
		Assert.All(posts, m => Assert.StartsWith("Partner", m.Name));
		Assert.All(posts, m => Assert.Equal(typeof(Task<IActionResult>), m.ReturnType));
	}

	[Fact]
	public void EveryPartnerTextExistsInEachLanguage()
	{
		System.Resources.ResourceSet english = AccountsText.Resources.GetResourceSet(AccountsText.English, true, true)!;
		List<string> keys = english.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).Where(k => k.StartsWith("Partners.", StringComparison.Ordinal)).ToList();

		Assert.NotEmpty(keys);
		foreach (System.Globalization.CultureInfo culture in AccountsText.Supported.Where(c => c.Name != AccountsText.English.Name))
		{
			System.Resources.ResourceSet translated = AccountsText.Resources.GetResourceSet(culture, true, false)!;
			Assert.All(keys, key => Assert.False(String.IsNullOrEmpty(translated.GetString(key)), $"{culture.Name}: {key}"));
		}
	}
}

public class PartnerMemberProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static ServiceProvider Services(ProbeDatabase probe)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IDbContextFactory<AppDbContext>>(new OneContextFactory(probe));
		services.AddOpenIddictCore();
		return services.BuildServiceProvider();
	}

	private static readonly ApiTokenActor Staff = ApiTokenActor.User(7);
	private static readonly ApiTokenSettings Settings = new ApiTokenSettings();

	private static async Task<ServiceAccount> AddPartner(AppDbContext db, string name, params string[] permissions)
	{
		var account = new ServiceAccount { Name = name, Description = "a partner", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(account);
		await db.SaveChangesAsync();
		db.ServiceAccountPermissions.AddRange(permissions.Select(p => new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = p, GrantedBy = "test", GrantedAt = DateTime.UtcNow }));
		await db.SaveChangesAsync();
		return account;
	}

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	private static async Task<ApiTokenAdminException> Refusal(Func<Task> action) => await Assert.ThrowsAsync<ApiTokenAdminException>(action);

	private static string? FieldOf(ApiTokenAdminException refusal) => refusal.Failure.Params.GetType().GetProperty("Field")?.GetValue(refusal.Failure.Params) as string;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffLinkAPlayerByNameOrIdOnceAndUnlinkThemWithAuditRows(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead);
		long owner = await AddUser(db, "Owner", 1234);
		long second = await AddUser(db, "Second", 42);

		PartnerMemberInfo linked = await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		await PartnerMembers.AddAsync(db, Staff, partner, second.ToString(System.Globalization.CultureInfo.InvariantCulture));

		Assert.Equal(owner, linked.UserId);
		Assert.Equal("Owner", linked.Name);
		Assert.Equal("1234", linked.Tag);
		Assert.Equal([owner, second], (await PartnerMembers.ListAsync(db, partner.ID)).Select(m => m.UserId));
		Assert.Equal(RestCodes.Conflict, (await Refusal(() => PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234"))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerMembers.AddAsync(db, Staff, partner, "Nobody#0001"))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerMembers.AddAsync(db, Staff, partner, "987654"))).Failure.Code);

		Assert.Equal("strata-team", Assert.Single(await PartnerMembers.PartnersOfAsync(db, owner)).Name);
		Assert.True(await PartnerMembers.RemoveAsync(db, Staff, partner, owner));
		Assert.False(await PartnerMembers.RemoveAsync(db, Staff, partner, owner));
		Assert.Empty(await PartnerMembers.PartnersOfAsync(db, owner));

		List<AuditLogEntry> audit = await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.ServiceAccount && e.TargetID == partner.ID).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal(["sa_member_add", "sa_member_add", "sa_member_remove"], audit.Select(e => e.Action));
		Assert.All(audit, e => Assert.Equal(7, e.ActorID));
		// the link gives the player no permission of their own
		Assert.Empty(await db.UserRoles.AsNoTracking().Where(r => r.UserID == owner || r.UserID == second).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerMintsRotatesAndRevokesWithinThePartnersPermissions(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead);
		ServiceAccount other = await AddPartner(db, "other-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		long stranger = await AddUser(db, "Stranger", 77);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);

		(ApiToken token, string secret) = await PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);

		Assert.True(ApiTokenFormat.IsWellFormed(secret));
		Assert.Equal(partner.ID, token.OwnerServiceID);
		Assert.Null(token.OwnerUserID);
		Assert.Equal("user:" + member, token.CreatedBy);
		AuditLogEntry minted = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "token_mint");
		Assert.Equal(member, minted.ActorID);
		Assert.DoesNotContain(secret, minted.Details!);

		// never more than the partner holds, and nothing for a partner the player is not linked to
		Assert.Equal(ErrorCodes.Forbidden, (await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "more", [Permissions.MatchHistoryRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerSelfService.MintAsync(db, Settings, other.ID, member, "theirs", [Permissions.LobbiesRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, stranger, "mine", [Permissions.LobbiesRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerSelfService.RevokeAsync(db, partner.ID, stranger, token.ID))).Failure.Code);
		Assert.Null(await PartnerSelfService.FindAsync(db, partner.ID, stranger));

		(ApiToken rotated, string rotatedSecret) = await PartnerSelfService.RotateAsync(db, Settings, partner.ID, member, token.ID, 60);
		Assert.NotEqual(secret, rotatedSecret);
		Assert.Equal(token.Scopes, rotated.Scopes);
		ApiToken old = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.ID == token.ID);
		Assert.InRange(old.RevokedAt!.Value, DateTime.UtcNow.AddMinutes(58), DateTime.UtcNow.AddMinutes(61));

		// a token of another partner is not found through this one
		(ApiToken theirs, _) = await ApiTokenAdmin.Mint(db, Settings, Staff, ApiTokenOwner.Service(other), "theirs", [Permissions.LobbiesRead], null, () => expiresAt, bFromHost: false);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerSelfService.RevokeAsync(db, partner.ID, member, theirs.ID))).Failure.Code);

		Assert.True(await PartnerSelfService.RevokeAsync(db, partner.ID, member, rotated.ID));
		Assert.False(await PartnerSelfService.RevokeAsync(db, partner.ID, member, rotated.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADisabledPartnerIsReadOnlyForItsPeopleExceptRevoking(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);
		(ApiToken token, _) = await PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);

		ServiceAccount tracked = await db.ServiceAccounts.AsTracking().SingleAsync(a => a.ID == partner.ID);
		ApiTokenAdmin.StageSetDisabled(db, Staff, tracked, true);
		await db.SaveChangesAsync();

		Assert.Equal("disabled", FieldOf(await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "again", [Permissions.LobbiesRead], null, expiresAt))));
		Assert.Equal("disabled", FieldOf(await Refusal(() => PartnerSelfService.RotateAsync(db, Settings, partner.ID, member, token.ID, 0))));
		Assert.Equal("disabled", FieldOf(await Refusal(() => PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]))));
		Assert.NotNull(await PartnerSelfService.FindAsync(db, partner.ID, member));
		Assert.True(await PartnerSelfService.RevokeAsync(db, partner.ID, member, token.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerRunsThirdPartyAppsAndLeavesAFirstPartyOneToStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount partner = await AddPartner(db, "strata-team");
		long member = await AddUser(db, "Owner", 1234);
		long stranger = await AddUser(db, "Stranger", 77);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");

		(PartnerClientInfo app, string? secret) = await PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]);

		// always with the consent page and the default scopes of an app
		Assert.False(app.FirstParty);
		Assert.Equal(ClientTypes.Confidential, app.Type);
		Assert.False(String.IsNullOrEmpty(secret));
		Assert.Equal(AccountsSetup.DefaultScopes(ClientKinds.App).OrderBy(s => s), app.Scopes.OrderBy(s => s));
		Assert.Equal(member, (await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "client_add")).ActorID);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => PartnerSelfService.CreateAppAsync(services, db, partner.ID, stranger, "mine", "Mine", false, ["https://mine.example.com/callback"]))).Failure.Code);
		Assert.Equal("redirect_uris", FieldOf(await Refusal(() => PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "plain", "Plain", false, ["http://strata.example.com/callback"]))));

		(PartnerClientInfo renamed, string? none) = await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", name: "Strata Live", redirectUris: ["https://strata.example.com/live"]);
		Assert.Null(none);
		Assert.Equal("Strata Live", renamed.Name);
		Assert.Equal(["https://strata.example.com/live"], renamed.RedirectUris);
		Assert.False(renamed.FirstParty);
		Assert.Equal(app.Scopes.OrderBy(s => s), renamed.Scopes.OrderBy(s => s));

		Assert.False((await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", bEnabled: false)).Client.Enabled);
		Assert.True((await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", bEnabled: true)).Client.Enabled);
		string? rotatedSecret = (await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", bRotateSecret: true)).Secret;
		Assert.False(String.IsNullOrEmpty(rotatedSecret));
		Assert.NotEqual(secret, rotatedSecret);

		// an app staff registered as first party skips the consent page, so its people may not point it elsewhere
		await PartnerAdmin.CreateClient(services, Staff, partner.ID, new CreatePartnerClientRequest
		{
			ClientId = "launcher_site", Name = "Launcher site", Type = ClientTypes.Confidential, ThirdParty = false, RedirectUris = ["https://launcher.example.com/callback"]
		});
		Assert.Equal("first_party", FieldOf(await Refusal(() => PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "launcher_site", redirectUris: ["https://elsewhere.example.com/callback"]))));
		Assert.Equal("first_party", FieldOf(await Refusal(() => PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "launcher_site", bRotateSecret: true))));

		for (int i = 2; i < PartnerMembers.MaxMemberApps; i++)
		{
			await PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "app_" + i, "App " + i, false, ["https://strata.example.com/app" + i]);
		}
		Assert.Equal("apps", FieldOf(await Refusal(() => PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "one_more", "One more", false, ["https://strata.example.com/more"]))));
	}

	// A role permission on a partner's token acts on the staff routes, and a linked player is not staff
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerPutsOnlyMachinePermissionsOnATokenAndLeavesStaffTokensToStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead, Permissions.PlayersInspect);
		long member = await AddUser(db, "Owner", 1234);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);

		Assert.True(PartnerSelfService.IsMintable(Permissions.LobbiesRead));
		Assert.False(PartnerSelfService.IsMintable(Permissions.PlayersInspect));
		Assert.False(PartnerSelfService.IsMintable(Permissions.OpsDatabase));
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "inspect", [Permissions.PlayersInspect], null, expiresAt))));
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "both", [Permissions.LobbiesRead, Permissions.PlayersInspect], null, expiresAt))));
		Assert.Empty(await db.ApiTokens.AsNoTracking().ToListAsync());

		// staff may still make one; the player cannot renew it for good, but may take it away
		(ApiToken staffToken, _) = await ApiTokenAdmin.Mint(db, Settings, Staff, ApiTokenOwner.Service(partner), "site-admin", [Permissions.PlayersInspect], null, () => expiresAt, bFromHost: false);
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => PartnerSelfService.RotateAsync(db, Settings, partner.ID, member, staffToken.ID, 0))));
		Assert.True(await PartnerSelfService.RevokeAsync(db, partner.ID, member, staffToken.ID));

		(ApiToken mine, _) = await PartnerSelfService.MintAsync(db, Settings, partner.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);
		Assert.Equal(Permissions.LobbiesRead, mine.Scopes);
	}

	// A ban does not end the sign-in to the profile pages, so the rules check it themselves
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABannedOrInactivePlayerChangesNothingButMayStillRevoke(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead);
		long banned = await AddUser(db, "Banned", 1111);
		long gone = await AddUser(db, "Gone", 2222);
		await PartnerMembers.AddAsync(db, Staff, partner, "Banned#1111");
		await PartnerMembers.AddAsync(db, Staff, partner, "Gone#2222");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);
		(ApiToken token, _) = await PartnerSelfService.MintAsync(db, Settings, partner.ID, banned, "website", [Permissions.LobbiesRead], null, expiresAt);
		await PartnerSelfService.CreateAppAsync(services, db, partner.ID, banned, "strata", "Strata", true, ["https://strata.example.com/callback"]);

		db.Sanctions.Add(new Sanction { UserID = banned, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await db.Users.Where(u => u.ID == gone).ExecuteUpdateAsync(s => s.SetProperty(u => u.State, UserStates.Deactivated));

		foreach (long player in new[] { banned, gone })
		{
			Assert.Equal("banned", FieldOf(await Refusal(() => PartnerSelfService.MintAsync(db, Settings, partner.ID, player, "again", [Permissions.LobbiesRead], null, expiresAt))));
			Assert.Equal("banned", FieldOf(await Refusal(() => PartnerSelfService.RotateAsync(db, Settings, partner.ID, player, token.ID, 0))));
			Assert.Equal("banned", FieldOf(await Refusal(() => PartnerSelfService.CreateAppAsync(services, db, partner.ID, player, "other", "Other", false, ["https://strata.example.com/other"]))));
			Assert.Equal("banned", FieldOf(await Refusal(() => PartnerSelfService.UpdateAppAsync(services, db, partner.ID, player, "strata", redirectUris: ["https://elsewhere.example.com/callback"]))));
		}
		Assert.True(await PartnerSelfService.RevokeAsync(db, partner.ID, banned, token.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppStaffTurnedOffStaysAsStaffLeftIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount partner = await AddPartner(db, "strata-team");
		long member = await AddUser(db, "Owner", 1234);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		await PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]);
		await PartnerSelfService.CreateAppAsync(services, db, partner.ID, member, "second", "Second", true, ["https://strata.example.com/second"]);

		// switched off by staff alone, and together with another change
		await PartnerAdmin.UpdateClient(services, Staff, partner.ID, "strata", new UpdatePartnerClientRequest { Enabled = false });
		await PartnerAdmin.UpdateClient(services, Staff, partner.ID, "second", new UpdatePartnerClientRequest { Enabled = false, Name = "Second (paused)" });
		Assert.Equal(["second", "strata"], (await PartnerSelfService.TurnedOffByStaffAsync(db, partner.ID, ["strata", "second"])).Order(StringComparer.Ordinal));
		foreach (string app in new[] { "strata", "second" })
		{
			Assert.Equal("staff_off", FieldOf(await Refusal(() => PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, app, bEnabled: true))));
			Assert.Equal("staff_off", FieldOf(await Refusal(() => PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, app, redirectUris: ["https://elsewhere.example.com/callback"]))));
		}
		Assert.False((await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata")).Enabled);

		// once staff switch it back on, the player's own switch-off is the player's to undo
		await PartnerAdmin.UpdateClient(services, Staff, partner.ID, "strata", new UpdatePartnerClientRequest { Enabled = true });
		Assert.False((await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", bEnabled: false)).Client.Enabled);
		Assert.Empty(await PartnerSelfService.TurnedOffByStaffAsync(db, partner.ID, ["strata"]));
		Assert.True((await PartnerSelfService.UpdateAppAsync(services, db, partner.ID, member, "strata", bEnabled: true)).Client.Enabled);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLinksGoWithThePartner(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount partner = await AddPartner(db, "strata-team", Permissions.LobbiesRead);
		ServiceAccount kept = await AddPartner(db, "kept-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		await PartnerMembers.AddAsync(db, Staff, partner, "Owner#1234");
		await PartnerMembers.AddAsync(db, Staff, kept, "Owner#1234");

		await PartnerAdmin.Delete(services, Staff, partner.ID, "The partner closed.");

		Assert.Equal("kept-team", Assert.Single(await PartnerMembers.PartnersOfAsync(db, member)).Name);
		Assert.Equal(kept.ID, (await db.ServiceAccountMembers.AsNoTracking().SingleAsync()).ServiceAccountID);
	}
}

// The profile pages themselves, through the routing and the antiforgery check of the accounts site
public class PartnerPagesProbeTests
{
	private static readonly ApiTokenActor Staff = ApiTokenActor.User(7);

	private static Task<PageResponse> PostToken(AccountsBrowser browser, string path, PageResponse page, params (string Key, string Value)[] extra)
	{
		Dictionary<string, string> form = new() { ["__go_consent_token"] = AccountsBrowser.Token(page) };
		foreach ((string key, string value) in extra)
		{
			form[key] = value;
		}
		return browser.Post(path, form);
	}

	private static async Task<(AccountsBrowser Browser, long UserID)> SignUp(ProbeDatabase probe, string name)
	{
		var browser = new AccountsBrowser(probe, new(), services => services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()));
		PageResponse page = await browser.Get("/users/sign_up?ReturnUrl=%2Fprofile");
		PageResponse created = await PostToken(browser, "/users/sign_up", page, ("display_name", name), ("method", "passkey"), ("ReturnUrl", "/profile"),
			("agree_terms", page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal) ? "1" : ""));
		Assert.Equal(302, created.Status);
		Assert.True(browser.SignedIn);

		await using AppDbContext db = probe.Open();
		return (browser, (await db.Users.AsNoTracking().SingleAsync(u => u.Username == name)).ID);
	}

	private static async Task<ServiceAccount> AddPartner(ProbeDatabase probe, string name, params string[] permissions)
	{
		await using AppDbContext db = probe.Open();
		var account = new ServiceAccount { Name = name, Description = "a partner", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(account);
		await db.SaveChangesAsync();
		db.ServiceAccountPermissions.AddRange(permissions.Select(p => new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = p, GrantedBy = "test", GrantedAt = DateTime.UtcNow }));
		await db.SaveChangesAsync();
		return account;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerRunsTheirPartnerFromTheProfilePages(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, long userID) = await SignUp(probe, "Keyholder");
		ServiceAccount partner = await AddPartner(probe, "strata-team", Permissions.LobbiesRead, Permissions.PlayersInspect);
		string path = AccountsController.PartnersPath + "/" + partner.ID;

		// before the link the profile has no partners section and the partner looks missing
		Assert.DoesNotContain($"href=\"{AccountsController.PartnersPath}\"", (await browser.Get("/profile")).Body);
		Assert.Equal(404, (await browser.Get(path)).Status);

		await using (AppDbContext db = probe.Open())
		{
			await PartnerMembers.AddAsync(db, Staff, partner, userID.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		Assert.Contains($"href=\"{AccountsController.PartnersPath}\"", (await browser.Get("/profile")).Body);
		PageResponse list = await browser.Get(AccountsController.PartnersPath);
		Assert.Equal(200, list.Status);
		Assert.Contains("strata-team", list.Body);
		Assert.Contains($"href=\"{path}\"", list.Body);

		PageResponse page = await browser.Get(path);
		Assert.Equal(200, page.Status);
		Assert.Contains("name=\"token_name\"", page.Body);
		Assert.Contains("name=\"scope\" value=\"lobbies.read\"", page.Body);
		// a role permission is listed as staff only and never offered for a token
		Assert.DoesNotContain("name=\"scope\" value=\"players.inspect\"", page.Body);
		Assert.Contains("players.inspect (staff only)", page.Body);
		Assert.Contains("name=\"redirect_uris\"", page.Body);

		// a form without the antiforgery token changes nothing
		Assert.Equal(400, (await browser.Post(path + "/tokens", new() { ["token_name"] = "website", ["scope"] = "lobbies.read", ["days"] = "30" })).Status);

		PageResponse minted = await PostToken(browser, path + "/tokens", page, ("token_name", "website"), ("scope", "lobbies.read"), ("days", "30"));
		Assert.Equal(200, minted.Status);
		System.Text.RegularExpressions.Match secret = System.Text.RegularExpressions.Regex.Match(minted.Body, "gopat-[0-9A-Za-z]{40}");
		Assert.True(secret.Success, minted.Body);
		Assert.Equal("no-store", minted.Headers!.CacheControl.ToString());
		await using (AppDbContext db = probe.Open())
		{
			ApiToken token = await db.ApiTokens.AsNoTracking().SingleAsync();
			Assert.Equal(partner.ID, token.OwnerServiceID);
			Assert.Equal("user:" + userID, token.CreatedBy);
			Assert.Equal(Permissions.LobbiesRead, token.Scopes);
			Assert.True(token.TokenHash.SequenceEqual(ApiTokenFormat.Hash(secret.Value)));
		}

		page = await browser.Get(path);
		Assert.Contains("website", page.Body);
		Assert.DoesNotContain(secret.Value, page.Body);
		string tokenID = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"token_id\" value=\"(\\d+)\"").Groups[1].Value;
		Assert.NotEqual("", tokenID);

		// a lifetime past the limit, and a permission the partner does not hold, come back as the page with the reason
		Assert.Equal(400, (await PostToken(browser, path + "/tokens", page, ("token_name", "long"), ("scope", "lobbies.read"), ("days", "100000"))).Status);
		Assert.Equal(400, (await PostToken(browser, path + "/tokens", page, ("token_name", "more"), ("scope", Permissions.MatchHistoryRead), ("days", "30"))).Status);

		PageResponse rotated = await PostToken(browser, path + "/tokens/rotate", page, ("token_id", tokenID));
		Assert.Equal(200, rotated.Status);
		string rotatedSecret = System.Text.RegularExpressions.Regex.Match(rotated.Body, "gopat-[0-9A-Za-z]{40}").Value;
		Assert.NotEqual("", rotatedSecret);
		Assert.NotEqual(secret.Value, rotatedSecret);

		PageResponse revoked = await PostToken(browser, path + "/tokens/revoke", page, ("token_id", tokenID));
		Assert.Equal(302, revoked.Status);
		Assert.Equal(path + "?r=revoked", revoked.Location);
		await using (AppDbContext db = probe.Open())
		{
			DateTime now = DateTime.UtcNow;
			List<ApiToken> tokens = await db.ApiTokens.AsNoTracking().OrderBy(t => t.ID).ToListAsync();
			Assert.Equal(2, tokens.Count);
			Assert.True(tokens[0].RevokedAt <= now);
			Assert.Null(tokens[1].RevokedAt);
		}

		page = await browser.Get(path + "?r=revoked");
		Assert.Equal(200, page.Status);
		PageResponse app = await PostToken(browser, path + "/apps", page, ("client_id", "strata"), ("app_name", "Strata"), ("app_type", ClientTypes.Confidential),
			("redirect_uris", "https://strata.example.com/callback?target=a,b\r\nhttps://strata.example.com/second"));
		Assert.Equal(200, app.Status);
		Assert.Contains("strata", app.Body);
		await using (AppDbContext db = probe.Open())
		{
			Client row = await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata");
			Assert.Equal(partner.ID, row.PartnerID);
			Assert.False(row.FirstParty);
			Assert.True(row.Enabled);
		}

		page = await browser.Get(path);
		Assert.Contains("https://strata.example.com/second", page.Body);
		// a comma belongs to the URI: only a line break separates two
		Assert.Contains("https://strata.example.com/callback?target=a,b", page.Body);
		PageResponse renamed = await PostToken(browser, path + "/apps/update", page, ("client_id", "strata"), ("app_name", "Strata Renamed"),
			("redirect_uris", "https://strata.example.com/callback?target=a,b\nhttps://strata.example.com/second"));
		Assert.Equal(path + "?r=app_saved", renamed.Location);
		Assert.Equal(400, (await PostToken(browser, path + "/apps", page, ("client_id", "bad id"), ("app_name", "Bad"), ("app_type", ClientTypes.Public), ("redirect_uris", "https://strata.example.com/bad"))).Status);

		PageResponse saved = await PostToken(browser, path + "/apps/update", page, ("client_id", "strata"), ("app_name", "Strata Live"), ("redirect_uris", "https://strata.example.com/live"));
		Assert.Equal(path + "?r=app_saved", saved.Location);
		PageResponse off = await PostToken(browser, path + "/apps/state", page, ("client_id", "strata"), ("enabled", "0"));
		Assert.Equal(path + "?r=app_off", off.Location);
		PageResponse newSecret = await PostToken(browser, path + "/apps/secret", page, ("client_id", "strata"));
		Assert.Equal(200, newSecret.Status);
		await using (AppDbContext db = probe.Open())
		{
			Assert.False((await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata")).Enabled);
			Assert.Equal(["client_add", "client_update", "client_update", "client_disable", "client_update"], await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.Client).OrderBy(e => e.ID).Select(e => e.Action).ToListAsync());
			Assert.All(await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.Client || e.TargetKind == AuditTargetKinds.Token).ToListAsync(), e => Assert.Equal(userID, e.ActorID));
		}

		page = await browser.Get(path);
		Assert.Contains("Strata Live", page.Body);
		Assert.Contains("https://strata.example.com/live", page.Body);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStrangerGetsNotFoundOnEveryPartnerRouteAndChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, _) = await SignUp(probe, "Stranger");
		ServiceAccount partner = await AddPartner(probe, "strata-team", Permissions.LobbiesRead);
		long tokenID;
		await using (AppDbContext db = probe.Open())
		{
			(ApiToken token, _) = await ApiTokenAdmin.Mint(db, new ApiTokenSettings(), Staff, ApiTokenOwner.Service(partner), "website", [Permissions.LobbiesRead], null, () => DateTime.UtcNow.AddDays(30), bFromHost: false);
			tokenID = token.ID;
		}
		string path = AccountsController.PartnersPath + "/" + partner.ID;
		string id = tokenID.ToString(System.Globalization.CultureInfo.InvariantCulture);

		PageResponse own = await browser.Get(AccountsController.PartnersPath);
		Assert.Equal(200, own.Status);
		Assert.DoesNotContain("strata-team", own.Body);
		Assert.Equal(404, (await browser.Get(path)).Status);
		Assert.Equal(404, (await PostToken(browser, path + "/tokens", own, ("token_name", "mine"), ("scope", "lobbies.read"), ("days", "30"))).Status);
		Assert.Equal(404, (await PostToken(browser, path + "/tokens/rotate", own, ("token_id", id))).Status);
		Assert.Equal(404, (await PostToken(browser, path + "/tokens/revoke", own, ("token_id", id))).Status);
		Assert.Equal(404, (await PostToken(browser, path + "/apps", own, ("client_id", "mine"), ("app_name", "Mine"), ("app_type", ClientTypes.Public), ("redirect_uris", "https://mine.example.com/callback"))).Status);
		Assert.Equal(404, (await PostToken(browser, path + "/apps/state", own, ("client_id", "mine"), ("enabled", "0"))).Status);

		await using (AppDbContext db = probe.Open())
		{
			ApiToken kept = await db.ApiTokens.AsNoTracking().SingleAsync();
			Assert.Null(kept.RevokedAt);
			Assert.Empty(await db.Clients.AsNoTracking().Where(c => c.PartnerID == partner.ID).ToListAsync());
		}
	}
}
