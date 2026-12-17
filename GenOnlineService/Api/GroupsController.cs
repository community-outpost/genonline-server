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

using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Api
{
	using GenOnlineService.Realtime;

	// The staff clan pages of /admin call the clan changes with the sign-in cookie, under the same rules as a game client
	public sealed class GroupsController : ApiControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public GroupsController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		private async Task<GroupCaller> CallerAsync() => new(Me, CallerActors.Of(User), await RequirePermissionAsync(Permissions.GroupsManage) == null);

		[EndpointSummary("Creates a chat group, a clan or a staff group owned by the caller.")]
		[ProducesResponseType<CreateGroupResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(CreateGroupRequest))]
		[HttpPost("~/api/v1/groups")]
		public async Task<IActionResult> Create()
		{
			(CreateGroupRequest? body, Failure? malformed) = await ReadBodyAsync<CreateGroupRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.Answer(await GroupActions.CreateAsync(m_dbFactory, await CallerAsync(), body ?? new CreateGroupRequest()));
		}

		[EndpointSummary("Adds members to a chat group.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(AddGroupMembersRequest))]
		[HttpPost("~/api/v1/groups/{groupID:long}/members")]
		public async Task<IActionResult> AddMembers(long groupID)
		{
			(AddGroupMembersRequest? body, Failure? malformed) = await ReadBodyAsync<AddGroupMembersRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await GroupActions.AddMembersAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new AddGroupMembersRequest()));
		}

		[EndpointSummary("Removes a member from a chat group, or leaves it.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[AllowSignInCookie]
		[HttpDelete("~/api/v1/groups/{groupID:long}/members/{userID:long}")]
		public async Task<IActionResult> RemoveMember(long groupID, long userID) => ApiResults.NoContent(await GroupActions.RemoveMemberAsync(m_dbFactory, await CallerAsync(), groupID, userID));

		[EndpointSummary("Renames a chat group or clears its name.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(RenameGroupRequest))]
		[HttpPatch("~/api/v1/groups/{groupID:long}")]
		public async Task<IActionResult> Rename(long groupID)
		{
			(RenameGroupRequest? body, Failure? malformed) = await ReadBodyAsync<RenameGroupRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await GroupActions.RenameAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new RenameGroupRequest()));
		}

		[EndpointSummary("Changes the name, tag or description of a clan.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(UpdateClanRequest))]
		[AllowSignInCookie]
		[HttpPatch("~/api/v1/groups/{groupID:long}/clan")]
		public async Task<IActionResult> UpdateClan(long groupID)
		{
			(UpdateClanRequest? body, Failure? malformed) = await ReadBodyAsync<UpdateClanRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await ClanActions.UpdateAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new UpdateClanRequest()));
		}

		[EndpointSummary("Invites players to a clan, officers and the owner only.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(AddGroupMembersRequest))]
		[HttpPost("~/api/v1/groups/{groupID:long}/invites")]
		public async Task<IActionResult> Invite(long groupID)
		{
			(AddGroupMembersRequest? body, Failure? malformed) = await ReadBodyAsync<AddGroupMembersRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await ClanActions.InviteAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new AddGroupMembersRequest()));
		}

		[EndpointSummary("Revokes the open clan invite of a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/groups/{groupID:long}/invites/{userID:long}")]
		public async Task<IActionResult> RevokeInvite(long groupID, long userID) => ApiResults.NoContent(await ClanActions.RevokeInviteAsync(m_dbFactory, await CallerAsync(), groupID, userID));

		[EndpointSummary("Accepts a clan invite and joins the clan.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpPost("~/api/v1/me/group_invites/{groupID:long}/accept")]
		public async Task<IActionResult> AcceptInvite(long groupID) => ApiResults.NoContent(await ClanActions.AcceptInviteAsync(m_dbFactory, await CallerAsync(), groupID));

		[EndpointSummary("Declines a clan invite.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/me/group_invites/{groupID:long}")]
		public async Task<IActionResult> DeclineInvite(long groupID) => ApiResults.NoContent(await ClanActions.DeclineInviteAsync(m_dbFactory, await CallerAsync(), groupID));

		[EndpointSummary("Makes a clan member an officer or a member, owner only.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(SetRankRequest))]
		[HttpPut("~/api/v1/groups/{groupID:long}/members/{userID:long}/rank")]
		public async Task<IActionResult> SetRank(long groupID, long userID)
		{
			(SetRankRequest? body, Failure? malformed) = await ReadBodyAsync<SetRankRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await ClanActions.SetRankAsync(m_dbFactory, await CallerAsync(), groupID, userID, body ?? new SetRankRequest()));
		}

		[EndpointSummary("Hands a clan to another member, owner only.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(TransferOwnerRequest))]
		[HttpPut("~/api/v1/groups/{groupID:long}/owner")]
		public async Task<IActionResult> Transfer(long groupID)
		{
			(TransferOwnerRequest? body, Failure? malformed) = await ReadBodyAsync<TransferOwnerRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await ClanActions.TransferAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new TransferOwnerRequest()));
		}

		[EndpointSummary("Disbands a clan, its owner or groups.manage, or a staff group, groups.manage.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[AllowSignInCookie]
		[HttpDelete("~/api/v1/groups/{groupID:long}")]
		public async Task<IActionResult> Disband(long groupID) => ApiResults.NoContent(await ClanActions.DisbandAsync(m_dbFactory, await CallerAsync(), groupID));

		[EndpointSummary("Sets the member limit of a group.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(MemberLimitRequest))]
		[RequirePermission(Permissions.GroupsManage)]
		[AllowSignInCookie]
		[HttpPut("~/api/v1/groups/{groupID:long}/member_limit")]
		public async Task<IActionResult> SetMemberLimit(long groupID)
		{
			(MemberLimitRequest? body, Failure? malformed) = await ReadBodyAsync<MemberLimitRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await ClanActions.SetMemberLimitAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new MemberLimitRequest()));
		}

		[EndpointSummary("Replaces the roles linked to a staff group.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(SetGroupRolesRequest))]
		[RequirePermission(Permissions.GroupsManage)]
		[HttpPut("~/api/v1/groups/{groupID:long}/roles")]
		public async Task<IActionResult> SetRoles(long groupID)
		{
			(SetGroupRolesRequest? body, Failure? malformed) = await ReadBodyAsync<SetGroupRolesRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await StaffGroupActions.SetRolesAsync(m_dbFactory, await CallerAsync(), groupID, body ?? new SetGroupRolesRequest()));
		}
	}
}
