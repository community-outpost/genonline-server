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
using GenOnlineService.Api;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Privileged grants and tokens stay CLI only. Every route also takes the staff pages' sign-in cookie
	[RequirePermission(Permissions.TokensManage)]
	public sealed class ServiceAccountsController : ApiTokenAdminControllerBase
	{
		public ServiceAccountsController(StaffRoleMap staffRoles, TokenService tokens, IConfiguration configuration, ClientRegistry clients) : base(staffRoles, tokens, configuration, clients)
		{
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the service accounts of integrations.")]
		[ProducesResponseType<ServiceAccountsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts")]
		public async Task<IActionResult> List()
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}

			(int total, List<ServiceAccountView> accounts) = await Tokens.AccountPage(page.Skip, page.PerPage);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(new ServiceAccountsResponse { ServiceAccounts = accounts.Select(InfoOf).ToList() });
		}

		// Privileged ones are listed and never grantable here; an admin grants a machine permission, and a role permission while holding it
		[AllowSignInCookie]
		[EndpointSummary("Lists the permissions a service account may hold and which of them the caller may grant.")]
		[ProducesResponseType<ServiceAccountPermissionsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/permissions")]
		public IActionResult ListPermissions()
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			bool bMayManage = ApiTokenAdmin.MayManageGrants(Roles, Me);
			return RestResults.Ok(new ServiceAccountPermissionsResponse { Permissions = ApiTokenAdmin.PermissionCatalog(Roles.PermissionsOf(Me), bMayManage), MayManage = bMayManage });
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads one service account.")]
		[ProducesResponseType<ServiceAccountInfo>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/{accountID:long}")]
		public async Task<IActionResult> Get(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			ServiceAccountView? view = await Tokens.AccountView(accountID);
			return view == null ? RestResults.NotFound("service_account") : RestResults.Ok(InfoOf(view));
		}

		[AllowSignInCookie]
		[EndpointSummary("Creates a service account.")]
		[ProducesResponseType<ServiceAccountInfo>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(CreateServiceAccountRequest))]
		[HttpPost("~/api/v1/service_accounts")]
		public async Task<IActionResult> Create()
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(CreateServiceAccountRequest? body, Failure? malformed) = await ReadBodyAsync<CreateServiceAccountRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			return await Answer(async () =>
			{
				try
				{
					ServiceAccount account = await Tokens.CreateAccount(Actor, body?.Name ?? String.Empty, (body?.Description ?? String.Empty).Trim());
					return RestResults.Created(InfoOf(new ServiceAccountView(account, [], default)));
				}
				catch (DbUpdateException)
				{
					// a concurrent create of the same name hits the unique index
					return RestResults.Fail(RestCodes.Conflict);
				}
			});
		}

		[AllowSignInCookie]
		[EndpointSummary("Changes the description, the state or the permissions of a service account.")]
		[ProducesResponseType<ServiceAccountInfo>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(UpdateServiceAccountRequest))]
		[HttpPatch("~/api/v1/service_accounts/{accountID:long}")]
		public async Task<IActionResult> Update(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(UpdateServiceAccountRequest? body, Failure? malformed) = await ReadBodyAsync<UpdateServiceAccountRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			List<string> add = (body?.Grants?.Add ?? []).Distinct(StringComparer.Ordinal).ToList();
			List<string> remove = (body?.Grants?.Remove ?? []).Distinct(StringComparer.Ordinal).ToList();
			return await Answer(async () => await Tokens.UpdateAccount(Me, accountID, body?.Description?.Trim(), add, remove, body?.Disabled) is ServiceAccountView view
				? RestResults.Ok(InfoOf(view))
				: RestResults.NotFound("service_account"));
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the tokens of a service account.")]
		[ProducesResponseType<PersonalAccessTokensResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/{accountID:long}/personal_access_tokens")]
		public async Task<IActionResult> ListAccountTokens(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			return await Tokens.GetAccount(accountID) == null ? RestResults.NotFound("service_account") : await ListTokens(true, accountID);
		}

		[AllowSignInCookie]
		[EndpointSummary("Creates a token for a service account; the answer is the only time the secret is shown.")]
		[ProducesResponseType<CreatedPersonalAccessToken>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(CreatePersonalAccessTokenRequest))]
		[HttpPost("~/api/v1/service_accounts/{accountID:long}/personal_access_tokens")]
		public async Task<IActionResult> CreateToken(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			ServiceAccount? account = await Tokens.GetAccount(accountID);
			return account == null ? RestResults.NotFound("service_account") : await MintToken(ApiTokenOwner.Service(account));
		}

		// Same query as the personal token rotate
		[AllowSignInCookie]
		[EndpointSummary("Replaces a token of a service account with a new secret.")]
		[ProducesResponseType<CreatedPersonalAccessToken>(StatusCodes.Status201Created)]
		[HttpPost("~/api/v1/service_accounts/{accountID:long}/personal_access_tokens/{tokenID:long}/rotate")]
		public async Task<IActionResult> RotateAccountToken(long accountID, long tokenID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			return await RotateToken(true, accountID, tokenID);
		}

		[AllowSignInCookie]
		[EndpointSummary("Revokes a token of a service account.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/service_accounts/{accountID:long}/personal_access_tokens/{tokenID:long}")]
		public async Task<IActionResult> RevokeAccountToken(long accountID, long tokenID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			return await RevokeToken(true, accountID, tokenID);
		}

		private static ServiceAccountInfo InfoOf(ServiceAccountView view) => InfoOf(view.Account, view.Grants, view.Tokens);

		private static ServiceAccountInfo InfoOf(ServiceAccount account, IEnumerable<string> grants, ServiceAccountTokenSummary tokens) => new ServiceAccountInfo
		{
			Id = account.ID,
			Name = account.Name,
			Description = String.IsNullOrEmpty(account.Description) ? null : account.Description,
			CreatedAt = account.CreatedAt,
			DisabledAt = account.DisabledAt,
			Permissions = grants.OrderBy(p => p, StringComparer.Ordinal).ToList(),
			ActiveTokens = tokens.Active,
			LastTokenUsedAt = tokens.LastUsedAt
		};
	}
}
