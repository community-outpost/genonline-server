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
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	// A player linked to an integration: the player manages the integration's tokens and sign-in apps under /profile/integrations
	public sealed record IntegrationMemberInfo
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public string AddedBy { get; init; } = "";
		public DateTime AddedAt { get; init; }
	}

	[ApiFixture("get-service_accounts-members.response")]
	public sealed record IntegrationMembersResponse
	{
		public IReadOnlyList<IntegrationMemberInfo> Members { get; init; } = [];
	}

	// player is a player id or Name#tag
	[ApiFixture("post-service_accounts-members.request")]
	public sealed record AddIntegrationMemberRequest
	{
		public string? Player { get; init; }
	}

	public static class IntegrationMembers
	{
		public const int MaxMembers = 20;

		// The sign-in apps an integration's own people may register; staff register more from the staff pages
		public const int MaxMemberApps = 10;

		private static ApiTokenAdminException Refused(string field, string message) => new ApiTokenAdminException(message, Result.Invalid(field));

		private static ApiTokenAdminException NotFound(string what) => new ApiTokenAdminException(what, Result.NotFound(what));

		public static async Task<List<IntegrationMemberInfo>> ListAsync(AppDbContext db, long integrationID)
		{
			List<ServiceAccountMember> rows = await db.ServiceAccountMembers.AsNoTracking().Where(m => m.ServiceAccountID == integrationID).OrderBy(m => m.AddedAt).ThenBy(m => m.UserID).ToListAsync();
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, rows.Select(m => m.UserID).ToList());
			return rows.Select(m => InfoOf(m, names.GetValueOrDefault(m.UserID))).ToList();
		}

		private static IntegrationMemberInfo InfoOf(ServiceAccountMember member, (string Name, int Tag) name) => new IntegrationMemberInfo
		{
			UserId = member.UserID,
			Name = name.Name ?? "",
			Tag = PlayerTags.Of(name.Tag),
			AddedBy = member.AddedBy,
			AddedAt = DateTime.SpecifyKind(member.AddedAt, DateTimeKind.Utc)
		};

		public static Task<bool> IsMemberAsync(AppDbContext db, long integrationID, long userID) =>
			db.ServiceAccountMembers.AsNoTracking().AnyAsync(m => m.ServiceAccountID == integrationID && m.UserID == userID);

		public static Task<List<ServiceAccount>> IntegrationsOfAsync(AppDbContext db, long userID) =>
			db.ServiceAccounts.AsNoTracking().Where(a => db.ServiceAccountMembers.Any(m => m.ServiceAccountID == a.ID && m.UserID == userID)).OrderBy(a => a.Name).ToListAsync();

		public static async Task<IntegrationMemberInfo> AddAsync(AppDbContext db, ApiTokenActor actor, ServiceAccount account, string? player)
		{
			long userID = await SocialPlayers.FindAsync(db, player) ?? throw NotFound("user");
			string? name = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.Username).FirstOrDefaultAsync();
			if (name == null)
			{
				throw NotFound("user");
			}
			if (await IsMemberAsync(db, account.ID, userID))
			{
				throw new ApiTokenAdminException($"Player {userID} is already linked to {account.Name}.", Result.Fail(RestCodes.Conflict));
			}
			if (await db.ServiceAccountMembers.CountAsync(m => m.ServiceAccountID == account.ID) >= MaxMembers)
			{
				throw Refused("player", $"An integration has at most {MaxMembers} linked players.");
			}

			var member = new ServiceAccountMember { ServiceAccountID = account.ID, UserID = userID, AddedBy = actor.Label, AddedAt = DateTime.UtcNow };
			db.ServiceAccountMembers.Add(member);
			db.AuditLog.Add(ApiTokenAdmin.Audit(actor, "sa_member_add", AuditTargetKinds.ServiceAccount, account.ID, new { user_id = userID, name }));
			await db.SaveChangesAsync();
			return InfoOf(member, (await Database.DisplayNames.GetBulk(db, [userID])).GetValueOrDefault(userID));
		}

		// False when the player was not linked
		public static async Task<bool> RemoveAsync(AppDbContext db, ApiTokenActor actor, ServiceAccount account, long userID)
		{
			ServiceAccountMember? member = await db.ServiceAccountMembers.AsTracking().FirstOrDefaultAsync(m => m.ServiceAccountID == account.ID && m.UserID == userID);
			if (member == null)
			{
				return false;
			}

			db.ServiceAccountMembers.Remove(member);
			db.AuditLog.Add(ApiTokenAdmin.Audit(actor, "sa_member_remove", AuditTargetKinds.ServiceAccount, account.ID, new { user_id = userID }));
			await db.SaveChangesAsync();
			return true;
		}
	}

	// What a linked player may do for the integration. The rules of the staff pages apply (a token never carries more than the integration
	// holds, privileged scopes stay on the host), and on top of them: a token carries machine permissions only, as a role permission
	// on a token works on the staff routes and the player is not staff; a banned or inactive player and a disabled integration change
	// nothing; an app is always third party with the default scopes, and one staff turned off stays off; first party, scopes and
	// permissions stay with staff. Revoking stays open throughout, as it only takes access away. The caller reloads the token or client cache
	public static class IntegrationSelfService
	{
		// the field names the rule that refused, for the message the profile page shows
		private static ApiTokenAdminException Refused(string field) => new ApiTokenAdminException(field, Result.Invalid(field));

		// The integration when the player is linked to it, else nothing: a stranger learns nothing about the id
		public static async Task<ServiceAccount?> FindAsync(AppDbContext db, long integrationID, long userID) =>
			await IntegrationMembers.IsMemberAsync(db, integrationID, userID) ? await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == integrationID) : null;

		private static async Task<ServiceAccount> WritableAsync(AppDbContext db, long integrationID, long userID)
		{
			ServiceAccount account = await FindAsync(db, integrationID, userID) ?? throw new ApiTokenAdminException("service_account", Result.NotFound("service_account"));
			// a ban does not end the sign-in to the profile pages, so it is checked here
			string? state = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.State).FirstOrDefaultAsync();
			if (state != UserStates.Active || await Database.Moderation.GetActivePlayBan(db, userID) != null)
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

		public static async Task<(ApiToken Token, string Secret)> MintAsync(AppDbContext db, ApiTokenSettings settings, long integrationID, long userID, string name, List<string> scopes, string? allowedIPs, DateTime expiresAt)
		{
			ServiceAccount account = await WritableAsync(db, integrationID, userID);
			RequireMintable(scopes);
			return await ApiTokenAdmin.Mint(db, settings, ApiTokenActor.IntegrationMember(userID), ApiTokenOwner.Service(account), name, scopes, allowedIPs, () => expiresAt, bFromHost: false);
		}

		private static async Task<ApiToken> TokenAsync(AppDbContext db, long integrationID, long tokenID) =>
			await db.ApiTokens.AsTracking().FirstOrDefaultAsync(t => t.ID == tokenID && t.OwnerServiceID == integrationID) ?? throw new ApiTokenAdminException("token", Result.NotFound("token"));

		// The old token keeps working for the overlap, so the new secret can be put in place first
		public static async Task<(ApiToken Token, string Secret)> RotateAsync(AppDbContext db, ApiTokenSettings settings, long integrationID, long userID, long tokenID, int overlapMinutes)
		{
			await WritableAsync(db, integrationID, userID);
			ApiToken old = await TokenAsync(db, integrationID, tokenID);
			// a token staff made with a role permission is renewed by staff, else the player would hold it for good
			RequireMintable(ApiTokenFormat.ParseScopes(old.Scopes));
			return await ApiTokenAdmin.Rotate(db, settings, ApiTokenActor.IntegrationMember(userID), old, () => overlapMinutes, () => null, bFromHost: false);
		}

		// Revoking stays open while the integration is disabled: it only takes access away
		public static async Task<bool> RevokeAsync(AppDbContext db, long integrationID, long userID, long tokenID)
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
			return await ApiTokenAdmin.Revoke(db, ApiTokenActor.IntegrationMember(userID), token, "Revoked by a linked player on the integration page.");
		}

		public static async Task<(IntegrationClientInfo Client, string? Secret)> CreateAppAsync(IServiceProvider services, AppDbContext db, long integrationID, long userID, string? clientID, string? name, bool bConfidential, IReadOnlyList<string> redirectUris)
		{
			await WritableAsync(db, integrationID, userID);
			if (await db.Clients.CountAsync(c => c.IntegrationID == integrationID) >= IntegrationMembers.MaxMemberApps)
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
			return await IntegrationAdmin.CreateClient(services, ApiTokenActor.IntegrationMember(userID), integrationID, body);
		}

		// Name, redirect URIs, on or off and a new secret; the scopes and the consent page are not the integration's to change
		public static async Task<(IntegrationClientInfo Client, string? Secret)> UpdateAppAsync(IServiceProvider services, AppDbContext db, long integrationID, long userID, string clientID, string? name = null, IReadOnlyList<string>? redirectUris = null, bool? bEnabled = null, bool bRotateSecret = false)
		{
			await WritableAsync(db, integrationID, userID);
			// a first-party app signs players in without the consent page, so where it sends them stays with staff
			if (await db.Clients.AsNoTracking().AnyAsync(c => c.ClientID == clientID && c.IntegrationID == integrationID && c.FirstParty))
			{
				throw Refused("first_party");
			}
			// an app staff switched off stays as staff left it, so it cannot be pointed elsewhere and then switched back on by them unawares
			if ((await TurnedOffByStaffAsync(db, integrationID, [clientID])).Count > 0)
			{
				throw Refused("staff_off");
			}
			var body = new UpdateIntegrationClientRequest { Name = name, RedirectUris = redirectUris, Enabled = bEnabled, RotateSecret = bRotateSecret ? true : null };
			return await IntegrationAdmin.UpdateClient(services, ApiTokenActor.IntegrationMember(userID), integrationID, clientID, body);
		}

		// The switched-off apps of the integration that someone other than its linked players switched off: staff, the CLI, or a turn-off
		// the audit log no longer holds. Read from the last audit row that switched each one off, so it needs no column of its own
		public static async Task<HashSet<string>> TurnedOffByStaffAsync(AppDbContext db, long integrationID, IReadOnlyCollection<string> clientIDs)
		{
			var off = await db.Clients.AsNoTracking().Where(c => c.IntegrationID == integrationID && !c.Enabled && clientIDs.Contains(c.ClientID)).Select(c => new { c.ID, c.ClientID }).ToListAsync();
			var byStaff = new HashSet<string>(StringComparer.Ordinal);
			foreach (var client in off)
			{
				// the details are read here, not in the query: the column is jsonb on PostgreSQL
				List<AuditLogEntry> changes = await db.AuditLog.AsNoTracking()
					.Where(e => e.TargetKind == AuditTargetKinds.Client && e.TargetID == client.ID && (e.Action == "client_disable" || e.Action == "client_update"))
					.OrderByDescending(e => e.ID)
					.Take(TurnOffLookback)
					.ToListAsync();
				AuditLogEntry? last = changes.FirstOrDefault(e => e.Action == "client_disable" || SwitchesOff(e.Details));
				// only a change made on the profile pages counts as theirs: a linked staff member switching it off from the staff pages is staff
				bool bByMember = last != null && last.Source == ModerationSources.IntegrationSelfService && last.ActorKind == AuditActorKinds.User
					&& last.ActorID is long actor && await IntegrationMembers.IsMemberAsync(db, integrationID, actor);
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
	}

	// Staff link players to an integration; every route also takes the staff pages sign-in cookie
	[Authorize(Policy = PermissionPolicies.Prefix + Permissions.TokensManage)]
	public sealed class IntegrationMembersController : ApiTokenAdminControllerBase
	{
		public IntegrationMembersController(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration) : base(dbFactory, configuration)
		{
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the players linked to a service account.")]
		[ProducesResponseType<IntegrationMembersResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/{accountID:long}/members")]
		public async Task<IActionResult> List(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			await using AppDbContext db = await DbFactory.CreateDbContextAsync();
			return await db.ServiceAccounts.AsNoTracking().AnyAsync(a => a.ID == accountID)
				? RestResults.Ok(new IntegrationMembersResponse { Members = await IntegrationMembers.ListAsync(db, accountID) })
				: RestResults.NotFound("service_account");
		}

		[AllowSignInCookie]
		[EndpointSummary("Links a player to a service account, so the player manages its tokens and sign-in apps from the profile pages.")]
		[ProducesResponseType<IntegrationMemberInfo>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(AddIntegrationMemberRequest))]
		[HttpPost("~/api/v1/service_accounts/{accountID:long}/members")]
		public async Task<IActionResult> Add(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(AddIntegrationMemberRequest? body, Failure? malformed) = await ReadBodyAsync<AddIntegrationMemberRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			await using AppDbContext db = await DbFactory.CreateDbContextAsync();
			ServiceAccount? account = await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == accountID);
			if (account == null)
			{
				return RestResults.NotFound("service_account");
			}

			return await Answer(async () =>
			{
				try
				{
					return RestResults.Created(await IntegrationMembers.AddAsync(db, Actor, account, body?.Player));
				}
				catch (DbUpdateException)
				{
					// a concurrent link of the same player hits the primary key
					return RestResults.Fail(RestCodes.Conflict);
				}
			});
		}

		[AllowSignInCookie]
		[EndpointSummary("Removes the link between a player and a service account.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/service_accounts/{accountID:long}/members/{userID:long}")]
		public async Task<IActionResult> Remove(long accountID, long userID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			await using AppDbContext db = await DbFactory.CreateDbContextAsync();
			ServiceAccount? account = await db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == accountID);
			if (account == null)
			{
				return RestResults.NotFound("service_account");
			}

			return await IntegrationMembers.RemoveAsync(db, Actor, account, userID) ? NoContent() : RestResults.NotFound("user");
		}
	}
}
