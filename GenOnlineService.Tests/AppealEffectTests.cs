using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What the appeal and feedback review routes leave behind: a refused one stores nothing
[Collection(AdminAreaCollection.Name)]
public class AppealEffectTests
{
	private static async Task<long> IdOf(ProbeDatabase probe, string email) => (await PasswordPagesTests.UserByEmail(probe, email))!.ID;

	// every row an appeal decision or a feedback review may write
	private static async Task<string> StoredAsync(ProbeDatabase probe)
	{
		await using AppDbContext db = probe.Open();
		return JsonSerializer.Serialize(new
		{
			appeals = await db.Appeals.AsNoTracking().OrderBy(a => a.ID).ToListAsync(),
			sanctions = await db.Sanctions.AsNoTracking().OrderBy(s => s.ID).ToListAsync(),
			targets = await db.SanctionTargets.AsNoTracking().OrderBy(t => t.ID).ToListAsync(),
			feedback = await db.FeedbackReports.AsNoTracking().OrderBy(r => r.ID).ToListAsync(),
			audit = await db.AuditLog.AsNoTracking().OrderBy(a => a.ID).ToListAsync()
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedDecisionOrReviewStoresNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		await new AdminBrowser(probe).SignUp("Suspect", "suspect@example.org");
		long chief = await IdOf(probe, "chief@example.org");
		long player = await IdOf(probe, "suspect@example.org");
		DateTime now = DateTime.UtcNow;
		long mute, appeal, own, feedback;
		await using (AppDbContext db = probe.Open())
		{
			// a moderator who may review nothing
			await db.StoredRolePermissions.Where(p => p.Role == StaffRoles.Moderator && (p.Permission == Permissions.AppealsReview || p.Permission == Permissions.FeedbackReview)).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
			var muted = new Sanction { UserID = player, Type = SanctionTypes.Mute, Reason = "spam", CreatedByKind = AuditActorKinds.User, CreatedByID = chief, CreatedAt = now.AddDays(-1), ExpiresAt = now.AddDays(10) };
			var staff = new Sanction { UserID = chief, Type = SanctionTypes.Mute, Reason = "spam", CreatedByKind = AuditActorKinds.User, CreatedByID = player, CreatedAt = now.AddDays(-1), ExpiresAt = now.AddDays(10) };
			db.Sanctions.AddRange(muted, staff);
			await db.SaveChangesAsync();
			var theirs = new Appeal { SanctionID = muted.ID, UserID = player, Text = "please", CreatedAt = now };
			var mine = new Appeal { SanctionID = staff.ID, UserID = chief, Text = "please", CreatedAt = now };
			var report = new FeedbackReport { ReporterID = player, Category = "bug", Faction = "none", Description = "it broke", ClientVersion = "1", Game = "zerohour", ExeCrc = 1, IniCrc = 2, CreatedAt = now };
			db.AddRange(theirs, mine, report);
			await db.SaveChangesAsync();
			(mute, appeal, own, feedback) = (muted.ID, theirs.ID, mine.ID, report.ID);
		}
		Dictionary<string, string> adminCsrf = await admin.Csrf();
		Dictionary<string, string> moderatorCsrf = await moderator.Csrf();
		string before = await StoredAsync(probe);
		async Task Refused(int status, AdminBrowser by, Dictionary<string, string> csrf, string method, string path, object body)
		{
			Assert.Equal(status, (await by.SendJson(method, "/api/v1/" + path, body, csrf)).Status);
			Assert.Equal(before, await StoredAsync(probe));
		}
		string decision = $"appeals/{appeal}/decision";
		await Refused(403, moderator, moderatorCsrf, "POST", decision, new { decision = "lift", reason = "mine" });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "maybe", reason = "x" });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "lift", reason = "  " });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "lift", reason = new string('x', ModerationManager.MaximumReasonLength + 1) });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "shorten", reason = "x" });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "shorten", reason = "x", expires_at = now.AddDays(20) });
		await Refused(400, admin, adminCsrf, "POST", decision, new { decision = "lift", reason = "x", remove_hardware = true });
		await Refused(400, admin, adminCsrf, "POST", $"appeals/{own}/decision", new { decision = "lift", reason = "mine" });
		await Refused(404, admin, adminCsrf, "POST", "appeals/999999/decision", new { decision = "lift", reason = "x" });
		await Refused(403, moderator, moderatorCsrf, "PUT", $"feedback_reports/{feedback}/status", new { status = "kept" });
		await Refused(400, admin, adminCsrf, "PUT", $"feedback_reports/{feedback}/status", new { status = "deleted" });
		await Refused(404, admin, adminCsrf, "PUT", "feedback_reports/999999/status", new { status = "spam" });

		Assert.Equal(200, (await admin.SendJson("POST", $"/api/v1/{decision}", new { decision = "lift", reason = "fine" }, adminCsrf)).Status);
		Assert.Equal(204, (await admin.SendJson("PUT", $"/api/v1/feedback_reports/{feedback}/status", new { status = "spam" }, adminCsrf)).Status);
		await using (AppDbContext db = probe.Open())
		{
			Appeal decided = await db.Appeals.AsNoTracking().SingleAsync(a => a.ID == appeal);
			Assert.Equal((AppealStatuses.Lifted, (long?)chief, "fine"), (decided.Status, decided.DecidedByID, decided.DecisionReason));
			Sanction lifted = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute);
			Assert.NotNull(lifted.LiftedAt);
			Assert.Equal(1, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.AppealDecide));
			Assert.Equal(chief, (await db.FeedbackReports.AsNoTracking().SingleAsync(r => r.ID == feedback)).ReviewedBy);
		}

		// a decision is final
		before = await StoredAsync(probe);
		await Refused(409, admin, adminCsrf, "POST", decision, new { decision = "uphold", reason = "no" });
	}
}
