using System.Text.Json;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What the case routes leave behind: a refused one stores nothing and tells nobody, a decided one is audited and told to the reporter once
[Collection(AdminAreaCollection.Name)]
public class CaseEffectTests
{
	private static async Task<long> IdOf(ProbeDatabase probe, string email) => (await PasswordPagesTests.UserByEmail(probe, email))!.ID;

	// every row a case operation may write
	private static async Task<string> StoredAsync(ProbeDatabase probe)
	{
		await using AppDbContext db = probe.Open();
		return JsonSerializer.Serialize(new
		{
			cases = await db.ModerationCases.AsNoTracking().OrderBy(c => c.ID).ToListAsync(),
			reports = await db.PlayerReports.AsNoTracking().OrderBy(r => r.ID).ToListAsync(),
			sanctions = await db.Sanctions.AsNoTracking().OrderBy(s => s.ID).ToListAsync(),
			notices = await db.StaffNotices.AsNoTracking().OrderBy(n => n.ID).ToListAsync(),
			audit = await db.AuditLog.AsNoTracking().OrderBy(a => a.ID).ToListAsync()
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedCaseOperationStoresNothingAndTellsNobody(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await new AdminBrowser(probe).SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Witness", "witness@example.org");
		long player = await IdOf(probe, "suspect@example.org");
		long witness = await IdOf(probe, "witness@example.org");
		long report;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
			var row = new PlayerReport
			{
				ReporterID = witness, ReportedUserID = player, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow.AddMinutes(-1)
			};
			db.PlayerReports.Add(row);
			await db.SaveChangesAsync();
			report = row.ID;
		}
		string root = $"/api/v1/admin/players/{player}/case";
		Dictionary<string, string> moderatorCsrf = await moderator.Csrf();
		Dictionary<string, string> adminCsrf = await admin.Csrf();
		Assert.Equal(200, (await admin.SendJson("PUT", $"{root}/claim", new { }, adminCsrf)).Status);

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			string before = await StoredAsync(probe);
			async Task Refused(int status, AdminBrowser by, Dictionary<string, string> csrf, string method, string path, object body)
			{
				Assert.Equal(status, (await by.SendJson(method, path, body, csrf)).Status);
				Assert.Equal(before, await StoredAsync(probe));
				Assert.Empty(sent);
			}
			var signals = new[] { new { kind = "report", id = report } };
			await Refused(409, moderator, moderatorCsrf, "PUT", $"{root}/claim", new { });
			await Refused(400, moderator, moderatorCsrf, "PUT", $"{root}/claim", new { take_over = true });
			await Refused(409, moderator, moderatorCsrf, "DELETE", $"{root}/claim", new { });
			await Refused(409, moderator, moderatorCsrf, "POST", $"{root}/escalate", new { note = "second opinion" });
			await Refused(403, moderator, moderatorCsrf, "DELETE", $"{root}/escalate", new { });
			await Refused(404, admin, adminCsrf, "DELETE", $"{root}/escalate", new { });
			await Refused(409, moderator, moderatorCsrf, "POST", $"{root}/close", new { signals, outcome = "no_action" });
			await Refused(409, moderator, moderatorCsrf, "POST", $"{root}/close", new { signals, outcome = "sanctioned", sanction = new { type = "mute", duration_s = 600, reason = "abuse" } });
			// no such signal waits, so there is nothing to decide
			await Refused(409, admin, adminCsrf, "POST", $"{root}/close", new { signals = new[] { new { kind = "report", id = report + 1000 } }, outcome = "no_action" });
			await Refused(404, admin, adminCsrf, "PUT", $"/api/v1/admin/players/{player + 1000}/case/claim", new { });

			PageResponse closed = await admin.SendJson("POST", $"{root}/close", new { signals, outcome = "sanctioned", sanction = new { type = "mute", duration_s = 600, reason = "abuse" } }, adminCsrf);
			Assert.Equal(200, closed.Status);
			long caseID = JsonDocument.Parse(closed.Body).RootElement.GetProperty("case_id").GetInt64();
			await using AppDbContext db = probe.Open();
			Sanction sanction = await db.Sanctions.AsNoTracking().SingleAsync();
			Assert.Equal(report, sanction.ReportID);
			Assert.Equal((caseID, sanction.ID), await db.ModerationCases.AsNoTracking().Select(c => new ValueTuple<long, long>(c.ID, c.SanctionID!.Value)).SingleAsync());
			Assert.Equal(caseID, (await db.AuditLog.AsNoTracking().SingleAsync(a => a.Action == ModerationActions.CaseClose)).TargetID);
			// the player hears of the mute first, then the reporter of the outcome
			Assert.Equal([(RealtimeGroups.User(player), nameof(IRealtimeClient.ModerationNotice)), (RealtimeGroups.User(witness), nameof(IRealtimeClient.ReportOutcome))], sent.Select(s => (s.Group, s.Method)).ToArray());
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}
}
