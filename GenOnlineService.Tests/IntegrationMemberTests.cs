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
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Security.Claims;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace GenOnlineService.Tests;

public class IntegrationMemberRouteTests
{
	[Fact]
	public void TheStaffRoutesOfTheMembersNeedTokensManage()
	{
		// the base class adds the plain sign-in requirement; the class itself names the permission
		AuthorizeAttribute policy = Assert.Single(typeof(IntegrationMembersController).GetCustomAttributes<AuthorizeAttribute>(inherit: false));
		Assert.Equal(PermissionPolicies.Prefix + Permissions.TokensManage, policy.Policy);
	}

	// A form of the profile pages is only taken with its antiforgery token, which every action checks through IntegrationPost
	[Fact]
	public void EveryIntegrationFormOfTheProfilePagesGoesThroughTheSharedChecks()
	{
		MethodInfo[] posts = typeof(AccountsController).GetMethods(BindingFlags.Instance | BindingFlags.Public)
			.Where(m => m.GetCustomAttributes<HttpPostAttribute>().Any(a => a.Template != null && a.Template.StartsWith("~" + AccountsController.IntegrationsPath, StringComparison.Ordinal)))
			.ToArray();

		Assert.Equal(7, posts.Length);
		Assert.All(posts, m => Assert.StartsWith("Integration", m.Name));
		Assert.All(posts, m => Assert.Equal(typeof(Task<IActionResult>), m.ReturnType));
	}

	[Fact]
	public void EveryIntegrationTextExistsInEachLanguage()
	{
		System.Resources.ResourceSet english = AccountsText.Resources.GetResourceSet(AccountsText.English, true, true)!;
		List<string> keys = english.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).Where(k => k.StartsWith("Integrations.", StringComparison.Ordinal)).ToList();

		Assert.NotEmpty(keys);
		foreach (System.Globalization.CultureInfo culture in AccountsText.Supported.Where(c => c.Name != AccountsText.English.Name))
		{
			System.Resources.ResourceSet translated = AccountsText.Resources.GetResourceSet(culture, true, false)!;
			Assert.All(keys, key => Assert.False(String.IsNullOrEmpty(translated.GetString(key)), $"{culture.Name}: {key}"));
		}
	}
}

