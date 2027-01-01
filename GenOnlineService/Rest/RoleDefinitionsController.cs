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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GenOnlineService.OpenApi;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// Giving a role to a player stays with the player routes (RolesController). Every change is audited and applies at once
	[ApiController]
	[RequirePermission(Permissions.RolesManage)]
	public sealed class RoleDefinitionsController : ControllerBase
	{
		private readonly RoleService m_roles;

		public RoleDefinitionsController(RoleService roles)
		{
			m_roles = roles;
		}

		private RoleCaller Caller => new(CallerActors.Of(User),
			new HashSet<string>(User.FindAll(TokenPrincipal.PermissionClaim).Select(c => c.Value).Where(Permissions.IsRoleAssignable), StringComparer.Ordinal));

		private async Task<(T? Body, Failure? Failure)> ReadBodyAsync<T>() where T : class
		{
			if (Request.ContentLength == 0)
			{
				return (null, null);
			}

			// only JSON, as [FromBody] enforced: a cross-site form cannot send application/json without a preflight
			if (!Request.HasJsonContentType())
			{
				return (null, Result.Invalid("body"));
			}

			try
			{
				using StreamReader reader = new StreamReader(Request.Body);
				string text = await reader.ReadToEndAsync();
				return String.IsNullOrWhiteSpace(text) ? (null, null) : (JsonSerializer.Deserialize<T>(text, ApiResults.Json), null);
			}
			catch (JsonException ex)
			{
				string field = ex.Path is string path && path.StartsWith("$.", StringComparison.Ordinal) ? path.Substring(2) : "body";
				return (null, Result.Invalid(field));
			}
		}

		[EndpointSummary("Lists the roles with their permissions, from the highest position down.")]
		[ProducesResponseType<RoleListResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/roles")]
		[AllowSignInCookie]
		public async Task<IActionResult> List()
		{
			return RestResults.Ok(await m_roles.ListAsync(Caller));
		}

		[EndpointSummary("Lists every permission a role can hold, with its area and meaning and whether the caller holds it.")]
		[ProducesResponseType<PermissionsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/permissions")]
		[AllowSignInCookie]
		public async Task<IActionResult> Catalog()
		{
			return RestResults.Ok(await m_roles.PermissionsAsync(Caller));
		}

		[EndpointSummary("Creates a role below the caller's own highest role.")]
		[ProducesResponseType<RoleResponse>(StatusCodes.Status201Created)]
		[HttpPost("~/api/v1/roles")]
		[AllowSignInCookie]
		[ApiRequestBody(typeof(RoleWriteRequest))]
		public async Task<IActionResult> Create()
		{
			(RoleWriteRequest? body, Failure? malformed) = await ReadBodyAsync<RoleWriteRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}
			Result<RoleResponse> result = await m_roles.CreateAsync(Caller, body);
			return result.Ok ? RestResults.Created(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Changes a role. Name never changes, an empty color, tag or description clears it, and position or above moves a custom role.")]
		[ProducesResponseType<RoleResponse>(StatusCodes.Status200OK)]
		[HttpPatch("~/api/v1/roles/{name}")]
		[AllowSignInCookie]
		[ApiRequestBody(typeof(RoleWriteRequest))]
		public async Task<IActionResult> Update(string name)
		{
			(RoleWriteRequest? body, Failure? malformed) = await ReadBodyAsync<RoleWriteRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}
			Result<RoleResponse> result = await m_roles.UpdateAsync(Caller, name, body);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Puts the roles in a new order. Takes every role except everyone, highest first, and moves only the roles below the caller's own highest role.")]
		[ProducesResponseType<RoleListResponse>(StatusCodes.Status200OK)]
		[HttpPut("~/api/v1/roles/order")]
		[AllowSignInCookie]
		[ApiRequestBody(typeof(RoleOrderRequest))]
		public async Task<IActionResult> Reorder()
		{
			(RoleOrderRequest? body, Failure? malformed) = await ReadBodyAsync<RoleOrderRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}
			Result<RoleListResponse> result = await m_roles.ReorderAsync(Caller, body);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Deletes a custom role and takes it from everyone who held it.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/roles/{name}")]
		[AllowSignInCookie]
		public async Task<IActionResult> Delete(string name)
		{
			Result<Empty> result = await m_roles.DeleteAsync(Caller, name);
			return result.Ok ? NoContent() : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Lists who holds a role, newest first, one page at a time.")]
		[ProducesResponseType<RoleMembersResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/roles/{name}/members")]
		[AllowSignInCookie]
		public async Task<IActionResult> Members(string name)
		{
			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}

			(Result<RoleMembersResponse> members, int? total) = await m_roles.MembersAsync(name, page);
			if (!members.Ok)
			{
				return RestResults.Fail(members.Code!, members.Params);
			}
			if (total != null)
			{
				Paging.WriteOffsetHeaders(HttpContext, page, total.Value);
			}
			return RestResults.Ok(members.Data!);
		}
	}
}
