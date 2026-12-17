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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using System.Reflection;
using System.Text.Json;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace GenOnlineService.Tests;

public class IntegrationPermissionTests
{
	[Fact]
	public void OwnerAndAdminHoldIntegrationsDeleteAndModeratorDoesNot()
	{
		RoleCatalog catalog = RoleCatalog.Defaults;

		Assert.Contains(Permissions.IntegrationsDelete, catalog.Roles[RoleCatalog.Owner].Permissions);
		Assert.Contains(Permissions.IntegrationsDelete, catalog.Roles[RoleCatalog.Admin].Permissions);
		Assert.DoesNotContain(Permissions.IntegrationsDelete, catalog.Roles[RoleCatalog.Moderator].Permissions);
		Assert.DoesNotContain(Permissions.IntegrationsDelete, catalog.EveryoneRole.Permissions);
		Assert.Contains(Permissions.IntegrationsDelete, Permissions.Human);
		Assert.False(Permissions.IsMachine(Permissions.IntegrationsDelete));
	}

	[Fact]
	public void TheRoleEditorListsItWithALabelAndADescription()
	{
		var entry = PermissionCatalog.Entries.Single(e => e.Name == "integrations.delete");
		Assert.False(String.IsNullOrWhiteSpace(entry.Label));
		Assert.False(String.IsNullOrWhiteSpace(entry.Description));
	}

	[Fact]
	public void TheDeleteRouteNeedsIntegrationsDeleteOnTopOfTokensManage()
	{
		MethodInfo delete = typeof(IntegrationClientsController).GetMethod(nameof(IntegrationClientsController.Delete))!;
		Assert.Contains(delete.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == PermissionPolicies.Prefix + Permissions.IntegrationsDelete);
		Assert.Equal("~/api/v1/service_accounts/{accountID:long}", delete.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpDeleteAttribute>()!.Template);
		Assert.Contains(typeof(IntegrationClientsController).GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == PermissionPolicies.Prefix + Permissions.TokensManage);
	}
}

