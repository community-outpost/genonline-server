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
using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace GenOnlineService.Rest
{
	// What a linked player may do for the integration. The rules of the staff pages apply (a token never carries more than the integration
	// holds, privileged scopes stay on the host), and on top of them: a token carries machine permissions only, as a role permission
	// on a token works on the staff routes and the player is not staff; a banned or inactive player and a disabled integration change
	// nothing; an app is always third party with the default scopes, and one staff turned off stays off; first party, scopes and
	// permissions stay with staff. Revoking stays open throughout, as it only takes access away. The methods without a context reload the
	// token or client cache; the others leave that to the caller
	public sealed class IntegrationSelfService(IDbContextFactory<AppDbContext> dbFactory, IntegrationRepository integrations, TokenRepository tokens, TokenService tokenService, IntegrationMemberService members, IntegrationAdminService admin, Identity.UserRepository users, SanctionRepository sanctions, ClientRegistry registry, ApiTokenCache tokenCache)
	{
		// the field names the rule that refused, for the message the profile page shows
		private static ApiTokenAdminException Refused(string field) => new ApiTokenAdminException(field, Result.Invalid(field));

		// The integration when the player is linked to it, else nothing: a stranger learns nothing about the id
		public async Task<ServiceAccount?> FindAsync(AppDbContext db, long integrationID, long userID) =>
			await members.IsMemberAsync(db, integrationID, userID) ? await integrations.Get(db, integrationID) : null;

		private async Task<ServiceAccount> WritableAsync(AppDbContext db, long integrationID, long userID)
		{
			ServiceAccount account = await FindAsync(db, integrationID, userID) ?? throw new ApiTokenAdminException("service_account", Result.NotFound("service_account"));
			// a ban does not end the sign-in to the profile pages, so it is checked here
			string? state = await users.StateOf(db, userID);
			if (state != UserStates.Active || await sanctions.GetActivePlayBan(db, userID) != null)
			{
				throw Refused("banned");
			}
			return account.DisabledAt == null ? account : throw Refused("disabled");
		}

		// A role permission on an integration's token acts on the staff routes, so only staff put one there
		public static bool IsMintable(string permission) => Permissions.IsMachine(permission) && !Permissions.IsPrivileged(permission);

		private static void RequireMintable(IEnumerable<string> scopes)
		{
			// a privileged scope is refused by Mint and Rotate themselves
			if (scopes.Any(s => Permissions.IsKnown(s) && !Permissions.IsMachine(s)))
			{
				throw Refused("staff_permission");
			}
		}

		public async Task<(ApiToken Token, string Secret)> MintAsync(AppDbContext db, ApiTokenSettings settings, long integrationID, long userID, string name, List<string> scopes, string? allowedIPs, DateTime expiresAt)
		{
			ServiceAccount account = await WritableAsync(db, integrationID, userID);
			RequireMintable(scopes);
			return await tokenService.Mint(db, settings, ApiTokenActor.IntegrationMember(userID), ApiTokenOwner.Service(account), name, scopes, allowedIPs, () => expiresAt, bFromHost: false);
		}

		private async Task<ApiToken> TokenAsync(AppDbContext db, long integrationID, long tokenID) =>
			await tokens.GetTrackedOfService(db, tokenID, integrationID) ?? throw new ApiTokenAdminException("token", Result.NotFound("token"));

		// The old token keeps working for the overlap, so the new secret can be put in place first
		public async Task<(ApiToken Token, string Secret)> RotateAsync(AppDbContext db, ApiTokenSettings settings, long integrationID, long userID, long tokenID, int overlapMinutes)
		{
			await WritableAsync(db, integrationID, userID);
			ApiToken old = await TokenAsync(db, integrationID, tokenID);
			// a token staff made with a role permission is renewed by staff, else the player would hold it for good
			RequireMintable(ApiTokenFormat.ParseScopes(old.Scopes));
			return await tokenService.Rotate(db, settings, ApiTokenActor.IntegrationMember(userID), old, () => overlapMinutes, () => null, bFromHost: false);
		}

		// Revoking stays open while the integration is disabled: it only takes access away
		public async Task<bool> RevokeAsync(AppDbContext db, long integrationID, long userID, long tokenID)
		{
			if (await FindAsync(db, integrationID, userID) == null)
			{
				throw new ApiTokenAdminException("service_account", Result.NotFound("service_account"));
			}
			ApiToken token = await TokenAsync(db, integrationID, tokenID);
			if (ApiTokenFormat.ParseScopes(token.Scopes).Any(Permissions.IsPrivileged))
			{
				throw new ApiTokenAdminException("privileged", Result.Forbidden(Permissions.TokensManage));
			}
			return await tokenService.Revoke(db, ApiTokenActor.IntegrationMember(userID), token, "Revoked by a linked player on the integration page.");
		}

		public async Task<(IntegrationClientInfo Client, string? Secret)> CreateAppAsync(AppDbContext db, long integrationID, long userID, string? clientID, string? name, bool bConfidential, IReadOnlyList<string> redirectUris)
		{
			await WritableAsync(db, integrationID, userID);
			if (await ClientStore.CountOfIntegration(db, integrationID) >= IntegrationMemberService.MaxMemberApps)
			{
				throw Refused("apps");
			}

			var body = new CreateIntegrationClientRequest
			{
				ClientId = clientID,
				Name = name,
				Type = bConfidential ? OpenIddictConstants.ClientTypes.Confidential : OpenIddictConstants.ClientTypes.Public,
				ThirdParty = true,
				RedirectUris = redirectUris
			};
			return await admin.CreateClient(ApiTokenActor.IntegrationMember(userID), integrationID, body);
		}

		// Name, redirect URIs, on or off and a new secret; the scopes and the consent page are not the integration's to change
		public async Task<(IntegrationClientInfo Client, string? Secret)> UpdateAppAsync(AppDbContext db, long integrationID, long userID, string clientID, string? name = null, IReadOnlyList<string>? redirectUris = null, bool? bEnabled = null, bool bRotateSecret = false)
		{
			await WritableAsync(db, integrationID, userID);
			// a first-party app signs players in without the consent page, so where it sends them stays with staff
			if (await ClientStore.IsFirstPartyOfIntegration(db, clientID, integrationID))
			{
				throw Refused("first_party");
			}
			// an app staff switched off stays as staff left it, so it cannot be pointed elsewhere and then switched back on by them unawares
			if ((await TurnedOffByStaffAsync(db, integrationID, [clientID])).Count > 0)
			{
				throw Refused("staff_off");
			}
			var body = new UpdateIntegrationClientRequest { Name = name, RedirectUris = redirectUris, Enabled = bEnabled, RotateSecret = bRotateSecret ? true : null };
			return await admin.UpdateClient(ApiTokenActor.IntegrationMember(userID), integrationID, clientID, body);
		}

		// The switched-off apps of the integration that someone other than its linked players switched off: staff, the CLI, or a turn-off
		// the audit log no longer holds. Read from the last audit row that switched each one off, so it needs no column of its own
		public async Task<HashSet<string>> TurnedOffByStaffAsync(AppDbContext db, long integrationID, IReadOnlyCollection<string> clientIDs)
		{
			List<(long ID, string ClientID)> off = await ClientStore.DisabledOfIntegration(db, integrationID, clientIDs);
			var byStaff = new HashSet<string>(StringComparer.Ordinal);
			foreach (var client in off)
			{
				// the details are read here, not in the query: the column is jsonb on PostgreSQL
				List<AuditLogEntry> changes = await integrations.ClientChanges(db, client.ID, TurnOffLookback);
				AuditLogEntry? last = changes.FirstOrDefault(e => e.Action == "client_disable" || SwitchesOff(e.Details));
				// only a change made on the profile pages counts as theirs: a linked staff member switching it off from the staff pages is staff
				bool bByMember = last != null && last.Source == ModerationSources.IntegrationSelfService && last.ActorKind == AuditActorKinds.User
					&& last.ActorID is long actor && await members.IsMemberAsync(db, integrationID, actor);
				if (!bByMember)
				{
					byStaff.Add(client.ClientID);
				}
			}
			return byStaff;
		}

		// how far back the audit log is read for the last switch-off; an older one counts as staff's
		private const int TurnOffLookback = 50;

		// a client_update row whose changes set enabled to false, as IntegrationAdmin and the clients CLI write it
		private static bool SwitchesOff(string? details)
		{
			if (details == null)
			{
				return false;
			}
			try
			{
				using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(details);
				return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
					&& document.RootElement.TryGetProperty("changes", out System.Text.Json.JsonElement changed)
					&& changed.ValueKind == System.Text.Json.JsonValueKind.Object
					&& changed.TryGetProperty("enabled", out System.Text.Json.JsonElement enabled)
					&& enabled.ValueKind == System.Text.Json.JsonValueKind.False;
			}
			catch (System.Text.Json.JsonException)
			{
				return false;
			}
		}

		// What the integration's page shows, null when the player is not linked to it
		public async Task<IntegrationOverview?> OverviewAsync(long integrationID, long userID, DateTime now)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ServiceAccount? integration = await FindAsync(db, integrationID, userID);
			return integration == null ? null : new IntegrationOverview(integration, await integrations.PermissionsOf(db, integrationID), await integrations.LiveTokensOf(db, integrationID, now));
		}

		public async Task<HashSet<string>> TurnedOffByStaffAsync(long integrationID, IReadOnlyCollection<string> clientIDs)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await TurnedOffByStaffAsync(db, integrationID, clientIDs);
		}

		// Other instances follow on the reconcile tick, as after a change on the staff pages
		public async Task<string> MintAsync(ApiTokenSettings settings, long integrationID, long userID, string name, List<string> scopes, string? allowedIPs, DateTime expiresAt)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(_, string secret) = await MintAsync(db, settings, integrationID, userID, name, scopes, allowedIPs, expiresAt);
			await tokenCache.Reload(db);
			return secret;
		}

		public async Task<string> RotateAsync(ApiTokenSettings settings, long integrationID, long userID, long tokenID, int overlapMinutes)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(_, string secret) = await RotateAsync(db, settings, integrationID, userID, tokenID, overlapMinutes);
			await tokenCache.Reload(db);
			return secret;
		}

		public async Task RevokeAsync(long integrationID, long userID, long tokenID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await RevokeAsync(db, integrationID, userID, tokenID);
			await tokenCache.Reload(db);
		}

		public async Task<(IntegrationClientInfo Client, string? Secret)> CreateAppAsync(long integrationID, long userID, string? clientID, string? name, bool bConfidential, IReadOnlyList<string> redirectUris)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(IntegrationClientInfo, string?) created = await CreateAppAsync(db, integrationID, userID, clientID, name, bConfidential, redirectUris);
			await registry.Reload(db);
			return created;
		}

		public async Task<(IntegrationClientInfo Client, string? Secret)> UpdateAppAsync(long integrationID, long userID, string clientID, string? name = null, IReadOnlyList<string>? redirectUris = null, bool? bEnabled = null, bool bRotateSecret = false)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(IntegrationClientInfo, string?) updated = await UpdateAppAsync(db, integrationID, userID, clientID, name, redirectUris, bEnabled, bRotateSecret);
			await registry.Reload(db);
			return updated;
		}
	}

	public sealed record IntegrationOverview(ServiceAccount Integration, List<string> Permissions, List<ApiToken> LiveTokens);
}
