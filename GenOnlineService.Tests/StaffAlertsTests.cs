using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class StaffAlertsTests
{
	private static async Task ReportAsync(ProbeDatabase probe, long reporter, long reported, DateTime at)
	{
		await using AppDbContext db = probe.Open();
		db.PlayerReports.Add(new PlayerReport { ReporterID = reporter, ReportedUserID = reported, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = at });
		await db.SaveChangesAsync();
	}

	private static async Task<StaffAlert?> CheckAsync(ProbeDatabase probe, DateTime now)
	{
		return await new StaffAlertService(new ProbeFactory(probe), ProbeServices.Cards, new StaffAlertRepository(), ProbeServices.CaseRows, new GenOnlineService.Names.DisplayNameRepository()).CheckAsync(now);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyPlayersNewToTheQueueSinceTheLastCheckAreAlertedOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await new AdminBrowser(probe).SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Witness", "witness@example.org");
		long suspect = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!.ID;
		long witness = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!.ID;
		DateTime start = DateTime.UtcNow.AddMinutes(-30);
		await ReportAsync(probe, witness, suspect, start.AddMinutes(-1));

		// the first check only sets the watermark, so the older report is not posted
		Assert.Null(await CheckAsync(probe, start));
		await ReportAsync(probe, suspect, witness, start.AddSeconds(10));
		// a second report on a player already waiting is not new to the queue
		await ReportAsync(probe, witness, suspect, start.AddSeconds(20));

		StaffAlert alert = Assert.IsType<StaffAlert>(await CheckAsync(probe, start.AddSeconds(60)));
		Assert.Equal(1, alert.Count);
		Assert.Equal("Witness", Assert.Single(alert.Names).Split('#')[0]);
		Assert.Null(await CheckAsync(probe, start.AddSeconds(120)));

		// a watermark from before a stop is moved without an alert
		await ReportAsync(probe, witness, witness, start.AddMinutes(1));
		await new AdminBrowser(probe).SignUp("Third", "third@example.org");
		long third = (await PasswordPagesTests.UserByEmail(probe, "third@example.org"))!.ID;
		await ReportAsync(probe, witness, third, start.AddMinutes(15));
		Assert.Null(await CheckAsync(probe, start.AddMinutes(20)));
		await using AppDbContext db = probe.Open();
		string mark = (await db.ApplicationSettings.SingleAsync(s => s.Key == StaffAlerts.WatermarkKey)).Value;
		Assert.Equal(start.AddMinutes(20), DateTime.Parse(System.Text.Json.JsonSerializer.Deserialize<string>(mark)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
	}

	[Fact]
	public void TheMessageNamesFivePlayersAndLinksTheQueue()
	{
		var alert = new StaffAlert(7, ["A*b#0001", "B#0002", "C#0003", "D#0004", "E#0005"]);
		Assert.Equal("7 new players to review: A\\*b#0001, B#0002, C#0003, D#0004, E#0005 and 2 more\nhttps://portal.example.org/admin/cases",
			StaffAlerts.MessageOf(alert, "https://portal.example.org"));
		Assert.Equal("1 new player to review: A#0001", StaffAlerts.MessageOf(new StaffAlert(1, ["A#0001"]), null));
	}
}
