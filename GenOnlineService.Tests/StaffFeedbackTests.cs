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

using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using GenOnlineService.OpenApi;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GenOnlineService.Tests;

public class StaffFeedbackTests
{
	[Fact]
	public void OnlyFeedbackReadOpensTheRoutesAndAdminsHoldItByDefault()
	{
		foreach (string route in new[] { nameof(StaffFeedbackController.List), nameof(StaffFeedbackController.Get), nameof(StaffFeedbackController.ClientVersions) })
		{
			Assert.Equal([Permissions.FeedbackRead], typeof(StaffFeedbackController).GetMethod(route)!.GetCustomAttribute<ApiPermissionAttribute>()!.AnyOf);
		}
		Assert.Contains(Permissions.FeedbackRead, Permissions.Human);
		Assert.Contains(Permissions.FeedbackRead, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.Contains(Permissions.FeedbackRead, RoleCatalog.Defaults.Roles[RoleCatalog.Owner].Permissions);
		Assert.DoesNotContain(Permissions.FeedbackRead, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
		Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.FeedbackRead);
		Assert.Equal(Permissions.FeedbackRead, Portal.Client.PortalPermissions.FeedbackRead);
	}

	[Fact]
	public void OnlyFeedbackReviewMarksAReportAndAdminsHoldItByDefault()
	{
		Assert.Equal([Permissions.FeedbackReview], typeof(StaffFeedbackController).GetMethod(nameof(StaffFeedbackController.SetStatus))!.GetCustomAttribute<ApiPermissionAttribute>()!.AnyOf);
		Assert.Equal("feedback.review", Permissions.FeedbackReview);
		Assert.Contains(Permissions.FeedbackReview, Permissions.Human);
		Assert.Contains(Permissions.FeedbackReview, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.Contains(Permissions.FeedbackReview, RoleCatalog.Defaults.Roles[RoleCatalog.Owner].Permissions);
		Assert.DoesNotContain(Permissions.FeedbackReview, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
		Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.FeedbackReview);
		Assert.Equal(Permissions.FeedbackReview, Portal.Client.PortalPermissions.FeedbackReview);
	}

	[Fact]
	public void AFilterTakesOnlyKnownValues()
	{
		(Database.Feedback.Filter? filter, string? invalid) = StaffFeedbackController.ReadFilter("bug", "generals", "gla", "2026.12.4", 7, 9, "  battle bus  ");
		Assert.Null(invalid);
		Assert.Equal(new Database.Feedback.Filter("bug", "generals", "gla", "2026.12.4", 7, 9, "battle bus"), filter);
		Assert.Equal(new Database.Feedback.Filter(), StaffFeedbackController.ReadFilter(null, null, null, null, null, null, "   ").Filter);

		Assert.Equal("category", StaffFeedbackController.ReadFilter("praise", null, null, null, null, null, null).Invalid);
		Assert.Equal("game", StaffFeedbackController.ReadFilter(null, "none", null, null, null, null, null).Invalid);
		Assert.Equal("faction", StaffFeedbackController.ReadFilter(null, null, "soviet", null, null, null, null).Invalid);
		Assert.Equal("client_version", StaffFeedbackController.ReadFilter(null, null, null, new string('1', 65), null, null, null).Invalid);
		Assert.Equal("player", StaffFeedbackController.ReadFilter(null, null, null, null, 0, null, null).Invalid);
		Assert.Equal("match", StaffFeedbackController.ReadFilter(null, null, null, null, null, -1, null).Invalid);
		Assert.Equal("q", StaffFeedbackController.ReadFilter(null, null, null, null, null, null, new string('q', 101)).Invalid);

		Assert.Equal(new Database.Feedback.Filter(Status: "spam"), StaffFeedbackController.ReadFilter(null, null, null, null, null, null, null, "spam").Filter);
		Assert.Equal("status", StaffFeedbackController.ReadFilter(null, null, null, null, null, null, null, "deleted").Invalid);
		Assert.Equal("status", StaffFeedbackController.ReadFilter(null, null, null, null, null, null, null, "").Invalid);
	}

	[Fact]
	public void ThePortalShowsTheChecksumsAndTheTimeInTheMatch()
	{
		Assert.Equal("0x7165B2A5", Portal.Client.PortalFeedback.Crc(0x7165B2A5));
		Assert.Equal("0x00000001", Portal.Client.PortalFeedback.Crc(1));
		Assert.Equal("1:30", Portal.Client.PortalFeedback.FrameTime(5400));
		Assert.Equal("1:00:00", Portal.Client.PortalFeedback.FrameTime(216000));
		Assert.Equal("category=bug&client_version=2026.12.4&player=5&q=a%20b", new Portal.Client.PortalFeedbackQuery { Category = "bug", ClientVersion = "2026.12.4", Player = 5, Search = "a b" }.ToQuery());
		Assert.Equal("status=spam", new Portal.Client.PortalFeedbackQuery { Status = "spam" }.ToQuery());
		Assert.True(new Portal.Client.PortalFeedbackQuery { Status = "kept" }.IsFiltered);
		Assert.Equal(["open", "kept", "spam"], Portal.Client.PortalFeedback.Statuses.Select(s => s.Key).ToArray());
		Assert.Equal(FeedbackStatuses.All, Portal.Client.PortalFeedback.Statuses.Select(s => s.Key).ToArray());
	}
}

[Collection(AdminAreaCollection.Name)]
public class StaffFeedbackProbeTests
{
	private static StaffFeedbackController Staff(ProbeDatabase probe, string query, params string[] permissions)
	{
		DefaultHttpContext http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "test")) };
		http.Request.QueryString = new QueryString(query);
		return new StaffFeedbackController(new MatchesLegacyHttpTests.OneContextFactory(probe), new MatchesLegacyHttpTests.Grants(permissions)) { ControllerContext = new ControllerContext { HttpContext = http } };
	}

	private static (int Status, JsonElement Body) Read(IActionResult result) => MatchesLegacyHttpTests.Read(result);

	private static async Task<long> Add(AppDbContext db, long reporter, string category, string description, string version = "2026.12.4", string game = "zerohour", string faction = "none", long? match = null, string? map = null, DateTime? at = null)
	{
		var report = new FeedbackReport { ReporterID = reporter, Category = category, Faction = faction, Description = description, ClientVersion = version, Game = game, ExeCrc = 1, IniCrc = 2, MatchID = match, Map = map };
		long id = await Database.Feedback.Add(db, report);
		if (at is DateTime when)
		{
			await db.FeedbackReports.Where(r => r.ID == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, when));
		}
		return id;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffListFilterAndReadTheFeedbackNewestFirst(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long reporter = await LiveControlsRoomProbeTests.AddUser(db, "Reporter", 7101);
		long other = await LiveControlsRoomProbeTests.AddUser(db, "Other", 7102);
		DateTime now = DateTime.UtcNow;
		long oldBug = await Add(db, reporter, "bug", "The Battle Bus loses its passengers.", version: "2026.12.3", at: now.AddDays(-2));
		long balance = await Add(db, other, "balance", "Overlords are too cheap.", faction: "china", match: 42, map: "Tournament Desert", at: now.AddDays(-1));
		long newBug = await Add(db, other, "bug", "Crash when the score screen opens.", game: "generals", at: now);

		Assert.Equal(403, Read(await Staff(probe, "").List(null, null, null, null, null, null, null)).Status);
		Assert.Equal(403, Read(await Staff(probe, "").Get(newBug)).Status);

		(int status, JsonElement all) = Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null));
		Assert.Equal(200, status);
		Assert.Equal([newBug, balance, oldBug], all.GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetInt64()).ToArray());
		JsonElement first = all.GetProperty("reports")[0];
		Assert.Equal(other, first.GetProperty("reporter").GetProperty("id").GetInt64());
		Assert.Equal("Other", first.GetProperty("reporter").GetProperty("name").GetString());

		long[] Ids(JsonElement body) => body.GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetInt64()).ToArray();
		Assert.Equal([newBug, oldBug], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List("bug", null, null, null, null, null, null)).Body));
		Assert.Equal([newBug], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, "generals", null, null, null, null, null)).Body));
		Assert.Equal([balance], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, "china", null, null, null, null)).Body));
		Assert.Equal([oldBug], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, "2026.12.3", null, null, null)).Body));
		Assert.Equal([oldBug], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, reporter, null, null)).Body));
		Assert.Equal([balance], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, 42, null)).Body));
		Assert.Equal([balance], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, "DESERT")).Body));
		Assert.Equal([oldBug], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, "battle bus")).Body));
		Assert.Equal(400, Read(await Staff(probe, "", Permissions.FeedbackRead).List("praise", null, null, null, null, null, null)).Status);

		StaffFeedbackController paged = Staff(probe, "?per_page=2&page=2", Permissions.FeedbackRead);
		Assert.Equal([oldBug], Ids(Read(await paged.List(null, null, null, null, null, null, null)).Body));
		Assert.Equal("3", paged.HttpContext.Response.Headers["X-Total"].ToString());

		(status, JsonElement one) = Read(await Staff(probe, "", Permissions.FeedbackRead).Get(balance));
		Assert.Equal(200, status);
		Assert.Equal("Overlords are too cheap.", one.GetProperty("description").GetString());
		Assert.Equal(42, one.GetProperty("match_id").GetInt64());
		Assert.Equal(404, Read(await Staff(probe, "", Permissions.FeedbackRead).Get(balance + 1000)).Status);

		(_, JsonElement versions) = Read(await Staff(probe, "", Permissions.FeedbackRead).ClientVersions());
		Assert.Equal(["2026.12.4", "2026.12.3"], versions.GetProperty("client_versions").EnumerateArray().Select(v => v.GetString()).ToArray());
	}

	private static async Task<IActionResult> Mark(ProbeDatabase probe, long id, string? status, params string[] permissions) =>
		await Staff(probe, "", permissions).SetStatus(id, status == null ? null : new StaffFeedbackStatusRequest { Status = status });

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffKeepAndMarkFeedbackAsSpamAndTheListHidesSpam(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long reporter = await LiveControlsRoomProbeTests.AddUser(db, "Sender", 7201);
		DateTime now = DateTime.UtcNow;
		long first = await Add(db, reporter, "bug", "The tunnel network forgets its units.", at: now.AddMinutes(-3));
		long second = await Add(db, reporter, "feedback", "buy gold now", at: now.AddMinutes(-2));
		long third = await Add(db, reporter, "feature", "Let observers pause.", at: now.AddMinutes(-1));

		Assert.Equal(403, Read(await Mark(probe, first, "spam")).Status);
		Assert.Equal(403, Read(await Mark(probe, first, "spam", Permissions.FeedbackRead)).Status);
		Assert.Equal(400, Read(await Mark(probe, first, "deleted", Permissions.FeedbackReview)).Status);
		Assert.Equal(400, Read(await Mark(probe, first, null, Permissions.FeedbackReview)).Status);
		Assert.Equal(404, Read(await Mark(probe, third + 1000, "spam", Permissions.FeedbackReview)).Status);

		Assert.IsType<NoContentResult>(await Mark(probe, first, "kept", Permissions.FeedbackReview));
		Assert.IsType<NoContentResult>(await Mark(probe, second, "spam", Permissions.FeedbackReview));
		FeedbackReport kept = await db.FeedbackReports.AsNoTracking().SingleAsync(r => r.ID == first);
		Assert.Equal(FeedbackStatuses.Kept, kept.Status);
		Assert.Equal(1L, kept.ReviewedBy);
		Assert.InRange(kept.ReviewedAt!.Value, now.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

		long[] Ids(JsonElement body) => body.GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetInt64()).ToArray();
		StaffFeedbackController all = Staff(probe, "", Permissions.FeedbackRead);
		Assert.Equal([third, first], Ids(Read(await all.List(null, null, null, null, null, null, null)).Body));
		Assert.Equal("2", all.HttpContext.Response.Headers["X-Total"].ToString());
		Assert.Equal([second], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null, "spam")).Body));
		Assert.Equal([first], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null, "kept")).Body));
		Assert.Equal([third], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null, "open")).Body));
		Assert.Equal(400, Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null, "deleted")).Status);

		(int status, JsonElement spam) = Read(await Staff(probe, "", Permissions.FeedbackRead).Get(second));
		Assert.Equal(200, status);
		Assert.Equal("spam", spam.GetProperty("status").GetString());
		Assert.Equal(1, spam.GetProperty("reviewed_by").GetProperty("id").GetInt64());
		JsonElement score = spam.GetProperty("sender_score");
		Assert.Equal(1, score.GetProperty("kept").GetInt32());
		Assert.Equal(2, score.GetProperty("decided").GetInt32());
		Assert.Equal("new", score.GetProperty("band").GetString());

		Assert.IsType<NoContentResult>(await Mark(probe, second, "open", Permissions.FeedbackReview));
		FeedbackReport reopened = await db.FeedbackReports.AsNoTracking().SingleAsync(r => r.ID == second);
		Assert.Equal(FeedbackStatuses.Open, reopened.Status);
		Assert.Null(reopened.ReviewedBy);
		Assert.Null(reopened.ReviewedAt);
		(_, JsonElement open) = Read(await Staff(probe, "", Permissions.FeedbackRead).Get(second));
		Assert.Equal(JsonValueKind.Null, open.TryGetProperty("reviewed_by", out JsonElement reviewer) ? reviewer.ValueKind : JsonValueKind.Null);
		Assert.Equal(1, open.GetProperty("sender_score").GetProperty("decided").GetInt32());
		Assert.Equal([third, second, first], Ids(Read(await Staff(probe, "", Permissions.FeedbackRead).List(null, null, null, null, null, null, null)).Body));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationGrantsReviewToEveryRoleThatReadsFeedback(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider, migrate: false);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IMigrator migrator = db.GetService<IMigrator>();
		string[] migrations = db.Database.GetMigrations().ToArray();
		string review = migrations.Single(m => m.EndsWith("_FeedbackReview", StringComparison.Ordinal));
		await migrator.MigrateAsync(migrations[Array.IndexOf(migrations, review) - 1]);

		DateTime now = DateTime.UtcNow;
		db.StoredRoles.Add(new StoredRole { Name = "reader", DisplayName = "Reader", Position = 100, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRoles.Add(new StoredRole { Name = "banner", DisplayName = "Banner", Position = 101, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "reader", Permission = Permissions.FeedbackRead });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "banner", Permission = Permissions.ModerationBan });
		await db.SaveChangesAsync();

		await migrator.MigrateAsync();

		Assert.Equal(["reader"], await db.StoredRolePermissions.Where(p => p.Permission == Permissions.FeedbackReview).Select(p => p.Role).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationGrantsFeedbackToEveryRoleThatReadsTheAuditLog(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider, migrate: false);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IMigrator migrator = db.GetService<IMigrator>();
		string[] migrations = db.Database.GetMigrations().ToArray();
		string feedback = migrations.Single(m => m.EndsWith("_Feedback", StringComparison.Ordinal));
		await migrator.MigrateAsync(migrations[Array.IndexOf(migrations, feedback) - 1]);

		DateTime now = DateTime.UtcNow;
		db.StoredRoles.Add(new StoredRole { Name = "auditor", DisplayName = "Auditor", Position = 100, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRoles.Add(new StoredRole { Name = "banner", DisplayName = "Banner", Position = 101, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "auditor", Permission = Permissions.AuditRead });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "banner", Permission = Permissions.ModerationBan });
		await db.SaveChangesAsync();

		await migrator.MigrateAsync();

		Assert.Equal(["auditor"], await db.StoredRolePermissions.Where(p => p.Permission == Permissions.FeedbackRead).Select(p => p.Role).ToListAsync());
	}
}
