using System.Reflection;
using System.Text.Json;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class ReporterOutcomeRuleTests
{
	[Fact]
	public void TheEventCarriesTheReportOnly()
	{
		DateTime reported = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
		DateTime decided = new DateTime(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc);
		string json = JsonSerializer.Serialize(ReportOutcomeEvent.Of(new Database.ReporterReport(41, 7, PlayerReportCategories.Cheating, reported, ReportOutcomes.ActionTaken, decided)), RealtimeJson.Create());
		Assert.Equal("{\"report_id\":41,\"category\":\"cheating\",\"reported_at\":\"2026-12-07T10:00:00Z\",\"outcome\":\"action_taken\",\"decided_at\":\"2026-12-08T09:30:00Z\"}", json);
	}

	[Fact]
	public void TheListIsAGameSessionRoute()
	{
		MethodInfo list = typeof(MeReportsController).GetMethod(nameof(MeReportsController.List))!;
		Assert.Equal("GET ~/api/v1/me/reports", list.GetCustomAttributes<HttpMethodAttribute>().Select(a => a.HttpMethods.Single() + " " + a.Template).Single());
		Assert.Equal(SessionTokenHandler.SchemeName, typeof(MeReportsController).GetCustomAttribute<AuthorizeAttribute>()!.AuthenticationSchemes);
	}
}

[Collection(AdminAreaCollection.Name)]
public class ReporterOutcomeProbeTests
{
	private static async Task<long> Report(AppDbContext db, long reporter, long reported, string category, DateTime at)
	{
		var report = new PlayerReport { ReporterID = reporter, ReportedUserID = reported, Category = category, Reason = "secret reason", Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = at };
		db.PlayerReports.Add(report);
		await db.SaveChangesAsync();
		return report.ID;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EachReporterLearnsTheOutcomeOfTheirOwnReportAndNothingElse(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long moderator = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 4001, StaffRoles.Moderator);
		long suspect = await LiveControlsRoomProbeTests.AddUser(db, "Suspect", 4002);
		long witness = await LiveControlsRoomProbeTests.AddUser(db, "Witness", 4003);
		long other = await LiveControlsRoomProbeTests.AddUser(db, "Bystander", 4004);
		long innocent = await LiveControlsRoomProbeTests.AddUser(db, "Innocent", 4005);
		DateTime now = DateTime.UtcNow;
		long first = await Report(db, witness, suspect, PlayerReportCategories.Cheating, now.AddMinutes(-30));
		long second = await Report(db, other, suspect, PlayerReportCategories.Chat, now.AddMinutes(-20));
		long dismissed = await Report(db, witness, innocent, PlayerReportCategories.Griefing, now.AddMinutes(-10));
		db.Sanctions.Add(new Sanction { UserID = suspect, Type = SanctionTypes.Ban, Reason = "ban reason", CreatedByKind = AuditActorKinds.User, CreatedByID = moderator, CreatedAt = now });
		await db.SaveChangesAsync();
		long ban = (await db.Sanctions.AsNoTracking().SingleAsync()).ID;

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			(_, ModerationCase? sanctioned, _) = await ProbeServices.CaseRows.Close(db, suspect, [new(CaseSignalKinds.Report, first), new(CaseSignalKinds.Report, second)],
				moderator, AuditActorKinds.User, ModerationCaseOutcomes.Sanctioned, "staff note", ban, now);
			await ProbeServices.Cases(new ProbeFactory(probe)).TellReportersAsync(db, sanctioned!.ID);
			(_, ModerationCase? cleared, _) = await ProbeServices.CaseRows.Close(db, innocent, [new(CaseSignalKinds.Report, dismissed)],
				moderator, AuditActorKinds.User, ModerationCaseOutcomes.NoAction, null, null, now);
			await ProbeServices.Cases(new ProbeFactory(probe)).TellReportersAsync(db, cleared!.ID);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}

		Assert.Equal(
			[(RealtimeGroups.User(witness), first, ReportOutcomes.ActionTaken), (RealtimeGroups.User(other), second, ReportOutcomes.ActionTaken), (RealtimeGroups.User(witness), dismissed, ReportOutcomes.NoAction)],
			sent.Select(s => (s.Group, Assert.IsType<ReportOutcomeEvent>(s.Event).ReportId, ((ReportOutcomeEvent)s.Event!).Outcome)).ToArray());
		Assert.All(sent, s => Assert.Equal(nameof(IRealtimeClient.ReportOutcome), s.Method));

		List<Database.ReporterReport> mine = await ProbeServices.ReporterRows.Mine(db, witness);
		Assert.Equal([(dismissed, ReportOutcomes.NoAction), (first, ReportOutcomes.ActionTaken)], mine.Select(r => (r.ID, r.Outcome)).ToArray());
		Assert.All(mine, r => Assert.NotNull(r.DecidedAt));
		Assert.Equal(ReportOutcomes.ActionTaken, Assert.Single(await ProbeServices.ReporterRows.Mine(db, other)).Outcome);
		Assert.Empty(await ProbeServices.ReporterRows.Mine(db, suspect));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheAccountPageShowsTheOutcomeAndNeverTheSanction(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var reporter = new AdminBrowser(probe);
		await reporter.SignUp("Witness", "witness@example.org");
		User me = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!;

		PageResponse empty = await reporter.Get(AccountsController.ReportsPath);
		Assert.Equal(200, empty.Status);
		Assert.Contains("No reports", empty.Body);

		await using (AppDbContext db = probe.Open())
		{
			long moderator = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 4011, StaffRoles.Moderator);
			long suspect = await LiveControlsRoomProbeTests.AddUser(db, "Suspect", 4012);
			long report = await Report(db, me.ID, suspect, PlayerReportCategories.Harassment, DateTime.UtcNow.AddHours(-1));
			await Report(db, me.ID, moderator, PlayerReportCategories.Other, DateTime.UtcNow);
			await ProbeServices.CaseRows.Close(db, suspect, [new(CaseSignalKinds.Report, report)], moderator, AuditActorKinds.User, ModerationCaseOutcomes.Sanctioned, "staff note", null, DateTime.UtcNow);
		}

		PageResponse page = await reporter.Get(AccountsController.ReportsPath);
		Assert.Equal(200, page.Status);
		Assert.Contains("Harassment", page.Body);
		Assert.Contains("Action was taken", page.Body);
		Assert.Contains("Waiting for a moderator", page.Body);
		Assert.DoesNotContain("Suspect", page.Body);
		Assert.DoesNotContain("staff note", page.Body);
		Assert.DoesNotContain("secret reason", page.Body);
	}
}
