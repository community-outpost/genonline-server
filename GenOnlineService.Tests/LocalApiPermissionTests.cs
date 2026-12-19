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
using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests;

public class LocalApiPermissionTests
{
	private static readonly string[] s_localApi =
	{
		"local_api.match", "local_api.stats", "local_api.events", "local_api.interest", "local_api.camera.read", "local_api.chat.read", "local_api.chat.send",
		"local_api.query", "local_api.camera.control", "local_api.replay.control", "local_api.observe", "local_api.lobby.read", "local_api.lobby.control",
		"local_api.lighting.control"
	};

	private static readonly IReadOnlyDictionary<string, string[]> s_noConfig = new Dictionary<string, string[]>(StringComparer.Ordinal);

	private static RoleCatalog With(params string[] permissions) => RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Append(
		new RoleDefinition("helper", "Helper", null, null, 1500, false, new HashSet<string>(permissions, StringComparer.Ordinal))));

	[Fact]
	public void TheCatalogListsAllFourteenAndTheHumanSetHoldsThem()
	{
		string[] listed = PermissionCatalog.Entries.Where(e => e.Area == "Local API").Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();

		Assert.Equal(s_localApi.Order(StringComparer.Ordinal), listed);
		Assert.All(s_localApi, p => Assert.Contains(p, Permissions.Human));
		Assert.All(PermissionCatalog.Entries, e => Assert.True(Permissions.IsRoleAssignable(e.Name)));
	}

	[Fact]
	public void AnyLocalApiPermissionImpliesTheFeatureAndNoOtherPermissionDoes()
	{
		RoleCatalog catalog = With(Permissions.LocalApiQuery);

		Assert.Equal(new[] { ClientFeatures.LocalApi }, ClientFeatures.For(s_noConfig, catalog, ["helper"]));
		Assert.Empty(ClientFeatures.For(s_noConfig, With(Permissions.ModerationKick), ["helper"]));
		Assert.Empty(ClientFeatures.For(s_noConfig, catalog, ["caster"]));
		Assert.Equal(new[] { ClientFeatures.LocalApi }, ClientFeatures.For(ClientFeatures.Defaults, With(), ["caster"]));
	}

	// Lighting control starts with the built-in admin and owner like the other local API controls, never with casters or every player
	[Fact]
	public void LightingControlIsOffForPlayersAndCastersAndSwitchesOnTheLocalApiAlone()
	{
		Assert.Equal("local_api.lighting.control", Permissions.LocalApiLightingControl);
		Assert.DoesNotContain(Permissions.LocalApiLightingControl, Permissions.TwoFactorRequired);
		Assert.Contains(Permissions.LocalApiLightingControl, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.Contains(Permissions.LocalApiLightingControl, RoleCatalog.Defaults.Roles[RoleCatalog.Owner].Permissions);
		Assert.DoesNotContain(Permissions.LocalApiLightingControl, RoleCatalog.Defaults.Roles[RoleCatalog.Caster].Permissions);
		Assert.DoesNotContain(Permissions.LocalApiLightingControl, RoleCatalog.Defaults.EveryoneRole.Permissions);

		Assert.Equal(new[] { ClientFeatures.LocalApi }, ClientFeatures.For(s_noConfig, With(Permissions.LocalApiLightingControl), ["helper"]));
		Assert.False(With(Permissions.LocalApiLightingControl).NeedsTwoFactor("helper"));
	}

	[Fact]
	public void ChangesReportsAUserWhoseRoleGainedALocalApiPermission()
	{
		Dictionary<long, HashSet<string>> roles = new() { [7] = new HashSet<string> { "helper" }, [8] = new HashSet<string> { "helper" } };

		var changes = ClientFeatures.Changes(s_noConfig, With(), roles, With(Permissions.LocalApiMatch), roles);

		Assert.Equal(new long[] { 7, 8 }, changes.Select(c => c.UserID));
		Assert.Equal(new[] { ClientFeatures.LocalApi }, changes[0].Features);
		Assert.Empty(ClientFeatures.Changes(s_noConfig, With(Permissions.LocalApiMatch), roles, With(Permissions.LocalApiMatch, Permissions.LocalApiStats), roles));
	}

	[Fact]
	public void LocalApiPermissionsNeedNoSecondFactorAndTheRoleRanksByItsPlace()
	{
		RoleCatalog catalog = With(s_localApi);

		Assert.False(catalog.NeedsTwoFactor("helper"));
		Assert.Equal(1500, catalog.PositionOf(["helper"]));
		Assert.True(catalog.NeedsTwoFactor("owner"));
		Assert.Equal(RoleCatalog.OwnerPosition, catalog.PositionOf(["helper", "owner"]));
	}

	[Fact]
	public void OnlyAPermissionBeyondTheLocalApiNeedsASecondFactor()
	{
		Assert.False(Permissions.AnyNeedsTwoFactor(s_localApi));
		Assert.False(Permissions.AnyNeedsTwoFactor([]));
		Assert.True(Permissions.AnyNeedsTwoFactor([.. s_localApi, Permissions.ModerationKick]));
	}

	private static HashSet<string> Set(params string[] permissions) => new HashSet<string>(permissions, StringComparer.Ordinal);

	private static RoleCatalog EveryoneWith(params string[] permissions) => RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Select(d =>
		d.Name == RoleCatalog.Everyone ? d with { Permissions = Set(permissions) } : d));

	[Fact]
	public void PermissionChangesReachOnlineUsersWhoseListChanged()
	{
		Dictionary<long, HashSet<string>> before = new() { [7] = Set(Permissions.LocalApiMatch), [8] = Set(Permissions.LocalApiMatch), [9] = Set(Permissions.LocalApiMatch) };
		Dictionary<long, HashSet<string>> after = new() { [7] = Set(Permissions.LocalApiStats, Permissions.LocalApiMatch), [8] = Set(Permissions.LocalApiMatch), [9] = Set() };

		var changes = PermissionUpdates.Changes(RoleCatalog.Defaults, before, RoleCatalog.Defaults, after, new long[] { 8, 7, 7 });

		Assert.Equal(new long[] { 7 }, changes.Select(c => c.UserID));
		Assert.Equal(new[] { Permissions.LocalApiMatch, Permissions.LocalApiStats }, changes[0].Permissions);
	}

	[Fact]
	public void AnEveryoneRoleEditReachesOnlineUsersWithoutRoles()
	{
		Dictionary<long, HashSet<string>> staff = new() { [7] = Set(Permissions.LocalApiMatch) };

		var changes = PermissionUpdates.Changes(EveryoneWith(), staff, EveryoneWith(Permissions.LocalApiStats), staff, new long[] { 7, 12 });

		Assert.Equal(new long[] { 12 }, changes.Select(c => c.UserID));
		Assert.Equal(new[] { Permissions.LocalApiStats }, changes[0].Permissions);
	}
}