public class IntegrationProbeTests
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

	private static async Task<ServiceAccount> AddIntegration(AppDbContext db, string name)
	{
		var account = new ServiceAccount { Name = name, Description = "an integration", CreatedBy = "test", CreatedAt = DateTime.UtcNow };
		db.ServiceAccounts.Add(account);
		await db.SaveChangesAsync();
		db.ServiceAccountPermissions.Add(new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = Permissions.LobbiesRead, GrantedBy = "test", GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		return account;
	}

	private static CreateIntegrationClientRequest Strata(IReadOnlyList<string>? redirects = null) => new CreateIntegrationClientRequest
	{
		ClientId = "strata",
		Name = "Strata",
		Type = ClientTypes.Confidential,
		ThirdParty = true,
		Scopes = [Scopes.OpenId, Scopes.Profile],
		RedirectUris = redirects ?? ["https://strata.example.com/callback"]
	};

	private static async Task<ApiTokenAdminException> Refusal(Func<Task> action)
	{
		return await Assert.ThrowsAsync<ApiTokenAdminException>(action);
	}

	private static JsonElement DetailsOf(AuditLogEntry entry) => JsonDocument.Parse(entry.Details!).RootElement;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AThirdPartyConfidentialAppIsRegisteredWithoutTheCli(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");

		(IntegrationClientInfo client, string? secret) = await IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata());

		Assert.False(String.IsNullOrEmpty(secret));
		Assert.Equal("strata", client.ClientId);
		Assert.Equal(ClientKinds.App, client.Kind);
		Assert.Equal(ClientTypes.Confidential, client.Type);
		Assert.False(client.FirstParty);
		Assert.True(client.Enabled);
		Assert.Equal([Scopes.OpenId, Scopes.Profile], client.Scopes.OrderBy(s => s));
		Assert.Equal(["https://strata.example.com/callback"], client.RedirectUris);

		Client row = await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata");
		Assert.Equal(integration.ID, row.IntegrationID);
		Assert.Equal(ClientGames.None, row.Game);

		AuditLogEntry audit = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "client_add");
		Assert.Equal(AuditTargetKinds.Client, audit.TargetKind);
		Assert.Equal(row.ID, audit.TargetID);
		Assert.Equal(7, audit.ActorID);
		Assert.DoesNotContain(secret!, audit.Details!);
		// the audit key keeps the name of the column, as in the rows written before the rename
		Assert.Equal(integration.ID, DetailsOf(audit).GetProperty("partner_id").GetInt64());

		List<IntegrationClientInfo> listed = await IntegrationAdmin.ListClients(services, integration.ID);
		Assert.Equal("strata", Assert.Single(listed).ClientId);
		Assert.Empty(await IntegrationAdmin.ListClients(services, integration.ID + 1));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheCliChecksRefuseABadClientAndNothingIsWritten(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");

		ApiTokenAdminException http = await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata(["http://strata.example.com/callback"])));
		Assert.Equal(ErrorCodes.InvalidArgument, http.Failure.Code);
		Assert.Contains("must be https", http.Message);

		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata([])));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { ClientId = "Bad Id" }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { Scopes = [Scopes.Profile] }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { Scopes = [Scopes.OpenId, AccountsSettings.GameScope] }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { Type = ClientTypes.Public, Scopes = [Scopes.OpenId, "made_up"] }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { ThirdParty = null }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { Type = "other" }));
		await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata() with { Name = "  " }));

		Assert.Empty(await db.Clients.AsNoTracking().ToListAsync());
		Assert.Empty(await db.AuditLog.AsNoTracking().ToListAsync());

		await IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata());
		ApiTokenAdminException twice = await Refusal(() => IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata()));
		Assert.Equal(RestCodes.Conflict, twice.Failure.Code);
		Assert.Equal(1, await db.Clients.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EditingRotatingAndDisablingAClientEachWriteAnAuditRowAndNeverTheSecret(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");
		ServiceAccount other = await AddIntegration(db, "other-team");
		(_, string? first) = await IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata());

		(IntegrationClientInfo edited, string? none) = await IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata",
			new UpdateIntegrationClientRequest { Name = "Strata Login", RedirectUris = ["https://strata.example.com/callback", "https://strata.example.com/second"], Reason = "second host" });
		Assert.Null(none);
		Assert.Equal("Strata Login", edited.Name);
		Assert.Equal(2, edited.RedirectUris.Count);

		ApiTokenAdminException bad = await Refusal(() => IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { RedirectUris = ["ftp://strata.example.com"] }));
		Assert.Equal(ErrorCodes.InvalidArgument, bad.Failure.Code);
		Assert.Equal(2, (await IntegrationAdmin.ListClients(services, integration.ID)).Single().RedirectUris.Count);

		(_, string? rotated) = await IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { RotateSecret = true });
		Assert.False(String.IsNullOrEmpty(rotated));
		Assert.NotEqual(first, rotated);

		(IntegrationClientInfo disabled, string? afterDisable) = await IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { Enabled = false, Reason = "paused" });
		Assert.False(disabled.Enabled);
		Assert.Null(afterDisable);
		Assert.False((await db.Clients.AsNoTracking().SingleAsync()).Enabled);

		List<AuditLogEntry> audit = await db.AuditLog.AsNoTracking().OrderBy(e => e.ID).ToListAsync();
		Assert.Equal(["client_add", "client_update", "client_update", "client_disable"], audit.Select(e => e.Action));
		Assert.Equal("second host", audit[1].Reason);
		Assert.Equal("rotated", DetailsOf(audit[2]).GetProperty("changes").GetProperty("secret").GetString());
		Assert.Equal("paused", audit[3].Reason);
		Assert.All(audit, e => Assert.DoesNotContain(first!, e.Details!));
		Assert.All(audit, e => Assert.DoesNotContain(rotated!, e.Details!));

		// a client of another integration is not found, and a repeated no-op writes nothing
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => IntegrationAdmin.UpdateClient(services, Staff, other.ID, "strata", new UpdateIntegrationClientRequest { Enabled = true }))).Failure.Code);
		await IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { Enabled = false });
		Assert.Equal(4, await db.AuditLog.CountAsync());

		List<AuditLogEntry> trail = await IntegrationAdmin.AuditOf(db, integration.ID, 50);
		Assert.Equal(4, trail.Count);
		Assert.Empty(await IntegrationAdmin.AuditOf(db, other.ID, 50));

		(List<AuditLogEntry> second, int total) = await IntegrationAdmin.AuditPageOf(db, integration.ID, 1, 2);
		Assert.Equal(4, total);
		Assert.Equal(trail.Skip(1).Take(2).Select(e => e.ID), second.Select(e => e.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APublicClientHasNoSecretToRotate(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");

		// first party, so made from the host: over HTTP only an admin may
		(IntegrationClientInfo client, string? secret) = await IntegrationAdmin.CreateClient(services, ApiTokenActor.Cli(), integration.ID, Strata() with { Type = ClientTypes.Public, ThirdParty = false });
		Assert.Null(secret);
		Assert.True(client.FirstParty);

		await Refusal(() => IntegrationAdmin.UpdateClient(services, Staff, integration.ID, "strata", new UpdateIntegrationClientRequest { RotateSecret = true }));
		Assert.Equal(1, await db.AuditLog.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task DeletingAnIntegrationRemovesItsTokensClientsAndSignInsAndLeavesOthersAlone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");
		ServiceAccount other = await AddIntegration(db, "other-team");

		await IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata());
		await IntegrationAdmin.CreateClient(services, Staff, other.ID, Strata() with { ClientId = "other_app", Name = "Other" });

		await using (AsyncServiceScope scope = services.CreateAsyncScope())
		{
			var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
			var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
			var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
			foreach (string clientID in new[] { "strata", "other_app" })
			{
				string applicationID = (await applications.GetIdAsync((await applications.FindByClientIdAsync(clientID))!))!;
				object authorization = await authorizations.CreateAsync(new OpenIddictAuthorizationDescriptor { ApplicationId = applicationID, Subject = "42", Status = Statuses.Valid, Type = AuthorizationTypes.Permanent });
				await tokens.CreateAsync(new OpenIddictTokenDescriptor
				{
					ApplicationId = applicationID,
					AuthorizationId = await authorizations.GetIdAsync(authorization),
					Subject = "42",
					Status = Statuses.Valid,
					Type = TokenTypeHints.RefreshToken,
					ReferenceId = "ref-" + clientID
				});
			}
		}

		db.ApiTokens.AddRange(
			NewToken(integration.ID, "live", DateTime.UtcNow.AddDays(30), null, 1),
			NewToken(integration.ID, "old", DateTime.UtcNow.AddDays(30), DateTime.UtcNow.AddDays(-1), 2),
			NewToken(other.ID, "keep", DateTime.UtcNow.AddDays(30), null, 3));
		await db.SaveChangesAsync();
		long integrationClientID = (await db.Clients.AsNoTracking().SingleAsync(c => c.ClientID == "strata")).ID;

		IntegrationDeleteSummary summary = await IntegrationAdmin.Delete(services, ApiTokenActor.User(9), integration.ID, "ended the deal");

		Assert.Equal(new IntegrationDeleteSummary("strata-team", 1, 2, 1, 1, 1), summary);
		Assert.Null(await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == integration.ID));
		Assert.Empty(await db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == integration.ID).ToListAsync());
		Assert.Empty(await db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == integration.ID).ToListAsync());
		Assert.Null(await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientID == "strata"));
		Assert.Empty(await db.Set<OpenIddictEntityFrameworkCoreApplication>().AsNoTracking().Where(a => a.ClientId == "strata").ToListAsync());
		Assert.Equal(1, await db.Set<OpenIddictEntityFrameworkCoreAuthorization>().CountAsync());
		Assert.Equal(1, await db.Set<OpenIddictEntityFrameworkCoreToken>().CountAsync());

		Assert.NotNull(await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == other.ID));
		Assert.Equal(1, await db.ApiTokens.CountAsync(t => t.OwnerServiceID == other.ID));
		Assert.Equal(1, await db.ServiceAccountPermissions.CountAsync(p => p.ServiceAccountID == other.ID));
		Assert.NotNull(await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientID == "other_app"));
		Assert.Equal(1, await db.Set<OpenIddictEntityFrameworkCoreApplication>().CountAsync(a => a.ClientId == "other_app"));

		AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "sa_delete");
		Assert.Equal(AuditTargetKinds.ServiceAccount, entry.TargetKind);
		Assert.Equal(integration.ID, entry.TargetID);
		Assert.Equal(9, entry.ActorID);
		Assert.Equal("ended the deal", entry.Reason);
		JsonElement details = DetailsOf(entry);
		Assert.Equal("strata-team", details.GetProperty("name").GetString());
		Assert.Equal(2, details.GetProperty("api_tokens").GetInt32());
		Assert.Equal(1, details.GetProperty("api_tokens_active").GetInt32());
		Assert.Equal(1, details.GetProperty("oauth_authorizations").GetInt32());
		Assert.Equal(1, details.GetProperty("oauth_tokens").GetInt32());
		Assert.Equal("strata", details.GetProperty("clients")[0].GetProperty("client_id").GetString());
		Assert.Equal(1, details.GetProperty("permissions").GetArrayLength());

		// the earlier audit rows of the integration stay readable by their target
		Assert.Equal(integrationClientID, (await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == "client_add" && e.TargetID == integrationClientID)).TargetID);
	}

	private static ApiToken NewToken(long ownerID, string name, DateTime expires, DateTime? revoked, byte seed) => new ApiToken
	{
		OwnerServiceID = ownerID,
		Name = name,
		TokenHash = Enumerable.Repeat(seed, 32).ToArray(),
		TokenLast4 = "abcd",
		Scopes = Permissions.LobbiesRead,
		CreatedBy = "test",
		CreatedAt = DateTime.UtcNow.AddDays(-2),
		ExpiresAt = expires,
		RevokedAt = revoked
	};

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADeleteWithoutAReasonOrForAMissingIntegrationRemovesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await using ServiceProvider services = Services(probe);
		ServiceAccount integration = await AddIntegration(db, "strata-team");
		await IntegrationAdmin.CreateClient(services, Staff, integration.ID, Strata());

		ApiTokenAdminException noReason = await Refusal(() => IntegrationAdmin.Delete(services, Staff, integration.ID, "   "));
		Assert.Equal(ErrorCodes.InvalidArgument, noReason.Failure.Code);
		Assert.Equal(ErrorCodes.NotFound, (await Refusal(() => IntegrationAdmin.Delete(services, Staff, integration.ID + 100, "reason"))).Failure.Code);

		Assert.NotNull(await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == integration.ID));
		Assert.Equal(1, await db.Clients.CountAsync());
		Assert.Equal(1, await db.AuditLog.CountAsync());
	}

	// The permission was partners.delete before the rename: whoever held it, by a role, as a service account or on a token, holds it under the new name
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationRenamesTheStoredDeletePermission(string provider)
	{
		const string OldName = "partners.delete";
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider, migrate: false);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IMigrator migrator = db.GetService<IMigrator>();
		string[] migrations = db.Database.GetMigrations().ToArray();
		string rename = migrations.Single(m => m.EndsWith("_IntegrationsDeletePermission", StringComparison.Ordinal));
		string before = migrations[Array.IndexOf(migrations, rename) - 1];
		await migrator.MigrateAsync(before);

		DateTime now = DateTime.UtcNow;
		// The roles table as that migration left it, without the columns later migrations add
		await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO roles (name, display_name, position, built_in, created_at, updated_at, updated_by) VALUES ('closer', 'Closer', 100, false, {now}, {now}, 'test')");
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "closer", Permission = OldName });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "closer", Permission = Permissions.AuditRead });
		ServiceAccount account = await AddIntegration(db, "strata-team");
		db.ServiceAccountPermissions.Add(new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = OldName, GrantedBy = "test", GrantedAt = now });
		db.ApiTokens.Add(ScopedToken(account.ID, "spaced", $"{Permissions.LobbiesRead} {OldName}", 1));
		db.ApiTokens.Add(ScopedToken(account.ID, "commas", $"{OldName},{Permissions.LobbiesRead}", 2));
		// a scope that only starts with the old name is left alone
		db.ApiTokens.Add(ScopedToken(account.ID, "other", $"{OldName}x", 3));
		await db.SaveChangesAsync();

		await migrator.MigrateAsync();
		db.ChangeTracker.Clear();

		// later migrations may grant the audit reader more (feedback.read), so only the two this one touches are compared
		Assert.Equal([Permissions.AuditRead, Permissions.IntegrationsDelete], (await db.StoredRolePermissions.AsNoTracking().Where(p => p.Role == "closer" && (p.Permission == Permissions.AuditRead || p.Permission == "partners.delete" || p.Permission == Permissions.IntegrationsDelete)).Select(p => p.Permission).ToListAsync()).Order(StringComparer.Ordinal));
		Assert.Equal([Permissions.IntegrationsDelete, Permissions.LobbiesRead], (await db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == account.ID).Select(p => p.Permission).ToListAsync()).Order(StringComparer.Ordinal));
		Dictionary<string, string> scopes = await db.ApiTokens.AsNoTracking().ToDictionaryAsync(t => t.Name, t => t.Scopes);
		Assert.Equal($"{Permissions.LobbiesRead} {Permissions.IntegrationsDelete}", scopes["spaced"]);
		Assert.Equal($"{Permissions.IntegrationsDelete},{Permissions.LobbiesRead}", scopes["commas"]);
		Assert.Equal($"{OldName}x", scopes["other"]);

		// and back, for a rollback
		await migrator.MigrateAsync(before);
		Assert.Equal([Permissions.AuditRead, OldName], (await db.StoredRolePermissions.AsNoTracking().Where(p => p.Role == "closer").Select(p => p.Permission).ToListAsync()).Order(StringComparer.Ordinal));
		Assert.Contains(OldName, await db.ServiceAccountPermissions.AsNoTracking().Select(p => p.Permission).ToListAsync());
		Assert.Equal($"{Permissions.LobbiesRead} {OldName}", (await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Name == "spaced")).Scopes);
	}

	private static ApiToken ScopedToken(long ownerID, string name, string scopes, byte seed)
	{
		ApiToken token = NewToken(ownerID, name, DateTime.UtcNow.AddDays(30), null, seed);
		token.Scopes = scopes;
		return token;
	}
}
