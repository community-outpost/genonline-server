using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class PlayerWatchlistTests
{
	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffWatchAPlayerAndTheFeedListsOnlyWhatCameAfter(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var player = new AdminBrowser(probe);
		await player.SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Witness", "witness@example.org");
		long suspect = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!.ID;
		long witness = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!.ID;
		long warden = (await PasswordPagesTests.UserByEmail(probe, "warden@example.org"))!.ID;
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
			// before the watch, so the feed leaves it out
			db.PlayerReports.Add(new PlayerReport { ReporterID = witness, ReportedUserID = suspect, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = now.AddDays(-1) });
			await db.SaveChangesAsync();
		}

		string watch = $"/api/v1/admin/players/{suspect}/watch";
		Dictionary<string, string> csrf = await moderator.Csrf();
		Assert.Equal(400, (await moderator.SendJson("PUT", watch, new { reason = " " }, csrf)).Status);
		Assert.Equal(422, (await moderator.SendJson("PUT", watch, new { reason = new string('x', ModerationManager.MaximumReasonLength + 1) }, csrf)).Status);
		Assert.Equal(404, (await moderator.SendJson("PUT", "/api/v1/admin/players/999999/watch", new { reason = "x" }, csrf)).Status);
		Assert.Equal(403, (await player.Get("/api/v1/admin/watchlist")).Status);
		Assert.Equal(404, (await moderator.Get(watch)).Status);

		Assert.Equal(204, (await moderator.SendJson("PUT", watch, new { reason = "Alt of an old ban" }, csrf)).Status);
		JsonElement entry = Assert.Single(Json(await moderator.Get("/api/v1/admin/watchlist")).GetProperty("players").EnumerateArray());
		Assert.Equal(suspect, entry.GetProperty("player").GetProperty("id").GetInt64());
		Assert.Equal(warden, entry.GetProperty("added_by").GetProperty("id").GetInt64());
		Assert.Equal("Alt of an old ban", entry.GetProperty("reason").GetString());

		await using (AppDbContext db = probe.Open())
		{
			DateTime after = now.AddMinutes(-10);
			await db.PlayerWatches.ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatedAt, after));
			db.PlayerReports.Add(new PlayerReport { ReporterID = witness, ReportedUserID = suspect, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = after.AddSeconds(1) });
			db.Sanctions.Add(new Sanction { UserID = suspect, Type = SanctionTypes.Mute, Reason = "spam", CreatedAt = after.AddSeconds(2), ExpiresAt = after.AddHours(1) });
			db.SessionEvents.Add(new SessionEvent { UserID = suspect, Kind = SessionEventKinds.Start, Result = SessionEventResults.Ok, Ip = "192.0.2.7", Country = "NL", CreatedAt = after.AddSeconds(3) });
			// a witness sign-in is not watched
			db.SessionEvents.Add(new SessionEvent { UserID = witness, Kind = SessionEventKinds.Start, Result = SessionEventResults.Ok, Ip = "192.0.2.8", CreatedAt = after.AddSeconds(3) });
			await db.SaveChangesAsync();
		}

		// sign-ins are inspection data: the moderator role lacks players.inspect, the admin role holds it
		JsonElement[] withoutInspect = Json(await moderator.Get("/api/v1/admin/watchlist/feed")).GetProperty("items").EnumerateArray().ToArray();
		Assert.Equal(["sanction", "report"], withoutInspect.Select(i => i.GetProperty("kind").GetString()).ToArray());
		await using (AppDbContext db = probe.Open())
		{
			Assert.False(await db.AuditLog.AnyAsync(a => a.Action == ModerationActions.PlayerInspect && a.TargetID == suspect));
		}

		JsonElement[] feed = Json(await admin.Get("/api/v1/admin/watchlist/feed")).GetProperty("items").EnumerateArray().ToArray();
		Assert.Equal(["sign_in", "sanction", "report"], feed.Select(i => i.GetProperty("kind").GetString()).ToArray());
		Assert.All(feed, i => Assert.Equal(suspect, i.GetProperty("player").GetProperty("id").GetInt64()));
		Assert.Equal("NL", feed[0].GetProperty("country").GetString());
		Assert.DoesNotContain("192.0.2.7", feed[0].ToString());
		Assert.Equal("mute", feed[1].GetProperty("type").GetString());

		string before = Uri.EscapeDataString(feed[0].GetProperty("at").GetString()!);
		Assert.Equal(2, Json(await admin.Get($"/api/v1/admin/watchlist/feed?before={before}")).GetProperty("items").GetArrayLength());
		Assert.Equal(400, (await moderator.Get("/api/v1/admin/watchlist/feed?before=soon")).Status);

		Assert.Equal(204, (await moderator.SendJson("PUT", watch, new { reason = "Still suspected" }, csrf)).Status);
		Assert.Equal(3, Json(await admin.Get("/api/v1/admin/watchlist/feed")).GetProperty("items").GetArrayLength());
		Assert.Equal(204, (await moderator.SendJson("DELETE", watch, new { }, csrf)).Status);
		Assert.Equal(404, (await moderator.SendJson("DELETE", watch, new { }, csrf)).Status);
		Assert.Equal(0, Json(await moderator.Get("/api/v1/admin/watchlist/feed")).GetProperty("items").GetArrayLength());

		await using AppDbContext check = probe.Open();
		Assert.Equal(2, await check.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerWatch && a.TargetID == suspect));
		Assert.Equal(1, await check.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerUnwatch && a.TargetID == suspect));
		Assert.Equal(1, await check.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerInspect && a.TargetID == suspect));
		Assert.False(await check.AuditLog.AnyAsync(a => a.Action == ModerationActions.PlayerInspect && a.TargetID == witness));
	}
}
