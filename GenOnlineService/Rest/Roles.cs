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

namespace GenOnlineService.Rest
{
	[ApiFixture("put-players-roles.request")]
	public sealed record RolesRequest
	{
		public IReadOnlyList<string?>? Roles { get; init; }
	}

	[ApiFixture("get-players-roles.response")]
	public sealed record RolesResponse
	{
		public IReadOnlyList<string> Roles { get; init; } = [];
	}

	public static class RoleRules
	{
		public static (IReadOnlyList<string>? Roles, Failure? Failure) Normalize(StaffRoleMap staffRoles, IReadOnlyList<string?>? roles)
		{
			if (roles == null)
			{
				return (null, Result.Invalid("roles"));
			}

			var result = new SortedSet<string>(StringComparer.Ordinal);
			foreach (string? role in roles)
			{
				string name = role?.ToLowerInvariant() ?? String.Empty;
				if (!staffRoles.IsKnown(name))
				{
					return (null, Result.Invalid("roles"));
				}
				result.Add(name);
			}

			return (result.ToList(), null);
		}

		// The rank of a user, the position of their highest role, from the role rows in the database (every source), so a change
		// made a moment ago counts; a failed read throws instead of ranking the user as a player
		public static async Task<int> RankAsync(StaffRoleMap staffRoles, RoleRepository rows, AppDbContext db, long userID) => staffRoles.RankOf((await rows.Of(db, userID)).Select(r => r.Role));

		// The account acting: a session or a user's token; a service account token stores its own id in UserID
		internal static long? AccountOf(Database.ModerationActor actor) => actor.Kind == AuditActorKinds.User ? actor.UserID : null;

		// A caller without an account (a service account token) keeps admin standing, as for staff renames
		public static async Task<int> CallerRankAsync(StaffRoleMap staffRoles, RoleRepository rows, AppDbContext db, Database.ModerationActor actor) => AccountOf(actor) is long id ? await RankAsync(staffRoles, rows, db, id) : StaffRoles.AdminRank;

		// The moderation rank rule applied to roles: the caller outranks the player (so never acts on themself or a peer), and every role granted or revoked ranks strictly below the caller's own.
		// So an owner manages admins, an admin the roles below admin, and owner itself is granted with the CLI only
		public static Failure? Check(StaffRoleMap staffRoles, Database.ModerationActor actor, int actorRank, long target, int targetRank, IEnumerable<string> changed)
		{
			Failure? failure = Names.PlayerNames.CheckStaff(AccountOf(actor), actorRank, target, targetRank, null);
			if (failure != null)
			{
				return failure;
			}
			foreach (string role in changed)
			{
				// A role with a bot permission skips anticheat, so only an owner grants or revokes it
				bool botRole = staffRoles.Catalog.Roles.TryGetValue(role, out RoleDefinition? definition) && definition.Permissions.Any(Permissions.Bot.Contains);
				if (staffRoles.PositionOf([role]) >= actorRank || (botRole && actorRank < StaffRoles.OwnerRank))
				{
					return Result.Fail(RestCodes.RoleRank, new { Role = role });
				}
			}
			return null;
		}

		public static IReadOnlyList<string> Assignable(StaffRoleMap staffRoles, Database.ModerationActor actor, int actorRank, long target, int targetRank)
		{
			if (Names.PlayerNames.CheckStaff(AccountOf(actor), actorRank, target, targetRank, null) != null)
			{
				return [];
			}
			return staffRoles.All.Where(role => staffRoles.PositionOf([role]) < actorRank).Order(StringComparer.Ordinal).ToList();
		}
	}

	// Staff roles of one player; PUT and DELETE manage the local rows, rows from an upstream provider follow its sign-ins.
	// Every change follows the rank rule (RoleRules.Check); the routes of one role also take the sign-in cookie
	[ApiController]
	[RequirePermission(Permissions.RolesManage)]
	public sealed class RolesController : ControllerBase
	{
		private readonly StaffRoleMap m_staffRoles;
		private readonly RoleService m_roles;

		public RolesController(StaffRoleMap staffRoles, RoleService roles)
		{
			m_staffRoles = staffRoles;
			m_roles = roles;
		}

		[EndpointSummary("Lists the roles of a player.")]
		[ProducesResponseType<RolesResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{id:long}/roles")]
		public async Task<IActionResult> Get(long id)
		{
			Result<RolesResponse> result = await m_roles.RolesOfAsync(id);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Replaces the roles of a player.")]
		[ProducesResponseType<RolesResponse>(StatusCodes.Status200OK)]
		[HttpPut("~/api/v1/players/{id:long}/roles")]
		public async Task<IActionResult> Put(long id, [FromBody] RolesRequest? body)
		{
			(IReadOnlyList<string>? roles, Failure? failure) = RoleRules.Normalize(m_staffRoles, body?.Roles);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			Result<RolesResponse> result = await m_roles.SetAsync(CallerActors.Of(User), id, roles!);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[EndpointSummary("Removes every role of a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/players/{id:long}/roles")]
		public async Task<IActionResult> Delete(long id)
		{
			Result<RolesResponse> result = await m_roles.SetAsync(CallerActors.Of(User), id, []);
			return result.Ok ? NoContent() : RestResults.Fail(result.Code!, result.Params);
		}

		[AllowSignInCookie]
		[EndpointSummary("Grants a player one role.")]
		[ProducesResponseType<RolesResponse>(StatusCodes.Status200OK)]
		[HttpPut("~/api/v1/players/{id:long}/roles/{role}")]
		public async Task<IActionResult> Grant(long id, string role)
		{
			Result<RolesResponse> result = await m_roles.GrantAsync(CallerActors.Of(User), id, role);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
		}

		[AllowSignInCookie]
		[EndpointSummary("Revokes one role of a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/players/{id:long}/roles/{role}")]
		public async Task<IActionResult> Revoke(long id, string role)
		{
			Result<Empty> result = await m_roles.RevokeAsync(CallerActors.Of(User), id, role);
			return result.Ok ? NoContent() : RestResults.Fail(result.Code!, result.Params);
		}
	}
}
