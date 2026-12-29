using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class CaseEscalationTests
{
	private sealed record Staff(AdminBrowser Moderator, AdminBrowser Admin, long Warden, long Chief, long Player, long Other);

	private static async Task<Staff> SetUpAsync(ProbeDatabase probe)
	{
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		foreach ((string name, string email) in new[] { ("Suspect", "suspect@example.org"), ("Other", "other@example.org"), ("Witness", "witness@example.org") })
		{
			await new AdminBrowser(probe).SignUp(name, email);
		}
		long player = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!.ID;
		long other = (await PasswordPagesTests.UserByEmail(probe, "other@example.org"))!.ID;
		long witness = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!.ID;
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		// the other player waits longer, so without the escalation it would come first
		foreach ((long reported, int minutes) in new[] { (player, 1), (other, 10) })
		{
			db.PlayerReports.Add(new PlayerReport
			{
				ReporterID = witness, ReportedUserID = reported, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow.AddMinutes(-minutes)
			});
		}
		await db.SaveChangesAsync();
		return new Staff(moderator, admin,
			(await PasswordPagesTests.UserByEmail(probe, "warden@example.org"))!.ID,
			(await PasswordPagesTests.UserByEmail(probe, "chief@example.org"))!.ID, player, other);
	}

	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	private static long[] Players(JsonElement queue) => queue.GetProperty("cases").EnumerateArray().Select(r => r.GetProperty("player").GetProperty("id").GetInt64()).ToArray();

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnEscalatedCaseWaitsForASeniorWhoDecidesItOrHandsItBack(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		string root = $"/api/v1/admin/players/{staff.Player}/case";
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		Dictionary<string, string> adminCsrf = await staff.Admin.Csrf();

		Assert.Equal(409, (await staff.Moderator.SendJson("POST", $"{root}/escalate", new { note = "second opinion" }, moderatorCsrf)).Status);
		Assert.Equal(200, (await staff.Moderator.SendJson("PUT", $"{root}/claim", new { }, moderatorCsrf)).Status);
		Assert.Equal(400, (await staff.Moderator.SendJson("POST", $"{root}/escalate", new { note = " " }, moderatorCsrf)).Status);
		PageResponse escalated = await staff.Moderator.SendJson("POST", $"{root}/escalate", new { note = "Looks like a ban evader, need a second opinion" }, moderatorCsrf);
		Assert.Equal(200, escalated.Status);
		Assert.False(Json(escalated).TryGetProperty("claimed_by", out _));
		Assert.Equal(staff.Warden, Json(escalated).GetProperty("escalation").GetProperty("by").GetProperty("id").GetInt64());
		Assert.Equal(409, (await staff.Moderator.SendJson("POST", $"{root}/escalate", new { note = "again" }, moderatorCsrf)).Status);

		Assert.Equal([staff.Player], Players(Json(await staff.Moderator.Get("/api/v1/admin/cases?escalated=only"))));
		Assert.Equal([staff.Other], Players(Json(await staff.Moderator.Get("/api/v1/admin/cases?escalated=exclude"))));
		Assert.Equal(400, (await staff.Moderator.Get("/api/v1/admin/cases?escalated=maybe")).Status);
		JsonElement row = Json(await staff.Moderator.Get("/api/v1/admin/cases?escalated=only")).GetProperty("cases")[0];
		Assert.Equal("Looks like a ban evader, need a second opinion", row.GetProperty("escalation").GetProperty("note").GetString());
		Assert.Equal([staff.Other, staff.Player], Players(Json(await staff.Moderator.Get("/api/v1/admin/cases"))));
		Assert.Equal([staff.Player, staff.Other], Players(Json(await staff.Admin.Get("/api/v1/admin/cases"))));

		Assert.Equal(403, (await staff.Moderator.SendJson("PUT", $"{root}/claim", new { }, moderatorCsrf)).Status);
		Assert.Equal(403, (await staff.Moderator.SendJson("DELETE", $"{root}/escalate", new { }, moderatorCsrf)).Status);
		object[] waiting = Json(await staff.Moderator.Get(root)).GetProperty("signals").EnumerateArray().Select(s => (object)new { kind = s.GetProperty("kind").GetString(), id = s.GetProperty("id").GetInt64() }).ToArray();
		Assert.Equal(403, (await staff.Moderator.SendJson("POST", $"{root}/close", new { signals = waiting, outcome = "no_action" }, moderatorCsrf)).Status);
		PageResponse moderatorNext = await staff.Moderator.SendJson("POST", "/api/v1/admin/cases/claim-next", new { }, moderatorCsrf);
		Assert.Equal(staff.Other, Json(moderatorNext).GetProperty("player").GetProperty("id").GetInt64());

		PageResponse handedBack = await staff.Admin.SendJson("DELETE", $"{root}/escalate", new { note = "Not an evader, the accounts share a school network" }, adminCsrf);
		Assert.Equal(200, handedBack.Status);
		Assert.Equal(staff.Warden, Json(handedBack).GetProperty("claimed_by").GetProperty("id").GetInt64());
		Assert.False(Json(handedBack).TryGetProperty("escalation", out _));
		JsonElement notice = Assert.Single(Json(await staff.Moderator.Get("/api/v1/admin/notices")).GetProperty("notices").EnumerateArray());
		Assert.Equal("case_returned", notice.GetProperty("kind").GetString());
		Assert.Equal(404, (await staff.Admin.SendJson("DELETE", $"{root}/escalate", new { }, adminCsrf)).Status);

		Assert.Equal(200, (await staff.Moderator.SendJson("POST", $"{root}/escalate", new { note = "Still unsure" }, moderatorCsrf)).Status);
		PageResponse adminNext = await staff.Admin.SendJson("POST", "/api/v1/admin/cases/claim-next", new { }, adminCsrf);
		Assert.Equal(staff.Player, Json(adminNext).GetProperty("player").GetProperty("id").GetInt64());
		// a senior who lets go keeps the escalation for the next senior
		Assert.Equal(204, (await staff.Admin.SendJson("DELETE", $"{root}/claim", new { }, adminCsrf)).Status);
		Assert.Equal([staff.Player], Players(Json(await staff.Admin.Get("/api/v1/admin/cases?escalated=only"))));
		Assert.Equal(200, (await staff.Admin.SendJson("PUT", $"{root}/claim", new { }, adminCsrf)).Status);

		JsonElement detail = Json(await staff.Admin.Get(root));
		Assert.Equal("Still unsure", detail.GetProperty("case").GetProperty("escalation").GetProperty("note").GetString());
		object[] signals = detail.GetProperty("signals").EnumerateArray().Select(s => (object)new { kind = s.GetProperty("kind").GetString(), id = s.GetProperty("id").GetInt64() }).ToArray();
		Assert.Equal(200, (await staff.Admin.SendJson("POST", $"{root}/close", new { signals, outcome = "no_action", note = "shared network" }, adminCsrf)).Status);

		await using AppDbContext db = probe.Open();
		ModerationCase closed = await db.ModerationCases.SingleAsync(c => c.UserID == staff.Player);
		Assert.Equal(ModerationCaseStatuses.Closed, closed.Status);
		Assert.Equal("Still unsure", closed.EscalationNote);
		Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseEscalate && a.TargetID == staff.Player));
		Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseReturn && a.TargetID == staff.Player));
	}

	[Fact]
	public void SeniorsAreAdminsAndOwnersByDefault()
	{
		Assert.Contains(Permissions.ModerationEscalations, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.Contains(Permissions.ModerationEscalations, RoleCatalog.Defaults.Roles[RoleCatalog.Owner].Permissions);
		Assert.DoesNotContain(Permissions.ModerationEscalations, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
	}
}