// Reloads the process-wide client registry from its own database, so it never runs beside tests that sign in
[Collection(AdminAreaCollection.Name)]
public class IntegrationMemberProbeTests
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
		services.AddSingleton(ProbeServices.StaffRoleMap);
		services.AddIntegrations();
		services.AddOpenIddictCore();
		return services.BuildServiceProvider();
	}

	private static readonly ApiTokenActor Staff = ApiTokenActor.User(7);
	private static readonly ApiTokenSettings Settings = new ApiTokenSettings();

	private static async Task<ServiceAccount> AddIntegration(AppDbContext db, string name, params string[] permissions)
	{
		var account = new ServiceAccount { Name = name, Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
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
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead);
		long owner = await AddUser(db, "Owner", 1234);
		long second = await AddUser(db, "Second", 42);

		IntegrationMemberInfo linked = await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		await services.Members().AddAsync(db, Staff, integration, second.ToString(System.Globalization.CultureInfo.InvariantCulture));

		Assert.Equal(owner, linked.UserId);
		Assert.Equal("Owner", linked.Name);
		Assert.Equal("1234", linked.Tag);
		Assert.Equal([owner, second], (await services.Members().ListAsync(db, integration.ID)).Select(m => m.UserId));
		Assert.Equal(RestCodes.Conflict, (await Refusal(() => services.Members().AddAsync(db, Staff, integration, "Owner#1234"))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Members().AddAsync(db, Staff, integration, "Nobody#0001"))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Members().AddAsync(db, Staff, integration, "987654"))).Failure.Code);

		Assert.Equal("strata-team", Assert.Single(await services.Members().IntegrationsOfAsync(db, owner)).Name);
		Assert.True(await services.Members().RemoveAsync(db, Staff, integration, owner));
		Assert.False(await services.Members().RemoveAsync(db, Staff, integration, owner));
		Assert.Empty(await services.Members().IntegrationsOfAsync(db, owner));

		List<AuditLogEntry> audit = await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.ServiceAccount && e.TargetID == integration.ID).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal(["sa_member_add", "sa_member_add", "sa_member_remove"], audit.Select(e => e.Action));
		Assert.All(audit, e => Assert.Equal(7, e.ActorID));
		// the link gives the player no permission of their own
		Assert.Empty(await db.UserRoles.AsNoTracking().Where(r => r.UserID == owner || r.UserID == second).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerMintsRotatesAndRevokesWithinTheIntegrationsPermissions(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead);
		ServiceAccount other = await AddIntegration(db, "other-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		long stranger = await AddUser(db, "Stranger", 77);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);

		(ApiToken token, string secret) = await services.Self().MintAsync(db, Settings, integration.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);

		Assert.True(ApiTokenFormat.IsWellFormed(secret));
		Assert.Equal(integration.ID, token.OwnerServiceID);
		Assert.Null(token.OwnerUserID);
		Assert.Equal("user:" + member, token.CreatedBy);
		AuditLogEntry minted = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "token_mint");
		Assert.Equal(member, minted.ActorID);
		Assert.DoesNotContain(secret, minted.Details!);

		// never more than the integration holds, and nothing for an integration the player is not linked to
		Assert.Equal(ErrorCodes.Forbidden, (await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, member, "more", [Permissions.MatchHistoryRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Self().MintAsync(db, Settings, other.ID, member, "theirs", [Permissions.LobbiesRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, stranger, "mine", [Permissions.LobbiesRead], null, expiresAt))).Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Self().RevokeAsync(db, integration.ID, stranger, token.ID))).Failure.Code);
		Assert.Null(await services.Self().FindAsync(db, integration.ID, stranger));

		(ApiToken rotated, string rotatedSecret) = await services.Self().RotateAsync(db, Settings, integration.ID, member, token.ID, 60);
		Assert.NotEqual(secret, rotatedSecret);
		Assert.Equal(token.Scopes, rotated.Scopes);
		ApiToken old = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.ID == token.ID);
		Assert.InRange(old.RevokedAt!.Value, DateTime.UtcNow.AddMinutes(58), DateTime.UtcNow.AddMinutes(61));

		// a token of another integration is not found through this one
		(ApiToken theirs, _) = await services.Tokens().Mint(db, Settings, Staff, ApiTokenOwner.Service(other), "theirs", [Permissions.LobbiesRead], null, () => expiresAt, bFromHost: false);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Self().RevokeAsync(db, integration.ID, member, theirs.ID))).Failure.Code);

		Assert.True(await services.Self().RevokeAsync(db, integration.ID, member, rotated.ID));
		Assert.False(await services.Self().RevokeAsync(db, integration.ID, member, rotated.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADisabledIntegrationIsReadOnlyForItsPeopleExceptRevoking(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);
		(ApiToken token, _) = await services.Self().MintAsync(db, Settings, integration.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);

		ServiceAccount tracked = await db.ServiceAccounts.AsTracking().SingleAsync(a => a.ID == integration.ID);
		services.Tokens().StageSetDisabled(db, Staff, tracked, true);
		await db.SaveChangesAsync();

		Assert.Equal("disabled", FieldOf(await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, member, "again", [Permissions.LobbiesRead], null, expiresAt))));
		Assert.Equal("disabled", FieldOf(await Refusal(() => services.Self().RotateAsync(db, Settings, integration.ID, member, token.ID, 0))));
		Assert.Equal("disabled", FieldOf(await Refusal(() => services.Self().CreateAppAsync(db, integration.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]))));
		Assert.NotNull(await services.Self().FindAsync(db, integration.ID, member));
		Assert.True(await services.Self().RevokeAsync(db, integration.ID, member, token.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerRunsThirdPartyAppsAndLeavesAFirstPartyOneToStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");
		long member = await AddUser(db, "Owner", 1234);
		long stranger = await AddUser(db, "Stranger", 77);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");

		(IntegrationClientInfo app, string? secret) = await services.Self().CreateAppAsync(db, integration.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]);

		// always with the consent page and the default scopes of an app
		Assert.False(app.FirstParty);
		Assert.Equal(ClientTypes.Confidential, app.Type);
		Assert.False(String.IsNullOrEmpty(secret));
		Assert.Equal(AccountsSetup.DefaultScopes(ClientKinds.App).OrderBy(s => s), app.Scopes.OrderBy(s => s));
		Assert.Equal(member, (await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "client_add")).ActorID);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => services.Self().CreateAppAsync(db, integration.ID, stranger, "mine", "Mine", false, ["https://mine.example.com/callback"]))).Failure.Code);
		Assert.Equal("redirect_uris", FieldOf(await Refusal(() => services.Self().CreateAppAsync(db, integration.ID, member, "plain", "Plain", false, ["http://strata.example.com/callback"]))));

		(IntegrationClientInfo renamed, string? none) = await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", name: "Strata Live", redirectUris: ["https://strata.example.com/live"]);
		Assert.Null(none);
		Assert.Equal("Strata Live", renamed.Name);
		Assert.Equal(["https://strata.example.com/live"], renamed.RedirectUris);
		Assert.False(renamed.FirstParty);
		Assert.Equal(app.Scopes.OrderBy(s => s), renamed.Scopes.OrderBy(s => s));

		Assert.False((await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", bEnabled: false)).Client.Enabled);
		Assert.True((await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", bEnabled: true)).Client.Enabled);
		string? rotatedSecret = (await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", bRotateSecret: true)).Secret;
		Assert.False(String.IsNullOrEmpty(rotatedSecret));
		Assert.NotEqual(secret, rotatedSecret);

		// an app staff registered as first party skips the consent page, so its people may not point it elsewhere
		await services.Admin().CreateClient(ApiTokenActor.Cli(), integration.ID, new CreateIntegrationClientRequest
		{
			ClientId = "launcher_site", Name = "Launcher site", Type = ClientTypes.Confidential, ThirdParty = false, RedirectUris = ["https://launcher.example.com/callback"]
		});
		Assert.Equal("first_party", FieldOf(await Refusal(() => services.Self().UpdateAppAsync(db, integration.ID, member, "launcher_site", redirectUris: ["https://elsewhere.example.com/callback"]))));
		Assert.Equal("first_party", FieldOf(await Refusal(() => services.Self().UpdateAppAsync(db, integration.ID, member, "launcher_site", bRotateSecret: true))));

		for (int i = 2; i < IntegrationMemberService.MaxMemberApps; i++)
		{
			await services.Self().CreateAppAsync(db, integration.ID, member, "app_" + i, "App " + i, false, ["https://strata.example.com/app" + i]);
		}
		Assert.Equal("apps", FieldOf(await Refusal(() => services.Self().CreateAppAsync(db, integration.ID, member, "one_more", "One more", false, ["https://strata.example.com/more"]))));
	}

	// A role permission on an integration's token acts on the staff routes, and a linked player is not staff
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerPutsOnlyMachinePermissionsOnATokenAndLeavesStaffTokensToStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead, Permissions.PlayersInspect);
		long member = await AddUser(db, "Owner", 1234);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);

		Assert.True(IntegrationSelfService.IsMintable(Permissions.LobbiesRead));
		Assert.False(IntegrationSelfService.IsMintable(Permissions.PlayersInspect));
		Assert.False(IntegrationSelfService.IsMintable(Permissions.OpsDatabase));
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, member, "inspect", [Permissions.PlayersInspect], null, expiresAt))));
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, member, "both", [Permissions.LobbiesRead, Permissions.PlayersInspect], null, expiresAt))));
		Assert.Empty(await db.ApiTokens.AsNoTracking().ToListAsync());

		// staff may still make one; the player cannot renew it for good, but may take it away
		(ApiToken staffToken, _) = await services.Tokens().Mint(db, Settings, Staff, ApiTokenOwner.Service(integration), "site-admin", [Permissions.PlayersInspect], null, () => expiresAt, bFromHost: false);
		Assert.Equal("staff_permission", FieldOf(await Refusal(() => services.Self().RotateAsync(db, Settings, integration.ID, member, staffToken.ID, 0))));
		Assert.True(await services.Self().RevokeAsync(db, integration.ID, member, staffToken.ID));

		(ApiToken mine, _) = await services.Self().MintAsync(db, Settings, integration.ID, member, "website", [Permissions.LobbiesRead], null, expiresAt);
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
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead);
		long banned = await AddUser(db, "Banned", 1111);
		long gone = await AddUser(db, "Gone", 2222);
		await services.Members().AddAsync(db, Staff, integration, "Banned#1111");
		await services.Members().AddAsync(db, Staff, integration, "Gone#2222");
		DateTime expiresAt = DateTime.UtcNow.AddDays(30);
		(ApiToken token, _) = await services.Self().MintAsync(db, Settings, integration.ID, banned, "website", [Permissions.LobbiesRead], null, expiresAt);
		await services.Self().CreateAppAsync(db, integration.ID, banned, "strata", "Strata", true, ["https://strata.example.com/callback"]);

		db.Sanctions.Add(new Sanction { UserID = banned, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await db.Users.Where(u => u.ID == gone).ExecuteUpdateAsync(s => s.SetProperty(u => u.State, UserStates.Deactivated));

		foreach (long player in new[] { banned, gone })
		{
			Assert.Equal("banned", FieldOf(await Refusal(() => services.Self().MintAsync(db, Settings, integration.ID, player, "again", [Permissions.LobbiesRead], null, expiresAt))));
			Assert.Equal("banned", FieldOf(await Refusal(() => services.Self().RotateAsync(db, Settings, integration.ID, player, token.ID, 0))));
			Assert.Equal("banned", FieldOf(await Refusal(() => services.Self().CreateAppAsync(db, integration.ID, player, "other", "Other", false, ["https://strata.example.com/other"]))));
			Assert.Equal("banned", FieldOf(await Refusal(() => services.Self().UpdateAppAsync(db, integration.ID, player, "strata", redirectUris: ["https://elsewhere.example.com/callback"]))));
		}
		Assert.True(await services.Self().RevokeAsync(db, integration.ID, banned, token.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppStaffTurnedOffStaysAsStaffLeftIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");
		long member = await AddUser(db, "Owner", 1234);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		await services.Self().CreateAppAsync(db, integration.ID, member, "strata", "Strata", true, ["https://strata.example.com/callback"]);
		await services.Self().CreateAppAsync(db, integration.ID, member, "second", "Second", true, ["https://strata.example.com/second"]);

		// switched off by staff alone, and together with another change
		await services.Admin().UpdateClient(Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { Enabled = false });
		await services.Admin().UpdateClient(Staff, integration.ID, "second", new UpdateIntegrationClientRequest { Enabled = false, Name = "Second (paused)" });
		Assert.Equal(["second", "strata"], (await services.Self().TurnedOffByStaffAsync(db, integration.ID, ["strata", "second"])).Order(StringComparer.Ordinal));
		foreach (string app in new[] { "strata", "second" })
		{
			Assert.Equal("staff_off", FieldOf(await Refusal(() => services.Self().UpdateAppAsync(db, integration.ID, member, app, bEnabled: true))));
			Assert.Equal("staff_off", FieldOf(await Refusal(() => services.Self().UpdateAppAsync(db, integration.ID, member, app, redirectUris: ["https://elsewhere.example.com/callback"]))));
		}
		Assert.False((await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata")).Enabled);

		// a linked player who is also staff and switches it off from the staff pages acts as staff, not as one of its people
		await services.Admin().UpdateClient(Staff, integration.ID, "second", new UpdateIntegrationClientRequest { Enabled = true });
		await services.Admin().UpdateClient(ApiTokenActor.User(member), integration.ID, "second", new UpdateIntegrationClientRequest { Enabled = false });
		Assert.Contains("second", await services.Self().TurnedOffByStaffAsync(db, integration.ID, ["second"]));

		// once staff switch it back on, the player's own switch-off is the player's to undo
		await services.Admin().UpdateClient(Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { Enabled = true });
		Assert.False((await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", bEnabled: false)).Client.Enabled);
		Assert.Empty(await services.Self().TurnedOffByStaffAsync(db, integration.ID, ["strata"]));
		Assert.True((await services.Self().UpdateAppAsync(db, integration.ID, member, "strata", bEnabled: true)).Client.Enabled);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLinksGoWithTheIntegration(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team", Permissions.LobbiesRead);
		ServiceAccount kept = await AddIntegration(db, "kept-team", Permissions.LobbiesRead);
		long member = await AddUser(db, "Owner", 1234);
		await services.Members().AddAsync(db, Staff, integration, "Owner#1234");
		await services.Members().AddAsync(db, Staff, kept, "Owner#1234");

		await services.Admin().Delete(Staff, integration.ID, "The integration closed.");

		Assert.Equal("kept-team", Assert.Single(await services.Members().IntegrationsOfAsync(db, member)).Name);
		Assert.Equal(kept.ID, (await db.ServiceAccountMembers.AsNoTracking().SingleAsync()).ServiceAccountID);
	}
}

// What an integration's tokens may do is an admin's call; another holder of tokens.manage still manages the rest of the integration.
// Reloads the process-wide roles, so it runs with the other admin area tests and never in parallel
[Collection(AdminAreaCollection.Name)]
public class IntegrationGrantRouteTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAnAdminGrantsOrRemovesThePermissionsOfAnIntegration(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var keeper = new AdminBrowser(probe);
		await keeper.SignUp("Keeper", "keeper@example.org");
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		long integrationID;
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			db.StoredRoles.Add(new StoredRole { Name = "keyholder", DisplayName = "Keyholder", Position = 100, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
			// staff below admin who manage integrations: tokens.manage, and a moderation permission to open the staff pages at all
			db.StoredRolePermissions.Add(new StoredRolePermission { Role = "keyholder", Permission = Permissions.TokensManage });
			db.StoredRolePermissions.Add(new StoredRolePermission { Role = "keyholder", Permission = Permissions.ModerationKick });
			var integration = new ServiceAccount { Name = "strata-team", Description = "an integration", CreatedBy = "test", CreatedAt = now };
			db.ServiceAccounts.Add(integration);
			await db.SaveChangesAsync();
			db.ServiceAccountPermissions.Add(new ServiceAccountPermission { ServiceAccountID = integration.ID, Permission = Permissions.MatchHistoryRead, GrantedBy = "test", GrantedAt = now });
			await db.SaveChangesAsync();
			integrationID = integration.ID;
		}
		await AdminArea.Grant(probe, "keeper@example.org", "keyholder");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}
		string route = "/api/v1/service_accounts/" + integrationID;

		System.Text.Json.JsonElement keeperCatalog = System.Text.Json.JsonDocument.Parse((await keeper.Get("/api/v1/service_accounts/permissions")).Body).RootElement;
		Assert.False(keeperCatalog.GetProperty("may_manage").GetBoolean());
		Assert.DoesNotContain(keeperCatalog.GetProperty("permissions").EnumerateArray(), p => p.GetProperty("grantable").GetBoolean());

		Dictionary<string, string> csrf = await keeper.Csrf();
		PageResponse add = await keeper.Patch(route, new { grants = new { add = new[] { Permissions.LobbiesRead } } }, csrf);
		Assert.Equal(403, add.Status);
		Assert.Equal(ErrorCodes.Forbidden, AdminArea.ErrorOf(add));
		Assert.Equal(403, (await keeper.Patch(route, new { grants = new { remove = new[] { Permissions.MatchHistoryRead } } }, csrf)).Status);
		// the description is not a permission
		Assert.Equal(200, (await keeper.Patch(route, new { description = "the website" }, csrf)).Status);

		System.Text.Json.JsonElement adminCatalog = System.Text.Json.JsonDocument.Parse((await admin.Get("/api/v1/service_accounts/permissions")).Body).RootElement;
		Assert.True(adminCatalog.GetProperty("may_manage").GetBoolean());
		Dictionary<string, string> adminCsrf = await admin.Csrf();
		Assert.Equal(200, (await admin.Patch(route, new { grants = new { add = new[] { Permissions.LobbiesRead }, remove = new[] { Permissions.MatchHistoryRead } } }, adminCsrf)).Status);

		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal([Permissions.LobbiesRead], await db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == integrationID).Select(p => p.Permission).ToListAsync());
			Assert.Equal("the website", (await db.ServiceAccounts.AsNoTracking().SingleAsync(a => a.ID == integrationID)).Description);
		}

		// a first-party app skips the consent page and acts with its user's staff permissions, so making one is an admin's call too
		User keeperUser = (await PasswordPagesTests.UserByEmail(probe, "keeper@example.org"))!;
		User chiefUser = (await PasswordPagesTests.UserByEmail(probe, "chief@example.org"))!;
		var collection = new ServiceCollection();
		collection.AddLogging();
		collection.AddSingleton<IDbContextFactory<AppDbContext>>(new ProbeFactory(probe));
		collection.AddSingleton(ProbeServices.StaffRoleMap);
		collection.AddIntegrations();
		collection.AddOpenIddictCore();
		await using ServiceProvider services = collection.BuildServiceProvider();
		CreateIntegrationClientRequest App(string id, bool bThirdParty) => new CreateIntegrationClientRequest
		{
			ClientId = id, Name = "App " + id, Type = ClientTypes.Public, ThirdParty = bThirdParty, RedirectUris = ["https://strata.example.com/" + id]
		};

		ApiTokenAdminException refused = await Assert.ThrowsAsync<ApiTokenAdminException>(() => services.Admin().CreateClient(ApiTokenActor.User(keeperUser.ID), integrationID, App("keeper_first", false)));
		Assert.Equal(ErrorCodes.Forbidden, refused.Failure.Code);
		await services.Admin().CreateClient(ApiTokenActor.User(keeperUser.ID), integrationID, App("keeper_third", true));
		Assert.Equal(ErrorCodes.Forbidden, (await Assert.ThrowsAsync<ApiTokenAdminException>(() => services.Admin().UpdateClient(ApiTokenActor.User(keeperUser.ID), integrationID, "keeper_third", new UpdateIntegrationClientRequest { ThirdParty = false }))).Failure.Code);
		Assert.True((await services.Admin().CreateClient(ApiTokenActor.User(chiefUser.ID), integrationID, App("chief_first", false))).Client.FirstParty);
		Assert.True((await services.Admin().UpdateClient(ApiTokenActor.User(chiefUser.ID), integrationID, "keeper_third", new UpdateIntegrationClientRequest { ThirdParty = false })).Client.FirstParty);
		// a non-admin may still edit a first-party app and make it third party, which only adds the consent page
		Assert.False((await services.Admin().UpdateClient(ApiTokenActor.User(keeperUser.ID), integrationID, "chief_first", new UpdateIntegrationClientRequest { ThirdParty = true })).Client.FirstParty);
	}
}

// An integration's app as the player meets it: the consent page, and what its token may do. Reloads the process-wide client registry
// and roles, so it runs with the other admin area tests
[Collection(AdminAreaCollection.Name)]
public class IntegrationAppSignInTests
{
	private static readonly ApiTokenActor Staff = ApiTokenActor.User(7);

	private const string Challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

	private static string Authorize(string clientID, string redirectUri) =>
		$"/oauth/authorize?client_id={clientID}&response_type=code&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=openid&state=s&code_challenge={Challenge}&code_challenge_method=S256";

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheConsentPageNamesTheIntegrationAndWhereThePlayerGoes(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AccountsBrowser browser = await AgreementGateTests.Browser(probe);
		Assert.Equal(302, (await PasswordPagesTests.SignUp(browser, "Visitor", "visitor@example.org", "a long enough password")).Status);
		await using (AppDbContext db = probe.Open())
		{
			var integration = new ServiceAccount { Name = "strata-team", Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
			db.ServiceAccounts.Add(integration);
			await db.SaveChangesAsync();
			// a name that copies the service's own, as anyone registering an app may choose
			await browser.Services.Admin().CreateClient(Staff, integration.ID, new CreateIntegrationClientRequest
			{
				ClientId = "strata", Name = "Generals Online", Type = ClientTypes.Public, ThirdParty = true, RedirectUris = ["https://strata.example.com:8443/callback"]
			});
			await browser.Services.GetRequiredService<ClientRegistry>().Reload(db);
			await ProbeServices.Roles.RunAsync(db);
		}

		PageResponse consent = await browser.Get(Authorize("strata", "https://strata.example.com:8443/callback"));
		Assert.Equal(200, consent.Status);
		Assert.Contains("Generals Online", consent.Body);
		Assert.Contains("is not made by Generals Online", consent.Body);
		Assert.Contains("registered by the integration <strong><bdi dir=\"ltr\">strata-team</bdi></strong>", consent.Body);
		Assert.Contains("sent on to <strong><bdi dir=\"ltr\">strata.example.com:8443</bdi></strong>", consent.Body);
		// a player has no staff permissions to keep from the app
		Assert.DoesNotContain("staff permissions of your account", consent.Body);

		await AdminArea.Grant(probe, "visitor@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}
		Assert.Contains("It never gets the staff permissions of your account.", (await browser.Get(Authorize("strata", "https://strata.example.com:8443/callback"))).Body);

		// the game's own client is first party and shows no consent page
		Assert.Equal(302, (await browser.Get(Authorize("genonline_zerohour", "http://127.0.0.1/callback"))).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AThirdPartyAppsTokenNeverActsWithTheStaffPermissionsOfItsPlayer(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AccountsBrowser browser = await AgreementGateTests.Browser(probe);
		Assert.Equal(302, (await PasswordPagesTests.SignUp(browser, "Chief", "chief@example.org", "a long enough password")).Status);
		User chief = await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}

		static ClaimsPrincipal Session(long userID, bool bThirdParty)
		{
			var claims = new List<Claim> { new Claim(ClaimTypes.NameIdentifier, userID.ToString(System.Globalization.CultureInfo.InvariantCulture)), new Claim(SessionTokenHandler.ClientIDClaim, "strata") };
			if (bThirdParty)
			{
				claims.Add(new Claim(SessionTokenHandler.ThirdPartyClaim, "1"));
			}
			return new ClaimsPrincipal(new ClaimsIdentity(claims, SessionTokenHandler.AuthenticationType));
		}

		static async Task<bool> Passes(ClaimsPrincipal user, string permission)
		{
			var requirement = new PermissionRequirement(permission);
			var context = new AuthorizationHandlerContext([requirement], user, null);
			await new PermissionHandler(ProbeServices.StaffRoleMap).HandleAsync(context);
			return context.HasSucceeded;
		}

		Assert.True(await Passes(Session(chief.ID, bThirdParty: false), Permissions.PlayersInspect));
		Assert.False(await Passes(Session(chief.ID, bThirdParty: true), Permissions.PlayersInspect));
		Assert.False(await Passes(Session(chief.ID, bThirdParty: true), Permissions.TokensManage));
		Assert.Equal(ApiTokenCallers.GameSession, ApiTokenAdmin.CallerOf(Session(chief.ID, bThirdParty: true), _ => ClientKinds.App));
		Assert.Equal(ApiTokenCallers.WebSession, ApiTokenAdmin.CallerOf(Session(chief.ID, bThirdParty: false), _ => ClientKinds.App));
	}

	// An app an integration registered before an id was reserved, written as CreateClient wrote it then
	private static async Task HoldAsIntegrationApp(AccountsBrowser browser, AppDbContext db, long integrationID, string clientID)
	{
		using IServiceScope scope = browser.Services.CreateScope();
		var applications = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
		await applications.CreateAsync(ClientRegistry.Descriptor(clientID, "Taken early", false, false, true, ["https://strata.example.com/callback"], AccountsSetup.DefaultScopes(ClientKinds.App)));
		DateTime now = DateTime.UtcNow;
		db.Clients.Add(new Client { ClientID = clientID, Kind = ClientKinds.App, Game = ClientGames.None, FirstParty = false, Enabled = true, IntegrationID = integrationID, CreatedAt = now, UpdatedAt = now });
		await db.SaveChangesAsync();
	}

	// The configured client and the portal's own client are not registered while an integration's app holds their id, and that app is
	// never turned into them: with split hosts the portal's sign-ins would otherwise go to the integration
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StartupLeavesAndReportsTheServicesOwnClientIdsThatAnIntegrationsAppHolds(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AccountsBrowser(probe, EmailConfirmationTests.WithGameClient(
			("Hosts:api", "api.test"), ("Hosts:login", "login.test"), ("Hosts:portal", "portal.test"), ("Accounts:issuer", "https://login.test/")));
		Assert.True(browser.Settings.Hosts.Split);
		await using AppDbContext db = probe.Open();
		var integration = new ServiceAccount { Name = "strata-team", Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(integration);
		await db.SaveChangesAsync();
		await HoldAsIntegrationApp(browser, db, integration.ID, "genonline_zerohour");
		await HoldAsIntegrationApp(browser, db, integration.ID, PortalSession.ClientID);

		IReadOnlyList<string> held = await AccountsSetup.SeedClients(browser.Services, browser.Settings);

		Assert.Equal(["genonline_zerohour", PortalSession.ClientID], held);
		Assert.All(await db.Clients.AsNoTracking().ToListAsync(), c => Assert.Equal(integration.ID, c.IntegrationID));
		Assert.All(await db.Clients.AsNoTracking().ToListAsync(), c => Assert.False(c.FirstParty));
		using IServiceScope scope = browser.Services.CreateScope();
		var applications = scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictApplicationManager>();
		object portal = (await applications.FindByClientIdAsync(PortalSession.ClientID))!;
		Assert.Equal(["https://strata.example.com/callback"], (await applications.GetRedirectUrisAsync(portal)).ToArray());
		Assert.Equal("Taken early", await applications.GetDisplayNameAsync(portal));

		// once the integration's apps are gone, the next start registers the service's own clients
		await db.Clients.ExecuteDeleteAsync();
		foreach (string id in held)
		{
			await applications.DeleteAsync((await applications.FindByClientIdAsync(id))!);
		}
		Assert.Empty(await AccountsSetup.SeedClients(browser.Services, browser.Settings));
		Assert.All(await db.Clients.AsNoTracking().ToListAsync(), c => Assert.True(c.FirstParty && c.IntegrationID == null));
		Assert.Equal(2, await db.Clients.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnIntegrationAppCannotTakeAClientIdTheServiceUsesItself(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AccountsBrowser browser = await AgreementGateTests.Browser(probe);
		await using AppDbContext db = probe.Open();
		var integration = new ServiceAccount { Name = "strata-team", Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(integration);
		await db.SaveChangesAsync();

		// the portal's own id, whether or not this deployment splits its hosts yet, and an id of Accounts:clients
		foreach (string reserved in new[] { PortalSession.ClientID, "genonline_zerohour" })
		{
			ApiTokenAdminException refusal = await Assert.ThrowsAsync<ApiTokenAdminException>(() => browser.Services.Admin().CreateClient(Staff, integration.ID, new CreateIntegrationClientRequest
			{
				ClientId = reserved, Name = "Taken", Type = ClientTypes.Public, ThirdParty = true, RedirectUris = ["https://strata.example.com/callback"]
			}));
			Assert.Equal(ErrorCodes.InvalidArgument, refusal.Failure.Code);
			Assert.Contains("reserved", refusal.Message);
		}
		Assert.True(IntegrationAdminService.IsReservedClientID(browser.Services, "genonline_zerohour"));
		Assert.False(IntegrationAdminService.IsReservedClientID(browser.Services, "strata"));
		Assert.Empty(await db.Clients.AsNoTracking().Where(c => c.IntegrationID == integration.ID).ToListAsync());
	}
}

// The profile pages themselves, through the routing and the antiforgery check of the accounts site
public class IntegrationPagesProbeTests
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

	private static async Task<ServiceAccount> AddIntegration(ProbeDatabase probe, string name, params string[] permissions)
	{
		await using AppDbContext db = probe.Open();
		var account = new ServiceAccount { Name = name, Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(account);
		await db.SaveChangesAsync();
		db.ServiceAccountPermissions.AddRange(permissions.Select(p => new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = p, GrantedBy = "test", GrantedAt = DateTime.UtcNow }));
		await db.SaveChangesAsync();
		return account;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALinkedPlayerRunsTheirIntegrationFromTheProfilePages(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, long userID) = await SignUp(probe, "Keyholder");
		ServiceAccount integration = await AddIntegration(probe, "strata-team", Permissions.LobbiesRead, Permissions.PlayersInspect);
		string path = AccountsController.IntegrationsPath + "/" + integration.ID;

		// before the link the profile has no integrations section and the integration looks missing
		Assert.DoesNotContain($"href=\"{AccountsController.IntegrationsPath}\"", (await browser.Get("/profile")).Body);
		Assert.Equal(404, (await browser.Get(path)).Status);

		await using (AppDbContext db = probe.Open())
		{
			await browser.Services.Members().AddAsync(db, Staff, integration, userID.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		Assert.Contains($"href=\"{AccountsController.IntegrationsPath}\"", (await browser.Get("/profile")).Body);
		PageResponse list = await browser.Get(AccountsController.IntegrationsPath);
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
			Assert.Equal(integration.ID, token.OwnerServiceID);
			Assert.Equal("user:" + userID, token.CreatedBy);
			Assert.Equal(Permissions.LobbiesRead, token.Scopes);
			Assert.True(token.TokenHash.SequenceEqual(ApiTokenFormat.Hash(secret.Value)));
		}

		page = await browser.Get(path);
		Assert.Contains("website", page.Body);
		Assert.DoesNotContain(secret.Value, page.Body);
		string tokenID = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"token_id\" value=\"(\\d+)\"").Groups[1].Value;
		Assert.NotEqual("", tokenID);

		// a lifetime past the limit, and a permission the integration does not hold, come back as the page with the reason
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
			Assert.Equal(integration.ID, row.IntegrationID);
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
	public async Task AStrangerGetsNotFoundOnEveryIntegrationRouteAndChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, _) = await SignUp(probe, "Stranger");
		ServiceAccount integration = await AddIntegration(probe, "strata-team", Permissions.LobbiesRead);
		long tokenID;
		await using (AppDbContext db = probe.Open())
		{
			(ApiToken token, _) = await browser.Services.Tokens().Mint(db, new ApiTokenSettings(), Staff, ApiTokenOwner.Service(integration), "website", [Permissions.LobbiesRead], null, () => DateTime.UtcNow.AddDays(30), bFromHost: false);
			tokenID = token.ID;
		}
		string path = AccountsController.IntegrationsPath + "/" + integration.ID;
		string id = tokenID.ToString(System.Globalization.CultureInfo.InvariantCulture);

		PageResponse own = await browser.Get(AccountsController.IntegrationsPath);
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
			Assert.Empty(await db.Clients.AsNoTracking().Where(c => c.IntegrationID == integration.ID).ToListAsync());
		}
	}

	// The pages were under /profile/partners before the rename; those addresses are gone, not redirected
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheOldAddressesOfTheProfilePagesAreGone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, _) = await SignUp(probe, "Bookmark");

		foreach (string from in new[] { "/profile/partners", "/profile/partners/12", "/profile/partners/12/tokens" })
		{
			PageResponse old = await browser.Get(from);
			Assert.Equal(404, old.Status);
			Assert.Null(old.Location);
		}

		PageResponse own = await browser.Get(AccountsController.IntegrationsPath);
		PageResponse post = await PostToken(browser, "/profile/partners/12/tokens", own, ("token_name", "mine"), ("scope", "lobbies.read"), ("days", "30"));
		Assert.Equal(404, post.Status);
	}
}

// The integration services of a test host, as the service wires them
internal static class IntegrationServices
{
	public static TokenService Tokens(this IServiceProvider services) => services.GetRequiredService<TokenService>();

	public static IntegrationMemberService Members(this IServiceProvider services) => services.GetRequiredService<IntegrationMemberService>();

	public static IntegrationSelfService Self(this IServiceProvider services) => services.GetRequiredService<IntegrationSelfService>();

	public static IntegrationAdminService Admin(this IServiceProvider services) => services.GetRequiredService<IntegrationAdminService>();
}
