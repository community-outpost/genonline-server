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
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	[ApiController]
	[Authorize]
	public sealed class StaffMatchesController : ControllerBase
	{
		private readonly MatchReadService m_matches;
		private readonly IAuthorizationService m_authorization;

		public StaffMatchesController(MatchReadService matches, IAuthorizationService authorization)
		{
			m_matches = matches;
			m_authorization = authorization;
		}

		// Running and finished matches, newest first, offset paged; past 10,000 rows the answer carries no X-Total
		[AllowSignInCookie]
		[EndpointSummary("Searches matches for the staff pages.")]
		[ProducesResponseType<StaffMatchListResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.PlayerRecords)]
		[HttpGet("~/api/v1/matches/search")]
		public async Task<IActionResult> Search()
		{
			(StaffMatchListArgs args, Failure? failure) = StaffMatchActions.ReadList(Request.Query);
			if (failure == null)
			{
				(OffsetPage page, Failure? pageFailure) = Paging.ReadOffset(Request);
				if (pageFailure == null)
				{
					bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
					(Database.StaffMatchList list, StaffMatchListResponse response) = await m_matches.SearchAsync(args, antiCheat, page.Skip, page.PerPage, HttpContext.RequestAborted);
					if (list.Total is int total)
					{
						Paging.WriteOffsetHeaders(HttpContext, page, total);
					}
					else
					{
						Paging.WriteOffsetHeaders(HttpContext, page, list.HasNext);
					}
					return RestResults.Ok(response);
				}
				failure = pageFailure;
			}
			return RestResults.Fail(failure.Value);
		}
	}
}
