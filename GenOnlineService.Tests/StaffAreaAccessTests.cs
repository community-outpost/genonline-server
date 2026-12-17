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
		await StaffRoles.Reload(db);
	}

	private static async Task<AdminBrowser> SoloAsync(ProbeDatabase probe, bool ranked = true)
	{
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			await Database.StoredRoles.EnsureSeedAsync(db, now);
			db.StoredRoles.Add(new StoredRole { Name = Role, DisplayName = "Solo", Position = 1500, Ranked = ranked, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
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
			foreach (string permission in Permissions.StaffPages.Order(StringComparer.Ordinal))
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
			await StaffRoles.Reload(db);
		}
	}

	// the overview shows feedback staff the counts, never the review queue or the latest sanctions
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
			await StaffRoles.Reload(db);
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
			foreach (string permission in Permissions.All.Where(p => Permissions.IsRoleAssignable(p) && !Permissions.StaffPages.Contains(p)).Order(StringComparer.Ordinal))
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
			await StaffRoles.Reload(db);
		}
	}

	// Staff of a lower rank act on the holders of a role without rank, and a ranked role at the same place protects them
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ModeratorsActOnTheHoldersOfARoleWithoutRank(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SoloAsync(probe, ranked: false);
		var moderatorBrowser = new AdminBrowser(probe);
		await moderatorBrowser.SignUp("Warden", "warden@example.org");
		User moderator = await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		User holder = (await PasswordPagesTests.UserByEmail(probe, "solo@example.org"))!;

		try
		{
			await Give(probe, Permissions.FeedbackRead);
			Assert.Equal(0, StaffRoles.Rank(holder.ID));
			Assert.True(StaffRoles.CanModerate(moderator.ID, holder.ID));
			Assert.Equal(1500, StaffRoles.StaffPosition(holder.ID));

			await using (AppDbContext db = probe.Open())
			{
				await db.StoredRoles.Where(r => r.Name == Role).ExecuteUpdateAsync(set => set.SetProperty(r => r.Ranked, true));
			}
			await Give(probe, Permissions.FeedbackRead);
			Assert.Equal(1500, StaffRoles.Rank(holder.ID));
			Assert.False(StaffRoles.CanModerate(moderator.ID, holder.ID));
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRolePermissions.Where(p => p.Role == Role).ExecuteDeleteAsync();
			await db.UserRoles.Where(r => r.Role == Role || r.UserID == moderator.ID).ExecuteDeleteAsync();
			await StaffRoles.Reload(db);
		}
	}

	// the role pages refuse a role without rank that would carry a moderation action, and save the flag otherwise
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRolePagesSaveTheRankFlag(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			await Database.StoredRoles.EnsureSeedAsync(db, DateTime.UtcNow);
		}
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await StaffRoles.Reload(db);
		}

		try
		{
			Dictionary<string, string> csrf = await admin.Csrf();
			PageResponse refused = await admin.SendJson("POST", "/api/v1/roles", new { name = "triage", display_name = "Triage", position = 1500, ranked = false, permissions = new[] { Permissions.FeedbackRead, Permissions.ModerationKick } }, csrf);
			Assert.Equal("roles.permission_needs_rank", AdminArea.ErrorOf(refused));

			PageResponse created = await admin.SendJson("POST", "/api/v1/roles", new { name = "triage", display_name = "Triage", position = 1500, ranked = false, permissions = new[] { Permissions.FeedbackRead } }, csrf);
			Assert.True(created.Status == 201, $"{created.Status} {created.Body}");
			Assert.False(JsonDocument.Parse(created.Body).RootElement.GetProperty("ranked").GetBoolean());

			PageResponse ranked = await admin.Patch("/api/v1/roles/triage", new { ranked = true }, csrf);
			Assert.True(ranked.Status == 200, ranked.Body);
			Assert.True(JsonDocument.Parse(ranked.Body).RootElement.GetProperty("ranked").GetBoolean());

			PageResponse moderator = await admin.Patch("/api/v1/roles/moderator", new { ranked = false }, csrf);
			Assert.Equal("invalid_argument", AdminArea.ErrorOf(moderator));
		}
		finally
		{
			await using AppDbContext db = probe.Open();
			await db.StoredRoles.Where(r => r.Name == "triage").ExecuteDeleteAsync();
			await StaffRoles.Reload(db);
		}
	}
}
