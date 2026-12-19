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

using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The permission registry is the one list: every name, kind and group is read from it, so these keep it whole
public class PermissionRegistryTests
{
	private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() => typeof(Permissions).Assembly.GetTypes()
		.Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
		.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.Where(method => method.GetCustomAttributes<HttpMethodAttribute>().Any())
			.Select(method => (type, method)));

	private static IReadOnlyList<string> RequiredBy(Type controller, MethodInfo action) =>
		action.GetCustomAttributes<RequirePermissionAttribute>().Concat(controller.GetCustomAttributes<RequirePermissionAttribute>(true)).SelectMany(a => a.AnyOf).ToList();

	[Fact]
	public void EveryPermissionNameIsInTheRegistryOnce()
	{
		List<string> names = typeof(PermissionNames).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).ToList();
		List<string> registered = Permissions.Registry.Select(p => p.Name).ToList();

		Assert.Equal(registered.Count, registered.Distinct(StringComparer.Ordinal).Count());
		Assert.Equal(names.Order(StringComparer.Ordinal), registered.Order(StringComparer.Ordinal));
		Assert.All(Permissions.Registry, p => Assert.False(String.IsNullOrWhiteSpace(p.Label) || String.IsNullOrWhiteSpace(p.Description) || String.IsNullOrWhiteSpace(p.Area), p.Name));
	}

	// Pins the members of each derived set so a registry edit cannot change them unnoticed
	[Fact]
	public void TheDerivedSetsKeepTheirMembers()
	{
		Assert.Equal(new[] { Permissions.UsersRevoke, Permissions.OpsDatabase, Permissions.MatchHistoryRead, Permissions.LobbiesRead, Permissions.PlayersRead, Permissions.StatsRead }.Order(), Permissions.Machine.Order());
		Assert.Equal(new[] { Permissions.BotsRun }, Permissions.Bot);
		Assert.Equal(new[] { Permissions.OpsDatabase, Permissions.UsersRevoke }, Permissions.Privileged.Order());
		Assert.Equal(new[] { Permissions.AccountsSupport }, Permissions.PortalOnly);
		Assert.Empty(Permissions.Human.Intersect(Permissions.Machine));

		// every human permission needs a second factor except these and the local API ones, as the old staff kind did
		string[] plain = [Permissions.ChatObserverEveryone, Permissions.ClansCreate, Permissions.ClansAgeUnrestricted, Permissions.LobbyTwelveSlots];
		Assert.Equal(Permissions.Human.Except(plain).Where(p => !Permissions.IsLocalApi(p)).Order(StringComparer.Ordinal), Permissions.TwoFactorRequired.Order(StringComparer.Ordinal));
		Assert.Empty(Permissions.TwoFactorRequired.Intersect(Permissions.Machine.Concat(Permissions.Bot)));
		Assert.All(Permissions.PortalPages, p => Assert.Contains(p, Permissions.TwoFactorRequired));
	}

	[Fact]
	public void NoPermissionDescriptionTalksAboutStaffRoles()
	{
		Assert.All(Permissions.Registry, p => Assert.DoesNotContain("makes the role staff", p.Description, StringComparison.OrdinalIgnoreCase));
		Assert.Equal(new[] { PermissionKind.Human, PermissionKind.Machine, PermissionKind.Bot }, Enum.GetValues<PermissionKind>());
	}

	// The role editor lists warn and offences_manage so a custom role can carry them
	[Fact]
	public void TheRoleEditorListsEveryPermissionARoleMayCarry()
	{
		Assert.Equal(Permissions.All.Where(Permissions.IsRoleAssignable).Order(StringComparer.Ordinal), PermissionCatalog.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
		Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.ModerationWarn);
		Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.ModerationOffencesManage);
	}

	[Fact]
	public void TheGroupsNameKnownPermissionsOnly()
	{
		foreach (string group in new[] { PermissionGroups.Moderate, PermissionGroups.Cases, PermissionGroups.PlayerRecords, PermissionGroups.ChatModeration })
		{
			Assert.All(PermissionGroups.Expand([group]), p => Assert.True(Permissions.IsKnown(p), p));
		}
		Assert.Throws<ArgumentException>(() => new RequirePermissionAttribute("not.a.permission"));
	}

	// Every permission that opens a staff page is what some route asks for, so a role holding only it finds something to do
	[Fact]
	public void EveryStaffPagePermissionOpensARoute()
	{
		HashSet<string> asked = Actions().SelectMany(a => RequiredBy(a.Controller, a.Action)).ToHashSet(StringComparer.Ordinal);
		Assert.Empty(Permissions.PortalPages.Where(p => !asked.Contains(p)).Order(StringComparer.Ordinal));
	}

	// a staff route never answers whoever is signed in: each names its permissions or the staff area
	[Fact]
	public void EveryStaffRouteNamesItsPermission()
	{
		List<string> open = Actions()
			.Where(a => a.Action.GetCustomAttributes<HttpMethodAttribute>().Any(h => h.Template?.StartsWith("~/api/v1/admin/", StringComparison.Ordinal) == true))
			.Where(a => RequiredBy(a.Controller, a.Action).Count == 0
				&& a.Action.GetCustomAttribute<RequireStaffAreaAttribute>() == null && a.Controller.GetCustomAttribute<RequireStaffAreaAttribute>(true) == null)
			.Select(a => $"{a.Controller.Name}.{a.Action.Name}")
			.ToList();
		Assert.Empty(open);
	}

	// a role ranks by its place whatever it holds, and only owner, admin and everyone keep a fixed place
	[Fact]
	public void EveryRoleRanksByItsPlaceAndOnlyTheTopAndBottomStayFixed()
	{
		RoleCatalog catalog = RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Append(
			new RoleDefinition("triage", "Triage", null, null, 1500, false, new HashSet<string>([Permissions.FeedbackRead]))));
		Assert.Equal(1500, catalog.PositionOf(["triage"]));
		Assert.Equal(RoleCatalog.ModeratorPosition, catalog.PositionOf([RoleCatalog.Moderator, RoleCatalog.Caster]));

		RoleCatalog moved = RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Select(r => r with { Position = r.Position + 7 }));
		Assert.Equal(RoleCatalog.ModeratorPosition + 7, moved.Roles[RoleCatalog.Moderator].Position);
		Assert.Equal(RoleCatalog.CasterPosition + 7, moved.Roles[RoleCatalog.Caster].Position);
		Assert.Equal(RoleCatalog.AdminPosition, moved.Roles[RoleCatalog.Admin].Position);
		Assert.Equal(RoleCatalog.OwnerPosition, moved.Roles[RoleCatalog.Owner].Position);
		Assert.Equal(RoleCatalog.EveryonePosition, moved.EveryoneRole.Position);
	}
}

// A roles row for a migration test that stops the schema at an older migration, so it names only the columns every version has
internal static class OldSchemaRoles
{
	public static Task AddAsync(AppDbContext db, string name, string displayName, int position, DateTime now)
		=> db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO roles (name, display_name, position, built_in, created_at, updated_at, updated_by) VALUES ({name}, {displayName}, {position}, false, {now}, {now}, 'test')");
}
