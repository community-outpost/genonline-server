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
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Who changes a role: the account acting, and the permissions a service account token carries, which has no roles of its own
	public sealed record RoleCaller(Database.ModerationActor Actor, IReadOnlySet<string> TokenPermissions);

	// The role definitions and who holds them. Every change follows the rank rule (RoleRules.Check, RoleDefinitionRules), is audited and applies at once
	public sealed class RoleService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, RoleRepository rows, UserRepository users, GroupRepository groups, StaffRoleReload reload)
	{
		public async Task<Result<RolesResponse>> RolesOfAsync(long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await users.Exists(db, userID) ? Result.Success(await HeldAsync(db, userID)) : Result.NotFound("user");
		}

		// Replaces the local roles; only the roles that change pass the rank rule, so a request that changes nothing answers as before
		public async Task<Result<RolesResponse>> SetAsync(Database.ModerationActor actor, long userID, IReadOnlyList<string> roles)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}

			List<string> current = (await rows.Of(db, userID)).Where(r => r.Source == AuthoritySources.Local).Select(r => r.Role).ToList();
			List<string> granted = roles.Except(current, StringComparer.Ordinal).ToList();
			List<string> revoked = current.Except(roles, StringComparer.Ordinal).ToList();
			if (granted.Count + revoked.Count > 0 && await CheckAsync(db, actor, userID, granted.Concat(revoked)) is Failure refused)
			{
				return refused;
			}

			// each grant and revoke is saved with its audit row, as in the CLI
			foreach (string role in granted)
			{
				await rows.Grant(db, userID, role, AuthoritySources.Local, String.Empty, actor);
			}
			foreach (string role in revoked)
			{
				await rows.Revoke(db, userID, role, AuthoritySources.Local, String.Empty, actor);
			}

			await reload.RunAsync(db);
			return Result.Success(await HeldAsync(db, userID));
		}

		public async Task<Result<RolesResponse>> GrantAsync(Database.ModerationActor actor, long userID, string role)
		{
			string name = role.ToLowerInvariant();
			if (!staffRoles.IsKnown(name))
			{
				return Result.Invalid("role");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			if (await CheckAsync(db, actor, userID, [name]) is Failure refused)
			{
				return refused;
			}

			if (await rows.Grant(db, userID, name, AuthoritySources.Local, String.Empty, actor))
			{
				await reload.RunAsync(db);
			}
			return Result.Success(await HeldAsync(db, userID));
		}

		// Revokes one local role; a role held only through a sign-in provider follows its sign-ins and is refused
		public async Task<Result<Empty>> RevokeAsync(Database.ModerationActor actor, long userID, string role)
		{
			string name = role.ToLowerInvariant();
			if (!staffRoles.IsKnown(name))
			{
				return Result.Invalid("role");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			if (await CheckAsync(db, actor, userID, [name]) is Failure refused)
			{
				return refused;
			}

			List<UserRole> held = (await rows.Of(db, userID)).Where(r => r.Role == name).ToList();
			if (!held.Any(r => r.Source == AuthoritySources.Local))
			{
				return held.Count > 0 ? Result.Fail(RestCodes.RoleUpstream, new { Role = name, Source = held[0].Source }) : Result.NotFound("role");
			}

			if (await rows.Revoke(db, userID, name, AuthoritySources.Local, String.Empty, actor))
			{
				await reload.RunAsync(db);
			}
			return Result.Success();
		}

		public async Task<RoleListResponse> ListAsync(RoleCaller caller)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			(int position, _) = await StandingAsync(db, caller);
			return await ListAsync(db, catalog, position);
		}

		public async Task<PermissionsResponse> PermissionsAsync(RoleCaller caller)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(_, IReadOnlySet<string> held) = await StandingAsync(db, caller);
			return new PermissionsResponse { Permissions = PermissionCatalog.For(held) };
		}

		public async Task<Result<RoleResponse>> CreateAsync(RoleCaller caller, RoleWriteRequest? body)
		{
			string name = Clean(body?.Name)?.ToLowerInvariant() ?? String.Empty;
			HashSet<string>? permissions = CleanPermissions(body?.Permissions);
			if (body == null || permissions == null)
			{
				return Result.Invalid(body == null ? "name" : "permissions");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			(int callerPosition, IReadOnlySet<string> held) = await StandingAsync(db, caller);

			int? position = body.Position ?? (body.Above != null ? RoleDefinitionRules.PositionAbove(catalog, body.Above, callerPosition) : null);
			if (position == null)
			{
				return body.Above != null ? Result.Fail(RestCodes.RolePositionTaken, new { Above = body.Above }) : Result.Invalid("position");
			}

			var wanted = new RoleChange(name, Clean(body.DisplayName) ?? name, Clean(body.Color), Clean(body.Description), position.Value, permissions, Clean(body.Tag));
			if (RoleDefinitionRules.CheckCreate(catalog, callerPosition, held, wanted) is Failure refused)
			{
				return refused;
			}

			if (!await rows.CreateAsync(db, wanted, caller.Actor, DateTime.UtcNow))
			{
				return Result.Fail(RestCodes.Conflict);
			}

			await reload.RunAsync(db);
			RoleCatalog after = await rows.LoadCatalogAsync(db);
			return Result.Success(Describe(after.Roles[name], callerPosition, new Dictionary<string, int>()));
		}

		public async Task<Result<RoleResponse>> UpdateAsync(RoleCaller caller, string name, RoleWriteRequest? body)
		{
			if (body == null)
			{
				return Result.Invalid("name");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			if (!catalog.Roles.TryGetValue(name.ToLowerInvariant(), out RoleDefinition? existing))
			{
				return Result.NotFound("role");
			}

			(int callerPosition, IReadOnlySet<string> held) = await StandingAsync(db, caller);

			HashSet<string>? permissions = body.Permissions == null ? new HashSet<string>(existing.Permissions, StringComparer.Ordinal) : CleanPermissions(body.Permissions);
			if (permissions == null)
			{
				return Result.Invalid("permissions");
			}

			int? position = body.Position ?? (body.Above != null ? RoleDefinitionRules.PositionAbove(catalog, body.Above, callerPosition) : existing.Position);
			if (position == null)
			{
				return Result.Fail(RestCodes.RolePositionTaken, new { Above = body.Above });
			}

			var wanted = new RoleChange(
				existing.Name,
				Clean(body.DisplayName) ?? existing.DisplayName,
				body.Color == null ? existing.Color : Clean(body.Color),
				body.Description == null ? existing.Description : Clean(body.Description),
				position.Value,
				permissions,
				body.Tag == null ? existing.Tag : Clean(body.Tag));
			if (body.Name != null && !String.Equals(body.Name.Trim(), existing.Name, StringComparison.OrdinalIgnoreCase))
			{
				return Result.Invalid("name");
			}

			if (RoleDefinitionRules.CheckUpdate(catalog, callerPosition, held, existing, wanted) is Failure refused)
			{
				return refused;
			}

			if (wanted.DisplayName == existing.DisplayName && wanted.Color == existing.Color && wanted.Tag == existing.Tag && wanted.Description == existing.Description
				&& wanted.Position == existing.Position && wanted.Permissions.SetEquals(existing.Permissions))
			{
				return Result.Success(Describe(existing, callerPosition, await rows.MemberCountsAsync(db)));
			}

			if (!await rows.UpdateAsync(db, existing, wanted, caller.Actor, DateTime.UtcNow))
			{
				return Result.Fail(RestCodes.Conflict);
			}

			await reload.RunAsync(db);
			RoleCatalog after = await rows.LoadCatalogAsync(db);
			return Result.Success(Describe(after.Roles[existing.Name], callerPosition, await rows.MemberCountsAsync(db)));
		}

		public async Task<Result<RoleListResponse>> ReorderAsync(RoleCaller caller, RoleOrderRequest? body)
		{
			if (body?.Roles == null || body.Roles.Any(String.IsNullOrWhiteSpace))
			{
				return Result.Invalid("roles");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			(int callerPosition, _) = await StandingAsync(db, caller);

			List<string> order = body.Roles.Select(r => r!.Trim().ToLowerInvariant()).ToList();
			(Dictionary<string, int> positions, Failure? failure) = RoleDefinitionRules.PlanOrder(catalog, callerPosition, order);
			if (failure != null)
			{
				return failure.Value;
			}

			if (positions.Count > 0)
			{
				if (!await rows.ReorderAsync(db, catalog, order, positions, caller.Actor, DateTime.UtcNow))
				{
					return Result.Fail(RestCodes.Conflict);
				}
				await reload.RunAsync(db);
				catalog = await rows.LoadCatalogAsync(db);
			}
			return Result.Success(await ListAsync(db, catalog, callerPosition));
		}

		public async Task<Result<Empty>> DeleteAsync(RoleCaller caller, string name)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			if (!catalog.Roles.TryGetValue(name.ToLowerInvariant(), out RoleDefinition? existing))
			{
				return Result.NotFound("role");
			}

			(int callerPosition, _) = await StandingAsync(db, caller);
			if (RoleDefinitionRules.CheckDelete(callerPosition, existing) is Failure refused)
			{
				return refused;
			}

			await rows.DeleteAsync(db, existing, caller.Actor, DateTime.UtcNow);

			// the staff groups the role was linked to lose it, the reload then takes its holders out of their audience
			await groups.UnlinkRole(db, existing.Name);
			await reload.RunAsync(db);
			return Result.Success();
		}

		// Total is null for the everyone role, which has no member rows and answers without paging headers
		public async Task<(Result<RoleMembersResponse> Members, int? Total)> MembersAsync(string name, OffsetPage page)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			string role = name.ToLowerInvariant();
			if (role == RoleCatalog.Everyone)
			{
				return (Result.Success(new RoleMembersResponse()), null);
			}
			if (!catalog.IsKnown(role))
			{
				return (Result.NotFound("role"), null);
			}

			(int total, List<UserRole> held, Dictionary<long, string> names) = await rows.MembersAsync(db, role, page.Skip, page.PerPage);
			return (Result.Success(new RoleMembersResponse
			{
				Total = total,
				Members = held.Select(r => new RoleMemberResponse { UserId = r.UserID, Name = names.GetValueOrDefault(r.UserID) ?? "", Source = r.Source, GrantedAt = r.GrantedAt, GrantedBy = r.GrantedBy }).ToList()
			}), total);
		}

		private async Task<Failure?> CheckAsync(AppDbContext db, Database.ModerationActor actor, long userID, IEnumerable<string> changed) =>
			RoleRules.Check(staffRoles, actor, await RoleRules.CallerRankAsync(staffRoles, rows, db, actor), userID, await RoleRules.RankAsync(staffRoles, rows, db, userID), changed);

		// Every source counts, so a role granted upstream shows next to the local ones
		private async Task<RolesResponse> HeldAsync(AppDbContext db, long userID)
		{
			List<UserRole> held = await rows.Of(db, userID);
			return new RolesResponse { Roles = held.Select(r => r.Role).Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToList() };
		}

		// Read from the database rows so a change made a moment ago counts. A service account token acts with admin standing and the permissions its token carries
		private async Task<(int Position, IReadOnlySet<string> Permissions)> StandingAsync(AppDbContext db, RoleCaller caller)
		{
			if (RoleRules.AccountOf(caller.Actor) is long id)
			{
				List<string> roles = (await rows.Of(db, id)).Select(r => r.Role).ToList();
				return (staffRoles.RankOf(roles), staffRoles.PermissionsFor(roles));
			}
			return (StaffRoles.AdminRank, caller.TokenPermissions);
		}

		private async Task<RoleListResponse> ListAsync(AppDbContext db, RoleCatalog catalog, int callerPosition)
		{
			Dictionary<string, int> members = await rows.MemberCountsAsync(db);
			return new RoleListResponse { Roles = catalog.Roles.Values.OrderByDescending(r => r.Position).Select(r => Describe(r, callerPosition, members)).ToList() };
		}

		private static RoleResponse Describe(RoleDefinition role, int callerPosition, IReadOnlyDictionary<string, int> members) => new()
		{
			Name = role.Name,
			DisplayName = role.DisplayName,
			Color = role.Color,
			Tag = role.Tag,
			Description = role.Description,
			Position = role.Position,
			BuiltIn = role.BuiltIn,
			Locked = role.Name == RoleCatalog.Owner,
			ProtectedPermissions = role.Name == RoleCatalog.Owner ? RoleCatalog.OwnerProtected.Order(StringComparer.Ordinal).ToList() : [],
			Manageable = RoleDefinitionRules.CanManage(callerPosition, role),
			Permissions = role.Permissions.Order(StringComparer.Ordinal).ToList(),
			MemberCount = role.Name == RoleCatalog.Everyone ? 0 : members.GetValueOrDefault(role.Name)
		};

		private static string? Clean(string? text) => String.IsNullOrWhiteSpace(text) ? null : text.Trim();

		private static HashSet<string>? CleanPermissions(IReadOnlyList<string?>? permissions)
		{
			var result = new HashSet<string>(StringComparer.Ordinal);
			foreach (string? permission in permissions ?? [])
			{
				if (String.IsNullOrWhiteSpace(permission))
				{
					return null;
				}
				result.Add(permission.Trim().ToLowerInvariant());
			}
			return result;
		}
	}
}
