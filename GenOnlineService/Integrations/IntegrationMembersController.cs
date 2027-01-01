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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Staff link players to an integration; every route also takes the staff pages sign-in cookie
	[RequirePermission(Permissions.TokensManage)]
	public sealed class IntegrationMembersController : ApiTokenAdminControllerBase
	{
		private readonly IntegrationMemberService m_members;

		public IntegrationMembersController(StaffRoleMap staffRoles, TokenService tokens, IConfiguration configuration, IntegrationMemberService members, ClientRegistry clients) : base(staffRoles, tokens, configuration, clients)
		{
			m_members = members;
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

			List<IntegrationMemberInfo>? members = await m_members.List(accountID);
			return members != null ? RestResults.Ok(new IntegrationMembersResponse { Members = members }) : RestResults.NotFound("service_account");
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

			return await Answer(async () =>
			{
				try
				{
					IntegrationMemberInfo? member = await m_members.Add(Actor, accountID, body?.Player);
					return member == null ? RestResults.NotFound("service_account") : RestResults.Created(member);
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

			return await m_members.Remove(Actor, accountID, userID) switch
			{
				null => RestResults.NotFound("service_account"),
				true => NoContent(),
				false => RestResults.NotFound("user")
			};
		}
	}
}
