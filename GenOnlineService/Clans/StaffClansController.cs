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
	[AllowSignInCookie]
	[RequirePermission(Permissions.GroupsManage)]
	public sealed class StaffClansController : ControllerBase
	{
		private readonly StaffClanReads m_reads;
		private readonly IAuthorizationService m_authorization;
		private readonly ClanService m_clans;

		public StaffClansController(StaffClanReads reads, ClanService clans, IAuthorizationService authorization)
		{
			m_clans = clans;
			m_reads = reads;
			m_authorization = authorization;
		}

		[EndpointSummary("Lists the clans by name, or those a search finds.")]
		[EndpointDescription("query: a number finds the clan with that id and the clan of the account with that id; text finds clans whose name or tag holds it, and a tag that looks the same. Paged (page, per_page up to 100, X-Total).")]
		[ProducesResponseType<StaffClanList>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/clans")]
		public async Task<IActionResult> List([FromQuery] string? query)
		{
			if (query != null && query.Length > StaffClanReads.MaximumQueryLength)
			{
				return RestResults.Invalid("query");
			}
			(OffsetPage page, Failure? bad) = Paging.ReadOffset(Request);
			if (bad != null)
			{
				return RestResults.Fail(bad.Value);
			}
			(StaffClanList list, int total) = await m_reads.ListAsync(query, page, HttpContext.RequestAborted);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(list);
		}

		[EndpointSummary("Creates a clan owned by another player.")]
		[EndpointDescription("The same name, tag, description, account age and one clan per player rules as a player founding a clan in the game. A tag kept for staff and official teams needs clans.tags_unrestricted of the caller, and an owner whose account is too new needs clans.age_unrestricted of the caller. The audit row names the caller and the owner.")]
		[ProducesResponseType<CreateGroupResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/clans")]
		public async Task<IActionResult> Create([FromBody] StaffCreateClanRequest? body)
		{
			if (body == null)
			{
				return RestResults.Invalid("owner_id");
			}
			var caller = new GroupCaller(RealtimeClaims.UserID(User), CallerActors.Of(User), Manage: true);
			var request = new CreateGroupRequest { Kind = GroupKind.Clan, Name = body.Name, Tag = body.Tag, Description = String.IsNullOrEmpty(body.Description) ? null : body.Description };
			return ApiResults.Answer(await m_clans.CreateForAsync(caller, body.OwnerId, request));
		}

		[EndpointSummary("Shows a clan with its members and its open invites.")]
		[EndpointDescription("Rename, retag, disband, the member limit and removing a member go through the group routes: PATCH /api/v1/groups/{id}/clan, DELETE /api/v1/groups/{id}, PUT /api/v1/groups/{id}/member_limit and DELETE /api/v1/groups/{id}/members/{user_id}.")]
		[ProducesResponseType<StaffClanDetail>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/clans/{clanID:long}")]
		public async Task<IActionResult> Get(long clanID)
		{
			bool unrestricted = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.ClansTagsUnrestricted))).Succeeded;
			StaffClanDetail? clan = await m_reads.GetAsync(clanID, unrestricted, HttpContext.RequestAborted);
			return clan == null ? RestResults.NotFound("group") : RestResults.Ok(clan);
		}
	}
}
