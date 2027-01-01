using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What the note and watch routes leave behind: a refused one stores nothing, an allowed one also writes the staff log
[Collection(AdminAreaCollection.Name)]
public class StaffToolEffectTests
{
	private static async Task<long> IdOf(ProbeDatabase probe, string email) => (await PasswordPagesTests.UserByEmail(probe, email))!.ID;

	private static async Task<string> StoredAsync(ProbeDatabase probe)
	{
		await using AppDbContext db = probe.Open();
		return JsonSerializer.Serialize(new
		{
			notes = await db.PlayerNotes.AsNoTracking().OrderBy(n => n.ID).ToListAsync(),
			watches = await db.PlayerWatches.AsNoTracking().OrderBy(w => w.UserID).ToListAsync(),
			notices = await db.StaffNotices.AsNoTracking().OrderBy(n => n.ID).ToListAsync(),
			audit = await db.AuditLog.AsNoTracking().OrderBy(a => a.ID).ToListAsync()
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedNoteOrWatchStoresNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var suspect = new AdminBrowser(probe);
		await suspect.SignUp("Suspect", "suspect@example.org");
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}
		long chief = await IdOf(probe, "chief@example.org");
		long player = await IdOf(probe, "suspect@example.org");
		Dictionary<string, string> adminCsrf = await admin.Csrf();
		Dictionary<string, string> moderatorCsrf = await moderator.Csrf();
		string notes = $"/api/v1/admin/players/{player}/notes";
		string watch = $"/api/v1/admin/players/{player}/watch";

		Assert.Equal(200, (await admin.SendJson("POST", notes, new { text = " first " }, adminCsrf)).Status);
		long note;
		await using (AppDbContext db = probe.Open())
		{
			PlayerNote stored = await db.PlayerNotes.AsNoTracking().SingleAsync();
			Assert.Equal((player, chief, "first"), (stored.UserID, stored.AuthorID, stored.Text));
			Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerNoteAdd));
			db.StaffNotices.Add(new StaffNotice { UserID = chief, Kind = StaffNoticeKinds.ClaimTaken, PlayerID = player, CreatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
			note = stored.ID;
		}

		string before = await StoredAsync(probe);
		async Task Refused(int status, AdminBrowser by, Dictionary<string, string> csrf, string method, string path, object? body = null)
		{
			Assert.Equal(status, (await by.SendJson(method, path, body ?? new { }, csrf)).Status);
			Assert.Equal(before, await StoredAsync(probe));
		}
		await Refused(400, admin, adminCsrf, "POST", notes, new { text = "  " });
		await Refused(422, admin, adminCsrf, "POST", notes, new { text = new string('x', Database.PlayerNotes.TextMaxLength + 1) });
		await Refused(404, admin, adminCsrf, "POST", "/api/v1/admin/players/999999/notes", new { text = "x" });
		await Refused(404, admin, adminCsrf, "DELETE", $"{notes}/999999");
		await Refused(403, moderator, moderatorCsrf, "DELETE", $"{notes}/{note}");
		await Refused(400, admin, adminCsrf, "PUT", watch, new { reason = "" });
		await Refused(404, admin, adminCsrf, "PUT", "/api/v1/admin/players/999999/watch", new { reason = "x" });
		await Refused(404, admin, adminCsrf, "DELETE", watch);
		// marking seen touches the caller's own notices only
		await Refused(204, moderator, moderatorCsrf, "POST", "/api/v1/admin/notices/seen");

		Assert.Equal(204, (await admin.SendJson("PUT", watch, new { reason = "alt" }, adminCsrf)).Status);
		Assert.Equal(204, (await admin.SendJson("POST", "/api/v1/admin/notices/seen", new { }, adminCsrf)).Status);
		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal("alt", (await db.PlayerWatches.AsNoTracking().SingleAsync()).Reason);
			Assert.NotNull((await db.StaffNotices.AsNoTracking().SingleAsync()).SeenAt);
			Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerWatch));
		}
	}
}
