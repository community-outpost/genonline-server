using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class CaseClaimTests
{
	private sealed record Staff(AdminBrowser Moderator, AdminBrowser Admin, long Warden, long Chief, long Player);

	private static async Task<Staff> SetUpAsync(ProbeDatabase probe)
	{
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await new AdminBrowser(probe).SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Witness", "witness@example.org");
		long player = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!.ID;
		long witness = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!.ID;
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		db.PlayerReports.Add(new PlayerReport
		{
			ReporterID = witness, ReportedUserID = player, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow.AddMinutes(-1)
		});
		await db.SaveChangesAsync();
		return new Staff(moderator, admin,
			(await PasswordPagesTests.UserByEmail(probe, "warden@example.org"))!.ID,
			(await PasswordPagesTests.UserByEmail(probe, "chief@example.org"))!.ID, player);
	}

	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	private static async Task IdleAsync(ProbeDatabase probe, long player)
	{
		await using AppDbContext db = probe.Open();
		DateTime old = DateTime.UtcNow - Database.Cases.ClaimIdle - TimeSpan.FromMinutes(1);
		await db.ModerationCases.Where(c => c.UserID == player).ExecuteUpdateAsync(set => set.SetProperty(c => c.LastActiveAt, old).SetProperty(c => c.ClaimedAt, old));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnIdleClaimIsFreeAndItsTakeoverIsAuditedAndToldToTheHolder(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		Dictionary<string, string> adminCsrf = await staff.Admin.Csrf();
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		Assert.Equal(200, (await staff.Admin.SendJson("PUT", $"/api/v1/admin/players/{staff.Player}/case/claim", new { }, adminCsrf)).Status);
		Assert.Equal(0, Json(await staff.Moderator.Get("/api/v1/admin/cases?claimed=unclaimed")).GetProperty("cases").GetArrayLength());

		await IdleAsync(probe, staff.Player);
		JsonElement row = Assert.Single(Json(await staff.Moderator.Get("/api/v1/admin/cases?claimed=unclaimed")).GetProperty("cases").EnumerateArray());
		Assert.True(row.GetProperty("claim_expired").GetBoolean());
		Assert.Equal(staff.Chief, row.GetProperty("claimed_by").GetProperty("id").GetInt64());

		PageResponse next = await staff.Moderator.SendJson("POST", "/api/v1/admin/cases/claim-next", new { }, moderatorCsrf);
		Assert.Equal(200, next.Status);
		Assert.Equal(staff.Warden, Json(next).GetProperty("case").GetProperty("claimed_by").GetProperty("id").GetInt64());

		await using (AppDbContext db = probe.Open())
		{
			AuditLogEntry takeover = await db.AuditLog.SingleAsync(a => a.Action == ModerationActions.CaseTakeover);
			Assert.Equal(staff.Player, takeover.TargetID);
			Assert.Equal(staff.Warden, takeover.ActorID);
			JsonElement details = JsonDocument.Parse(takeover.Details!).RootElement;
			Assert.True(details.GetProperty("expired").GetBoolean());
			Assert.Equal(staff.Chief, details.GetProperty("from").GetInt64());
		}

		JsonElement notices = Json(await staff.Admin.Get("/api/v1/admin/notices"));
		Assert.Equal(1, notices.GetProperty("unseen").GetInt32());
		JsonElement notice = Assert.Single(notices.GetProperty("notices").EnumerateArray());
		Assert.Equal("claim_taken", notice.GetProperty("kind").GetString());
		Assert.Equal(staff.Player, notice.GetProperty("player").GetProperty("id").GetInt64());
		Assert.Equal(staff.Warden, notice.GetProperty("actor").GetProperty("id").GetInt64());
		Assert.Equal(0, Json(await staff.Moderator.Get("/api/v1/admin/notices")).GetProperty("unseen").GetInt32());
		Assert.Equal(204, (await staff.Admin.SendJson("POST", "/api/v1/admin/notices/seen", new { }, adminCsrf)).Status);
		JsonElement seen = Json(await staff.Admin.Get("/api/v1/admin/notices"));
		Assert.Equal(0, seen.GetProperty("unseen").GetInt32());
		Assert.True(Assert.Single(seen.GetProperty("notices").EnumerateArray()).GetProperty("seen").GetBoolean());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALiveClaimIsTakenOverOnlyOnPurposeWithANote(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		string claim = $"/api/v1/admin/players/{staff.Player}/case/claim";
		Dictionary<string, string> adminCsrf = await staff.Admin.Csrf();
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		Assert.Equal(200, (await staff.Admin.SendJson("PUT", claim, new { }, adminCsrf)).Status);

		Assert.Equal(409, (await staff.Moderator.SendJson("PUT", claim, new { }, moderatorCsrf)).Status);
		Assert.Equal(409, (await staff.Moderator.SendJson("DELETE", claim, new { }, moderatorCsrf)).Status);
		Assert.Equal(400, (await staff.Moderator.SendJson("PUT", claim, new { take_over = true }, moderatorCsrf)).Status);
		Assert.Equal(204, (await staff.Moderator.SendJson("POST", "/api/v1/admin/cases/claim-next", new { }, moderatorCsrf)).Status);

		PageResponse taken = await staff.Moderator.SendJson("PUT", claim, new { take_over = true, note = "Chief is off for the night" }, moderatorCsrf);
		Assert.Equal(200, taken.Status);
		Assert.Equal(staff.Warden, Json(taken).GetProperty("claimed_by").GetProperty("id").GetInt64());
		Assert.False(Json(taken).TryGetProperty("claim_expired", out _));

		await using (AppDbContext db = probe.Open())
		{
			AuditLogEntry takeover = await db.AuditLog.SingleAsync(a => a.Action == ModerationActions.CaseTakeover);
			Assert.Equal("Chief is off for the night", takeover.Reason);
			Assert.False(JsonDocument.Parse(takeover.Details!).RootElement.GetProperty("expired").GetBoolean());
			StaffNotice notice = await db.StaffNotices.SingleAsync();
			Assert.Equal(staff.Chief, notice.UserID);
			Assert.Equal("Chief is off for the night", notice.Note);
		}

		// the holder claiming again only keeps the claim fresh, and only the holder releases
		Assert.Equal(200, (await staff.Moderator.SendJson("PUT", claim, new { }, moderatorCsrf)).Status);
		Assert.Equal(409, (await staff.Admin.SendJson("DELETE", claim, new { }, adminCsrf)).Status);
		Assert.Equal(204, (await staff.Moderator.SendJson("DELETE", claim, new { }, moderatorCsrf)).Status);
		Assert.Equal(204, (await staff.Moderator.SendJson("DELETE", claim, new { }, moderatorCsrf)).Status);
		await using AppDbContext check = probe.Open();
		Assert.Equal(1, await check.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseTakeover));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ReadingTheCaseKeepsTheHoldersClaimLive(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		Assert.Equal(200, (await staff.Moderator.SendJson("PUT", $"/api/v1/admin/players/{staff.Player}/case/claim", new { }, moderatorCsrf)).Status);
		await IdleAsync(probe, staff.Player);

		await staff.Admin.Get($"/api/v1/admin/players/{staff.Player}/case");
		JsonElement byOther = Json(await staff.Moderator.Get("/api/v1/admin/cases")).GetProperty("cases")[0];
		Assert.True(byOther.GetProperty("claim_expired").GetBoolean());

		await staff.Moderator.Get($"/api/v1/admin/players/{staff.Player}/case");
		JsonElement byHolder = Json(await staff.Moderator.Get("/api/v1/admin/cases")).GetProperty("cases")[0];
		Assert.False(byHolder.TryGetProperty("claim_expired", out _));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyTheHolderClosesACaseWhileItsClaimIsLive(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		Dictionary<string, string> adminCsrf = await staff.Admin.Csrf();
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		long report;
		await using (AppDbContext db = probe.Open())
		{
			report = await db.PlayerReports.Where(r => r.ReportedUserID == staff.Player).Select(r => r.ID).SingleAsync();
		}
		string close = $"/api/v1/admin/players/{staff.Player}/case/close";
		var signals = new[] { new { kind = "report", id = report } };
		Assert.Equal(200, (await staff.Admin.SendJson("PUT", $"/api/v1/admin/players/{staff.Player}/case/claim", new { }, adminCsrf)).Status);

		PageResponse refused = await staff.Moderator.SendJson("POST", close, new { signals, outcome = "no_action" }, moderatorCsrf);
		Assert.Equal(409, refused.Status);
		Assert.Equal("claim", Json(refused).GetProperty("params").GetProperty("what").GetString());
		Assert.Equal(409, (await staff.Moderator.SendJson("POST", close, new { signals, outcome = "sanctioned", sanction = new { type = "mute", duration_s = 600, reason = "abuse" } }, moderatorCsrf)).Status);
		await using (AppDbContext db = probe.Open())
		{
			Assert.False(await db.Sanctions.AnyAsync(s => s.UserID == staff.Player));
			Assert.Equal(PlayerReportStatuses.Open, (await db.PlayerReports.SingleAsync(r => r.ID == report)).Status);
		}

		await IdleAsync(probe, staff.Player);
		Assert.Equal(200, (await staff.Moderator.SendJson("POST", close, new { signals, outcome = "no_action" }, moderatorCsrf)).Status);
	}

	[Fact]
	public void AClaimIsLiveUntilTheIdleTimePasses()
	{
		DateTime now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
		Assert.False(Database.Cases.IsLive(new ModerationCase(), now));
		Assert.True(Database.Cases.IsLive(new ModerationCase { ClaimedByID = 1, ClaimedAt = now.AddMinutes(-29) }, now));
		Assert.False(Database.Cases.IsLive(new ModerationCase { ClaimedByID = 1, ClaimedAt = now.AddMinutes(-31) }, now));
		Assert.True(Database.Cases.IsLive(new ModerationCase { ClaimedByID = 1, ClaimedAt = now.AddHours(-5), LastActiveAt = now.AddMinutes(-1) }, now));
	}
}
