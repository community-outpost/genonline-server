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
		Assert.Equal(new[] { Permissions.AccountsSupport }, Permissions.StaffOnly);
		Assert.Empty(Permissions.Human.Intersect(Permissions.Machine));

		string[] features = [Permissions.ChatObserverEveryone, Permissions.ClansCreate, Permissions.ClansAgeUnrestricted, Permissions.BotsRun, Permissions.LobbyTwelveSlots];
		Assert.All(features, p => Assert.True(Permissions.ConfersNoStaff(p), p));
		Assert.All(Permissions.All.Where(Permissions.IsLocalApi), p => Assert.True(Permissions.ConfersNoStaff(p), p));
		Assert.Equal(features.Length + Permissions.All.Count(Permissions.IsLocalApi), Permissions.All.Count(Permissions.ConfersNoStaff));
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
		Assert.Empty(Permissions.StaffPages.Where(p => !asked.Contains(p)).Order(StringComparer.Ordinal));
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

	// a role without rank never carries a permission that is used on players its holder outranks
	[Fact]
	public void AnUnrankedRoleCarriesNoPermissionThatActsOnPlayers()
	{
		var wanted = new RoleChange("triage", "Triage", null, null, 1500, new HashSet<string>([Permissions.FeedbackRead, Permissions.ModerationKick]), Ranked: false);
		Failure? refused = RoleDefinitionRules.ValidateFields(wanted);
		Assert.NotNull(refused);
		Assert.Equal(RestCodes.RolePermissionNeedsRank, refused.Value.Code);
		Assert.Null(RoleDefinitionRules.ValidateFields(wanted with { Permissions = new HashSet<string>([Permissions.FeedbackRead]) }));

		RoleCatalog catalog = RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Append(
			new RoleDefinition("triage", "Triage", null, null, 1500, false, new HashSet<string>([Permissions.FeedbackRead]), Ranked: false)));
		Assert.Equal(0, catalog.RankOf(["triage"]));
		Assert.Equal(1500, RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Append(
			new RoleDefinition("triage", "Triage", null, null, 1500, false, new HashSet<string>([Permissions.FeedbackRead])))).RankOf(["triage"]));
		// a built-in role is ranked whatever the row says
		Assert.True(RoleCatalog.From([RoleCatalog.BuiltInDefinitions.First(r => r.Name == RoleCatalog.Moderator) with { Ranked = false }]).Roles[RoleCatalog.Moderator].Ranked);
	}
}

// A roles row for a migration test that stops the schema before later migrations added columns the model now has (roles.ranked)
internal static class OldSchemaRoles
{
	public static Task AddAsync(AppDbContext db, string name, string displayName, int position, DateTime now)
		=> db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO roles (name, display_name, position, built_in, created_at, updated_at, updated_by) VALUES ({name}, {displayName}, {position}, false, {now}, {now}, 'test')");
}
