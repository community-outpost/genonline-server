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
using Microsoft.Extensions.DependencyInjection.Extensions;
using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	public readonly record struct ServiceAccountTokenSummary(int Active, DateTime? LastUsedAt);

	public sealed record ServiceAccountView(ServiceAccount Account, List<string> Grants, ServiceAccountTokenSummary Tokens);

	// Mints, rotates and revokes API tokens and keeps the service accounts, by the rules of ApiTokenAdmin. A method that takes a context adds
	// to the caller's unit of work (the CLI, the integration pages); the others open their own and reload the token cache after a change
	public sealed class TokenService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, TokenRepository tokens, IntegrationRepository integrations, RoleRepository roleRows, ApiTokenCache tokenCache)
	{
		private static ApiTokenAdminException Invalid(string field, string message) => new ApiTokenAdminException(message, Result.Invalid(field));

		private static ApiTokenAdminException Forbidden(string permission, string message) => new ApiTokenAdminException(message, Result.Forbidden(permission));

		public async Task<HashSet<string>> OwnerPermissions(AppDbContext db, ApiTokenOwner owner)
		{
			if (owner.Kind == ApiTokenOwnerKinds.ServiceAccount)
			{
				return (await integrations.PermissionsOf(db, owner.ID))
					.ToHashSet(StringComparer.Ordinal);
			}

			List<string> roles = await roleRows.NamesOf(db, owner.ID);
			return staffRoles.PermissionsFor(roles);
		}

		public async Task CheckActiveLimit(AppDbContext db, ApiTokenSettings settings, ApiTokenOwner owner)
		{
			DateTime now = DateTime.UtcNow;
			ApiTokenAdmin.CheckActiveCount(await tokens.LiveCountOf(db, owner.Kind == ApiTokenOwnerKinds.ServiceAccount, owner.ID, now), settings, owner.Label);
		}

		private static ApiToken NewToken(ApiTokenActor actor, ApiTokenOwner owner, string name, string scopes, string? allowedIPs, DateTime expiresAt, out string secret, string? prepared = null)
		{
			secret = prepared ?? ApiTokenFormat.Generate();
			return new ApiToken
			{
				OwnerUserID = owner.Kind == ApiTokenOwnerKinds.User ? owner.ID : null,
				OwnerServiceID = owner.Kind == ApiTokenOwnerKinds.ServiceAccount ? owner.ID : null,
				Name = name,
				TokenHash = ApiTokenFormat.Hash(secret),
				TokenLast4 = ApiTokenFormat.Last4(secret),
				Scopes = scopes,
				AllowedIPs = String.IsNullOrWhiteSpace(allowedIPs) ? null : allowedIPs,
				CreatedBy = actor.Label,
				CreatedAt = DateTime.UtcNow,
				ExpiresAt = expiresAt
			};
		}

		// Checks every rule in the CLI's order; the secret is returned once and never stored
		public async Task<(ApiToken Token, string Secret)> Mint(AppDbContext db, ApiTokenSettings settings, ApiTokenActor actor, ApiTokenOwner owner, string name, List<string> scopes, string? allowedIPs, Func<DateTime> readExpiresAt, bool bFromHost, string? prepared = null)
		{
			ApiTokenAdmin.CheckTokenName(name);
			ApiTokenAdmin.CheckScopes(owner.Kind, scopes, await OwnerPermissions(db, owner), owner.Label, bFromHost);
			ApiTokenAdmin.CheckAllowedIPs(allowedIPs);
			DateTime expiresAt = readExpiresAt();
			ApiTokenAdmin.CheckLifetime(settings, scopes, allowedIPs, expiresAt, DateTime.UtcNow);
			await CheckActiveLimit(db, settings, owner);

			ApiToken token = NewToken(actor, owner, name, String.Join(' ', scopes), allowedIPs, expiresAt, out string secret, prepared);
			tokens.Add(db, token);
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				await db.SaveChangesAsync();
				audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "token_mint", AuditTargetKinds.Token, token.ID, new { name, owner = owner.Label, scopes, expires_at = expiresAt, allowed_ips = token.AllowedIPs }));
				await db.SaveChangesAsync();
				await tx.CommitAsync();
			}

			return (token, secret);
		}

		public async Task<ApiTokenOwner> OwnerOf(AppDbContext db, ApiToken token)
		{
			return token.OwnerServiceID != null
				? new ApiTokenOwner(ApiTokenOwnerKinds.ServiceAccount, token.OwnerServiceID.Value, "service:" + (await integrations.NameOf(db, token.OwnerServiceID.Value)))
				: ApiTokenOwner.User(token.OwnerUserID!.Value);
		}

		// A null expiry keeps the old lifetime; the old token stops after the overlap
		// A token with a privileged scope rotates only from the host, as it is minted
		public async Task<(ApiToken Token, string Secret)> Rotate(AppDbContext db, ApiTokenSettings settings, ApiTokenActor actor, ApiToken old, Func<int> readOverlap, Func<DateTime?> readExpiresAt, bool bFromHost)
		{
			DateTime now = DateTime.UtcNow;
			if (old.ExpiresAt <= now || old.RevokedAt != null)
			{
				throw new ApiTokenAdminException($"Token {old.ID} is revoked, expired or already rotated; rotate its replacement or create a new one.", Result.Fail(RestCodes.Conflict));
			}

			string? privileged = bFromHost ? null : ApiTokenFormat.ParseScopes(old.Scopes).FirstOrDefault(Permissions.IsPrivileged);
			if (privileged != null)
			{
				throw Forbidden(privileged, $"{privileged} is privileged; tokens carrying it are rotated through the CLI on the host.");
			}

			int overlap = readOverlap();
			ApiTokenOwner owner = await OwnerOf(db, old);
			List<string> scopes = ApiTokenFormat.ParseScopes(old.Scopes);
			DateTime newExpiresAt = readExpiresAt() ?? now + (old.ExpiresAt - old.CreatedAt);
			ApiTokenAdmin.CheckLifetime(settings, scopes, old.AllowedIPs, newExpiresAt, now);
			if (overlap > 0)
			{
				await CheckActiveLimit(db, settings, owner);
			}

			ApiToken token = NewToken(actor, owner, old.Name, old.Scopes, old.AllowedIPs, newExpiresAt, out string secret);
			old.RevokedAt = now.AddMinutes(overlap);
			old.RevokedBy = actor.Label;
			tokens.Add(db, token);
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				await db.SaveChangesAsync();
				audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "token_rotate", AuditTargetKinds.Token, token.ID, new { old_token_id = old.ID, overlap_minutes = overlap, expires_at = newExpiresAt }));
				await db.SaveChangesAsync();
				await tx.CommitAsync();
			}

			return (token, secret);
		}

		// False when the token is already revoked; a token inside a rotation overlap stops now
		public async Task<bool> Revoke(AppDbContext db, ApiTokenActor actor, ApiToken token, string reason)
		{
			if (reason.Length > ModerationManager.MaximumReasonLength)
			{
				throw Invalid("reason", $"The reason must be {ModerationManager.MaximumReasonLength} characters or fewer.");
			}

			DateTime now = DateTime.UtcNow;
			if (token.RevokedAt != null && token.RevokedAt <= now)
			{
				return false;
			}

			token.RevokedAt = now;
			token.RevokedBy = actor.Label;
			audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "token_revoke", AuditTargetKinds.Token, token.ID, new { reason }, reason));
			await db.SaveChangesAsync();
			return true;
		}

		public async Task<ServiceAccount> CreateServiceAccount(AppDbContext db, ApiTokenActor actor, string name, string description)
		{
			ApiTokenAdmin.CheckServiceAccountName(name);
			ApiTokenAdmin.CheckDescription(description);

			if (await integrations.NameTaken(db, name))
			{
				throw new ApiTokenAdminException($"Service account {name} already exists.", Result.Fail(RestCodes.Conflict));
			}

			var account = new ServiceAccount { Name = name, Description = description, CreatedBy = actor.Label, CreatedAt = DateTime.UtcNow };
			integrations.Add(db, account);
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				await db.SaveChangesAsync();
				audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_create", AuditTargetKinds.ServiceAccount, account.ID, new { name, description }));
				await db.SaveChangesAsync();
				await tx.CommitAsync();
			}

			return account;
		}

		// False when the account already holds it
		public async Task<bool> StageGrant(AppDbContext db, ApiTokenActor actor, ServiceAccount account, string permission)
		{
			ApiTokenAdmin.RefuseStaffOnly(permission);
			if (await integrations.HasPermission(db, account.ID, permission))
			{
				return false;
			}

			integrations.AddPermission(db, new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = permission, GrantedBy = actor.Label, GrantedAt = DateTime.UtcNow });
			audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_grant", AuditTargetKinds.ServiceAccount, account.ID, new { permission, privileged = Permissions.IsPrivileged(permission) }));
			return true;
		}

		// False when the account does not hold it
		public async Task<bool> StageRevokeGrant(AppDbContext db, ApiTokenActor actor, ServiceAccount account, string permission)
		{
			ServiceAccountPermission? existing = await integrations.GetPermissionTracked(db, account.ID, permission);
			if (existing == null)
			{
				return false;
			}

			integrations.RemovePermission(db, existing);
			audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_revoke", AuditTargetKinds.ServiceAccount, account.ID, new { permission }));
			return true;
		}

		// False when the description does not change
		public bool StageDescription(AppDbContext db, ApiTokenActor actor, ServiceAccount account, string description)
		{
			ApiTokenAdmin.CheckDescription(description);
			if (account.Description == description)
			{
				return false;
			}

			string old = account.Description;
			account.Description = description;
			audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_update", AuditTargetKinds.ServiceAccount, account.ID, new { name = account.Name, old_description = old, description }));
			return true;
		}

		// The entry is written even when the state does not change, as the CLI does
		public void StageSetDisabled(AppDbContext db, ApiTokenActor actor, ServiceAccount account, bool bDisabled)
		{
			account.DisabledAt = bDisabled ? DateTime.UtcNow : null;
			audit.AddAuditRow(db, ApiTokenAdmin.Audit(actor, bDisabled ? "sa_disable" : "sa_enable", AuditTargetKinds.ServiceAccount, account.ID, new { name = account.Name }));
		}

		public async Task<(int Total, List<ApiToken> Page)> PageOf(bool bService, Int64 ownerID, int skip, int take)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await tokens.PageOf(db, bService, ownerID, skip, take);
		}

		public async Task<ApiToken?> Get(Int64 tokenID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await tokens.Get(db, tokenID);
		}

		// Privileged scopes stay on the host; other instances follow the cache on the reconcile tick
		public async Task<(ApiToken Token, string Secret)> MintOverHttp(ApiTokenSettings settings, ApiTokenActor actor, ApiTokenOwner owner, string name, List<string> scopes, string? allowedIPs, Func<DateTime> readExpiresAt)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(ApiToken Token, string Secret) minted = await Mint(db, settings, actor, owner, name, scopes, allowedIPs, readExpiresAt, bFromHost: false);
			await tokenCache.Reload(db);
			return minted;
		}

		// Null when the owner has no such token
		public async Task<(ApiToken Token, string Secret)?> RotateOwned(ApiTokenSettings settings, ApiTokenActor actor, bool bService, Int64 ownerID, Int64 tokenID, Func<int> readOverlap, Func<DateTime?> readExpiresAt)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ApiToken? old = await FindOwned(db, bService, ownerID, tokenID);
			if (old == null)
			{
				return null;
			}

			(ApiToken Token, string Secret) rotated = await Rotate(db, settings, actor, old, readOverlap, readExpiresAt, bFromHost: false);
			await tokenCache.Reload(db);
			return rotated;
		}

		// Null when the owner has no such token, false when it was revoked before
		public async Task<bool?> RevokeOwned(ApiTokenActor actor, bool bService, Int64 ownerID, Int64 tokenID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ApiToken? token = await FindOwned(db, bService, ownerID, tokenID);
			if (token == null)
			{
				return null;
			}

			bool bRevoked = await Revoke(db, actor, token, String.Empty);
			await tokenCache.Reload(db);
			return bRevoked;
		}

		private Task<ApiToken?> FindOwned(AppDbContext db, bool bService, Int64 ownerID, Int64 tokenID) =>
			bService ? tokens.GetTrackedOfService(db, tokenID, ownerID) : tokens.GetTrackedOfUser(db, tokenID, ownerID);

		public async Task<ServiceAccount?> GetAccount(Int64 accountID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await integrations.Get(db, accountID);
		}

		public async Task<(int Total, List<ServiceAccountView> Accounts)> AccountPage(int skip, int take)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			int total = await integrations.Count(db);
			List<ServiceAccount> accounts = await integrations.PageByName(db, skip, take);
			List<Int64> ids = accounts.Select(a => a.ID).ToList();
			ILookup<Int64, string> grants = (await integrations.PermissionsAmong(db, ids)).ToLookup(p => p.ServiceAccountID, p => p.Permission);
			Dictionary<Int64, ServiceAccountTokenSummary> summaries = await SummariesOf(db, ids);
			return (total, accounts.Select(a => new ServiceAccountView(a, grants[a.ID].ToList(), summaries.GetValueOrDefault(a.ID))).ToList());
		}

		public async Task<ServiceAccountView?> AccountView(Int64 accountID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ServiceAccount? account = await integrations.Get(db, accountID);
			return account == null ? null : await ViewOf(db, account);
		}

		public async Task<ServiceAccount> CreateAccount(ApiTokenActor actor, string name, string description)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await CreateServiceAccount(db, actor, name, description);
		}

		// Every change is checked before any is staged, and they are saved together; null when there is no such account
		public async Task<ServiceAccountView?> UpdateAccount(Int64 callerID, Int64 accountID, string? description, List<string> add, List<string> remove, bool? bDisabled)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ServiceAccount? account = await integrations.GetTracked(db, accountID);
			if (account == null)
			{
				return null;
			}

			if (add.Count > 0 || remove.Count > 0)
			{
				ApiTokenAdmin.RequireGrantManager(staffRoles, callerID);
			}

			IReadOnlyCollection<string> mine = staffRoles.PermissionsOf(callerID);
			add.ForEach(p => ApiTokenAdmin.CheckHttpGrant(p, mine));
			remove.ForEach(p => ApiTokenAdmin.RequirePermission(p, "grants"));
			if (add.Intersect(remove, StringComparer.Ordinal).Any())
			{
				throw Invalid("grants", "A permission is both added and removed.");
			}

			ApiTokenActor actor = ApiTokenActor.User(callerID);
			// the description check is the last one, so nothing is staged before every change has passed
			if (description != null)
			{
				StageDescription(db, actor, account, description);
			}

			foreach (string permission in add)
			{
				await StageGrant(db, actor, account, permission);
			}

			foreach (string permission in remove)
			{
				await StageRevokeGrant(db, actor, account, permission);
			}

			if (bDisabled is bool bDisable)
			{
				StageSetDisabled(db, actor, account, bDisable);
			}

			await db.SaveChangesAsync();
			await tokenCache.Reload(db);
			return await ViewOf(db, account);
		}

		private async Task<ServiceAccountView> ViewOf(AppDbContext db, ServiceAccount account) =>
			new ServiceAccountView(account, await integrations.PermissionsOf(db, account.ID), (await SummariesOf(db, [account.ID])).GetValueOrDefault(account.ID));

		// The active tokens and the latest token use of each account, counted as the active token limit counts them
		private async Task<Dictionary<Int64, ServiceAccountTokenSummary>> SummariesOf(AppDbContext db, List<Int64> accountIDs)
		{
			DateTime now = DateTime.UtcNow;
			var rows = await tokens.UsageOfServices(db, accountIDs);
			return rows.GroupBy(r => r.Owner).ToDictionary(g => g.Key, g => new ServiceAccountTokenSummary(
				g.Count(r => r.ExpiresAt > now && (r.RevokedAt == null || r.RevokedAt > now)),
				g.Max(r => r.LastUsedAt)));
		}
	}

	public static class IntegrationWiring
	{
		public static IServiceCollection AddIntegrations(this IServiceCollection services)
		{
			// the sign-in adds the registry too, and a host may have the integrations without it
			services.TryAddSingleton<ClientRegistry>();
			return services
				.AddRoles()
				.AddTokenCache()
				.AddSingleton<TokenService>()
				.AddSingleton<IntegrationMemberService>()
				.AddSingleton<IntegrationAdminService>()
				.AddSingleton<IntegrationSelfService>();
		}

		// Token authentication adds these too, and a host may have only one of the two
		public static IServiceCollection AddTokenCache(this IServiceCollection services)
		{
			services.TryAddSingleton<TokenRepository>();
			services.TryAddSingleton<IntegrationRepository>();
			services.TryAddSingleton<ApiTokenCache>();
			return services;
		}
	}
}
