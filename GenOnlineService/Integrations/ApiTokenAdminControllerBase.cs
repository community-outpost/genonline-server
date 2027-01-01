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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// Only a staff web session, never a gopat- token or a game client session
	[ApiController]
	[Authorize]
	public abstract class ApiTokenAdminControllerBase : ControllerBase
	{
		protected ApiTokenAdminControllerBase(StaffRoleMap staffRoles, TokenService tokens, IConfiguration configuration, ClientRegistry clients)
		{
			Roles = staffRoles;
			Clients = clients;
			Tokens = tokens;
			Settings = ApiTokenSettings.Read(configuration);
		}

		protected StaffRoleMap Roles { get; }

		protected TokenService Tokens { get; }

		protected ApiTokenSettings Settings { get; }

		protected ClientRegistry Clients { get; }

		protected Int64 Me => RealtimeClaims.UserID(User);

		protected ApiTokenActor Actor => ApiTokenActor.User(Me);

		protected IActionResult? RequireWebSession()
		{
			return ApiTokenAdmin.CallerOf(User, Clients) == ApiTokenCallers.WebSession ? null : RestResults.Fail(Result.Forbidden(Permissions.TokensManage));
		}

		// Personal tokens are only for users holding at least one permission that needs a second factor
		protected IActionResult? RequireStaffWebSession()
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			return Permissions.AnyNeedsTwoFactor(Roles.PermissionsOf(Me)) ? null : RestResults.Fail(ErrorCodes.Forbidden);
		}

		protected static async Task<IActionResult> Answer(Func<Task<IActionResult>> action)
		{
			try
			{
				return await action();
			}
			catch (ApiTokenAdminException ex)
			{
				return RestResults.Fail(ex.Failure);
			}
		}

		protected async Task<(T? Body, Failure? Failure)> ReadBodyAsync<T>() where T : class
		{
			try
			{
				using StreamReader reader = new StreamReader(Request.Body);
				string text = await reader.ReadToEndAsync();
				if (String.IsNullOrWhiteSpace(text))
				{
					return (null, null);
				}
				return (JsonSerializer.Deserialize<T>(text, ApiResults.Json), null);
			}
			catch (JsonException ex)
			{
				string field = ex.Path is string path && path.StartsWith("$.", StringComparison.Ordinal) ? path.Substring(2) : "body";
				return (null, Result.Invalid(field));
			}
		}

		protected string? QueryValue(string name) => Request.Query.TryGetValue(name, out var value) ? value.ToString() : null;

		protected static PersonalAccessTokenInfo InfoOf(ApiToken token) => new PersonalAccessTokenInfo
		{
			Id = token.ID,
			Name = token.Name,
			Scopes = ApiTokenFormat.ParseScopes(token.Scopes),
			CreatedAt = token.CreatedAt,
			ExpiresAt = token.ExpiresAt,
			LastUsedAt = token.LastUsedAt,
			LastUsedIp = token.LastUsedIP,
			RevokedAt = token.RevokedAt,
			TokenLast4 = token.TokenLast4,
			AllowedIps = AllowedIPsOf(token)
		};

		// The only answer that carries the secret
		protected static CreatedPersonalAccessToken CreatedOf(ApiToken token, string secret) => new CreatedPersonalAccessToken
		{
			Id = token.ID,
			Name = token.Name,
			Scopes = ApiTokenFormat.ParseScopes(token.Scopes),
			CreatedAt = token.CreatedAt,
			ExpiresAt = token.ExpiresAt,
			LastUsedAt = token.LastUsedAt,
			LastUsedIp = token.LastUsedIP,
			RevokedAt = token.RevokedAt,
			TokenLast4 = token.TokenLast4,
			AllowedIps = AllowedIPsOf(token),
			Token = secret
		};

		private static IReadOnlyList<string> AllowedIPsOf(ApiToken token) =>
			String.IsNullOrWhiteSpace(token.AllowedIPs) ? [] : token.AllowedIPs.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		protected async Task<IActionResult> ListTokens(bool bService, Int64 ownerID)
		{
			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}

			(int total, List<ApiToken> tokens) = await Tokens.PageOf(bService, ownerID, page.Skip, page.PerPage);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(new PersonalAccessTokensResponse { PersonalAccessTokens = tokens.Select(InfoOf).ToList() });
		}

		// Privileged scopes stay CLI only
		protected async Task<IActionResult> MintToken(ApiTokenOwner owner)
		{
			(CreatePersonalAccessTokenRequest? body, Failure? malformed) = await ReadBodyAsync<CreatePersonalAccessTokenRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			body ??= new CreatePersonalAccessTokenRequest();
			List<string> scopes = ApiTokenFormat.ParseScopes(String.Join(' ', body.Scopes ?? []));
			string? allowedIPs = body.AllowedIps is { Count: > 0 } ips ? String.Join(',', ips) : null;

			return await Answer(async () =>
			{
				(ApiToken token, string secret) = await Tokens.MintOverHttp(Settings, Actor, owner, (body.Name ?? String.Empty).Trim(), scopes, allowedIPs,
					() => ApiTokenAdmin.ParseExpiresAt(body.ExpiresAt));
				return RestResults.Created(CreatedOf(token, secret));
			});
		}

		// ?overlap_minutes= (0 to 1440, default 0) keeps the old token working that long; ?expires_at= replaces the old lifetime
		// A token of another owner answers not_found {what: token}
		protected async Task<IActionResult> RotateToken(bool bService, Int64 ownerID, Int64 tokenID)
		{
			return await Answer(async () =>
			{
				(ApiToken Token, string Secret)? rotated = await Tokens.RotateOwned(Settings, Actor, bService, ownerID, tokenID,
					() => ApiTokenAdmin.CheckOverlap(QueryValue("overlap_minutes")),
					() => QueryValue("expires_at") is string text ? ApiTokenAdmin.ParseExpiresAt(text) : null);
				return rotated is (ApiToken token, string secret) ? RestResults.Created(CreatedOf(token, secret)) : RestResults.NotFound("token");
			});
		}

		// 204 also for a token revoked before, which changes nothing
		protected async Task<IActionResult> RevokeToken(bool bService, Int64 ownerID, Int64 tokenID)
		{
			return await Answer(async () => await Tokens.RevokeOwned(Actor, bService, ownerID, tokenID) == null ? RestResults.NotFound("token") : NoContent());
		}
	}
}
