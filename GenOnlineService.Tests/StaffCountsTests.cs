using System.Text;
using System.Text.Json;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class StaffCountsTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLiveCountsMatchTheQueueAndCountEscalationsOnlyForSeniors(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var player = new AdminBrowser(probe);
		await player.SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Other", "other@example.org");
		long suspect = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!.ID;
		long other = (await PasswordPagesTests.UserByEmail(probe, "other@example.org"))!.ID;
		long warden = (await PasswordPagesTests.UserByEmail(probe, "warden@example.org"))!.ID;
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			await StaffRoles.Reload(db);
			foreach ((long reporter, long reported) in new[] { (other, suspect), (warden, suspect), (suspect, other) })
			{
				db.PlayerReports.Add(new PlayerReport { ReporterID = reporter, ReportedUserID = reported, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = now.AddMinutes(-1) });
			}
			db.ModerationCases.Add(new ModerationCase { UserID = suspect, OpenedAt = now, EscalatedAt = now, EscalatedByID = warden, EscalationNote = "second opinion" });
			db.StaffNotices.Add(new StaffNotice { UserID = warden, Kind = StaffNoticeKinds.ClaimTaken, PlayerID = suspect, CreatedAt = now });
			await db.SaveChangesAsync();
		}

		string[] kinds = [CaseSignalKinds.Report];
		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal((await ProbeServices.CaseRows.Queue(db, kinds)).Count, await ProbeServices.CaseRows.WaitingPlayers(db, kinds));
			StaffLiveCounts junior = await StaffCounts.ReadAsync(db, ProbeServices.WebChat(probe), new StaffCountsScope(warden, kinds, false, false), default);
			Assert.Equal(new StaffLiveCounts { PlayersToReview = 2, UnseenNotices = 1 }, junior);
			Assert.Equal(1, (await StaffCounts.ReadAsync(db, ProbeServices.WebChat(probe), new StaffCountsScope(warden, kinds, true, true), default)).Escalated);
		}

		var context = new DefaultHttpContext();
		context.Response.Body = new MemoryStream();
		await StaffCounts.StreamAsync(new ProbeFactory(probe), ProbeServices.WebChat(probe), new StaffCountsScope(warden, kinds, false, true), context.Response, TimeProvider.System, TimeSpan.Zero, default);
		string written = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
		Assert.StartsWith("event: counts\ndata: ", written);
		JsonElement counts = JsonDocument.Parse(written.Split('\n')[1]["data: ".Length..]).RootElement;
		Assert.Equal(2, counts.GetProperty("players_to_review").GetInt32());
		Assert.Equal(1, counts.GetProperty("escalated").GetInt32());
		Assert.Equal("text/event-stream", context.Response.ContentType);

		Assert.Equal(403, (await player.Get("/api/v1/admin/overview/live")).Status);

		// a role taken away ends an open stream at its next look
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		context = new DefaultHttpContext();
		context.Response.Body = new StaffWebChatTests.HookedBody("event: counts", async () =>
		{
			await using AppDbContext db = probe.Open();
			await db.UserRoles.Where(r => r.UserID == warden).ExecuteDeleteAsync();
			await StaffRoles.Reload(db);
		});
		await StaffCounts.StreamAsync(new ProbeFactory(probe), ProbeServices.WebChat(probe), new StaffCountsScope(warden, kinds, false, false), context.Response, new NoWait(), StaffCounts.Duration, stop.Token);
		Assert.False(stop.IsCancellationRequested);
	}

	private sealed class NoWait : TimeProvider
	{
		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, TimeSpan.Zero, period);
	}
}
