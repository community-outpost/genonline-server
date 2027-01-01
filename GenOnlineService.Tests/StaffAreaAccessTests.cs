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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// A role holding a single staff permission reaches the staff area and its own routes, and nothing that needs another permission.
// Reloads the process-wide role catalog, so the classes of this collection run alone
[Collection(AdminAreaCollection.Name)]
public class StaffAreaAccessTests
{
	private const string Role = "solo";

	private static async Task Give(ProbeDatabase probe, params string[] permissions)
	{
		await using AppDbContext db = probe.Open();
		await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
		db.StoredRolePermissions.AddRange(permissions.Select(p => new StoredRolePermission { Role = Role, Permission = p }));
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
	}

	private static async Task<AdminBrowser> SoloAsync(ProbeDatabase probe)
	{
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.RoleRows.EnsureSeedAsync(db, now);
			db.StoredRoles.Add(new StoredRole { Name = Role, DisplayName = "Solo", Position = 1500, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
			await db.SaveChangesAsync();
		}
		var browser = new AdminBrowser(probe);
		await browser.SignUp("Solo", "solo@example.org");
		await AdminArea.Grant(probe, "solo@example.org", Role);
		return browser;
	}

	private static async Task<int> Status(AdminBrowser browser, string path) => (await browser.Get(path)).Status;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EachStaffPagePermissionAloneOpensTheStaffAreaAndOnlyItsOwnRoutes(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AdminBrowser solo = await SoloAsync(probe);

		try
		{
			foreach (string permission in Permissions.PortalPages.Order(StringComparer.Ordinal))
			{
				await Give(probe, permission);
				string because = "holding only " + permission;

				Assert.True(await Status(solo, "/admin") == 200, because);
				Assert.True(await Status(solo, "/api/v1/admin/overview") == 200, because);
				Assert.True(await Status(solo, "/api/v1/admin/notices") == 200, because);

				bool moderates = PermissionGroups.Expand([PermissionGroups.Moderate]).Contains(permission);
				Assert.True(await Status(solo, "/api/v1/admin/watchlist") == (moderates ? 200 : 403), because);
				Assert.True(await Status(solo, "/api/v1/feedback_reports") == (permission == Permissions.FeedbackRead ? 200 : 403), because);
				Assert.True(await Status(solo, "/api/v1/audit_events") == (permission == Permissions.AuditRead ? 200 : 403), because);
				bool records = PermissionGroups.Expand([PermissionGroups.PlayerRecords]).Contains(permission);
				Assert.True(await Status(solo, "/api/v1/matches/search") == (records ? 200 : 403), because);
			}
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}

	// the overview shows feedback staff the counts, never the inbox or the latest sanctions
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheOverviewShowsOnlyTheSectionsTheCallerWorks(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AdminBrowser solo = await SoloAsync(probe);
		await using (AppDbContext db = probe.Open())
		{
			User solo1 = (await PasswordPagesTests.UserByEmail(probe, "solo@example.org"))!;
			db.Sanctions.Add(new Sanction { UserID = solo1.ID, Type = SanctionTypes.Warn, Reason = "probe", CreatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}

		try
		{
			await Give(probe, Permissions.FeedbackRead);
			JsonElement overview = JsonDocument.Parse((await solo.Get("/api/v1/admin/overview")).Body).RootElement;
			Assert.Empty(overview.GetProperty("recent_sanctions").EnumerateArray());
			Assert.Empty(overview.GetProperty("waiting").EnumerateArray());

			await Give(probe, Permissions.ModerationKick);
			overview = JsonDocument.Parse((await solo.Get("/api/v1/admin/overview")).Body).RootElement;
			Assert.NotEmpty(overview.GetProperty("recent_sanctions").EnumerateArray());
			Assert.Contains(overview.GetProperty("waiting").EnumerateArray(), w => w.GetProperty("kind").GetString() == CaseSignalKinds.Report);
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}

	// a badge or a feature never opens the staff area
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task PermissionsWithoutPagesKeepTheStaffAreaShut(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AdminBrowser solo = await SoloAsync(probe);

		try
		{
			foreach (string permission in Permissions.All.Where(p => Permissions.IsRoleAssignable(p) && !Permissions.PortalPages.Contains(p)).Order(StringComparer.Ordinal))
			{
				await Give(probe, permission);
				Assert.True(await Status(solo, "/admin") == 403, "holding only " + permission);
				Assert.True(await Status(solo, "/api/v1/admin/overview") == 403, "holding only " + permission);
			}
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}

	// A role ranks by its place: a moderator acts on the holder of a role below moderator and never on one above it, whatever the role holds
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ModeratorsActOnlyOnTheHoldersOfALowerRole(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SoloAsync(probe);
		var moderatorBrowser = new AdminBrowser(probe);
		await moderatorBrowser.SignUp("Warden", "warden@example.org");
		User moderator = await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		User holder = (await PasswordPagesTests.UserByEmail(probe, "solo@example.org"))!;

		try
		{
			await Give(probe);
			Assert.Equal(1500, ProbeServices.StaffRoleMap.Rank(holder.ID));
			Assert.False(ProbeServices.StaffRoleMap.CanModerate(moderator.ID, holder.ID));

			await using (AppDbContext db = probe.Open())
			{
				await db.StoredRoles.Where(r => r.Name == Role).ExecuteUpdateAsync(set => set.SetProperty(r => r.Position, 900));
			}
			await Give(probe, Permissions.FeedbackRead);
			Assert.Equal(900, ProbeServices.StaffRoleMap.Rank(holder.ID));
			Assert.True(ProbeServices.StaffRoleMap.CanModerate(moderator.ID, holder.ID));
			Assert.False(ProbeServices.StaffRoleMap.CanModerate(holder.ID, moderator.ID));
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
			await db.UserRoles.Where(r => r.Role == Role || r.UserID == moderator.ID).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}

	// the order route moves the roles below the caller in one write with one audit row, and refuses an order that moves a role above the caller or leaves one out
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRoleOrderMovesTheRolesBelowTheCallerInOneAuditedWrite(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SoloAsync(probe);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}

		async Task<List<AuditLogEntry>> Reorders()
		{
			await using AppDbContext db = probe.Open();
			return await db.AuditLog.AsNoTracking().Where(e => e.Action == ModerationActions.RoleReorder).ToListAsync();
		}

		async Task<Dictionary<string, int>> Positions()
		{
			await using AppDbContext db = probe.Open();
			return await db.StoredRoles.AsNoTracking().ToDictionaryAsync(r => r.Name, r => r.Position);
		}

		try
		{
			Dictionary<string, string> csrf = await admin.Csrf();

			PageResponse above = await admin.SendJson("PUT", "/api/v1/roles/order", new { roles = new[] { "owner", Role, "admin", "moderator", "caster" } }, csrf);
			Assert.Equal(403, above.Status);
			Assert.Equal("roles.rank", AdminArea.ErrorOf(above));

			PageResponse missing = await admin.SendJson("PUT", "/api/v1/roles/order", new { roles = new[] { "owner", "admin", "moderator", Role } }, csrf);
			Assert.Equal(400, missing.Status);
			Assert.Equal("invalid_argument", AdminArea.ErrorOf(missing));
			Assert.Empty(await Reorders());

			PageResponse saved = await admin.SendJson("PUT", "/api/v1/roles/order", new { roles = new[] { "owner", "admin", "moderator", Role, "caster" } }, csrf);
			Assert.True(saved.Status == 200, $"{saved.Status} {saved.Body}");
			Assert.Equal(new[] { "owner", "admin", "moderator", Role, "caster", "everyone" },
				JsonDocument.Parse(saved.Body).RootElement.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray());

			Dictionary<string, int> positions = await Positions();
			Assert.Equal((3000, 2000, 1000, 750, 500), (positions["owner"], positions["admin"], positions["moderator"], positions[Role], positions["caster"]));
			Assert.Equal(750, ProbeServices.StaffRoleMap.RankOf([Role]));

			AuditLogEntry audit = Assert.Single(await Reorders());
			JsonElement moved = Assert.Single(JsonDocument.Parse(audit.Details!).RootElement.GetProperty("moved").EnumerateArray());
			Assert.Equal((Role, 1500, 750), (moved.GetProperty("role").GetString(), moved.GetProperty("from").GetInt32(), moved.GetProperty("to").GetInt32()));

			PageResponse again = await admin.SendJson("PUT", "/api/v1/roles/order", new { roles = new[] { "owner", "admin", "moderator", Role, "caster" } }, csrf);
			Assert.Equal(200, again.Status);
			Assert.Single(await Reorders());
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRoles.Where(r => r.Name == Role).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}

	// a role moved, created or deleted between the plan and the write gives a conflict and changes nothing
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARoleChangedBetweenThePlanAndTheWriteGivesAConflictAndChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SoloAsync(probe);
		string[] order = ["owner", "admin", "moderator", Role, "caster"];
		var actor = new Database.ModerationActor { Name = "test" };

		async Task<bool> Write(RoleCatalog planned)
		{
			await using AppDbContext db = probe.Open();
			(Dictionary<string, int> positions, Failure? failure) = RoleDefinitionRules.PlanOrder(planned, 2000, order);
			Assert.Null(failure);
			Assert.Equal(750, positions[Role]);
			return await ProbeServices.RoleRows.ReorderAsync(db, planned, order, positions, actor, DateTime.UtcNow);
		}

		try
		{
			await using AppDbContext db = probe.Open();
			RoleCatalog planned = await ProbeServices.RoleRows.LoadCatalogAsync(db);

			await db.StoredRoles.Where(r => r.Name == Role).ExecuteUpdateAsync(set => set.SetProperty(r => r.Position, 1700));
			Assert.False(await Write(planned));

			await db.StoredRoles.Where(r => r.Name == Role).ExecuteUpdateAsync(set => set.SetProperty(r => r.Position, 1500));
			DateTime now = DateTime.UtcNow;
			db.StoredRoles.Add(new StoredRole { Name = "newcomer", DisplayName = "Newcomer", Position = 100, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
			await db.SaveChangesAsync();
			Assert.False(await Write(planned));

			await db.StoredRoles.Where(r => r.Name == "newcomer").ExecuteDeleteAsync();
			Assert.True(await Write(planned));
			Assert.Equal(750, (await db.StoredRoles.AsNoTracking().SingleAsync(r => r.Name == Role)).Position);
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRoles.Where(r => r.Name == Role || r.Name == "newcomer").ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
	}
}
