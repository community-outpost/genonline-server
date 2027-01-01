using System.Text.Json;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class PlayerNotesTests
{
	private sealed record Staff(AdminBrowser Moderator, AdminBrowser Admin, AdminBrowser Player, User Suspect, User ModeratorUser);

	private static async Task<Staff> SetUpAsync(ProbeDatabase probe)
	{
		var moderator = new AdminBrowser(probe);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var player = new AdminBrowser(probe);
		await player.SignUp("Suspect", "suspect@example.org");
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}
		return new Staff(moderator, admin, player,
			(await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!,
			(await PasswordPagesTests.UserByEmail(probe, "warden@example.org"))!);
	}

	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffAddNotesThatOnlyTheAuthorOrAHigherRankRemoves(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe);
		string notes = $"/api/v1/admin/players/{staff.Suspect.ID}/notes";
		Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
		Dictionary<string, string> adminCsrf = await staff.Admin.Csrf();

		Assert.Equal(400, (await staff.Moderator.SendJson("POST", notes, new { text = "  " }, moderatorCsrf)).Status);
		Assert.Equal(422, (await staff.Moderator.SendJson("POST", notes, new { text = new string('x', 1001) }, moderatorCsrf)).Status);
		Assert.Equal(403, (await staff.Player.Get(notes)).Status);

		PageResponse added = await staff.Moderator.SendJson("POST", notes, new { text = "  Suspected alt of an old ban  " }, moderatorCsrf);
		Assert.Equal(200, added.Status);
		JsonElement own = Assert.Single(Json(added).GetProperty("notes").EnumerateArray());
		Assert.Equal("Suspected alt of an old ban", own.GetProperty("text").GetString());
		Assert.Equal(staff.ModeratorUser.ID, own.GetProperty("author").GetProperty("id").GetInt64());
		Assert.True(own.GetProperty("can_remove").GetBoolean());

		PageResponse byAdmin = await staff.Admin.SendJson("POST", notes, new { text = "Watch the next lobby reports" }, adminCsrf);
		JsonElement[] listed = Json(byAdmin).GetProperty("notes").EnumerateArray().ToArray();
		Assert.Equal(2, listed.Length);
		Assert.Equal("Watch the next lobby reports", listed[0].GetProperty("text").GetString());
		Assert.True(listed[1].GetProperty("can_remove").GetBoolean());

		JsonElement[] seenByModerator = Json(await staff.Moderator.Get(notes)).GetProperty("notes").EnumerateArray().ToArray();
		Assert.False(seenByModerator[0].GetProperty("can_remove").GetBoolean());
		long adminNote = seenByModerator[0].GetProperty("id").GetInt64();
		long moderatorNote = seenByModerator[1].GetProperty("id").GetInt64();

		Assert.Equal(403, (await staff.Moderator.SendJson("DELETE", $"{notes}/{adminNote}", new { }, moderatorCsrf)).Status);
		Assert.Equal(204, (await staff.Admin.SendJson("DELETE", $"{notes}/{moderatorNote}", new { }, adminCsrf)).Status);
		Assert.Equal(404, (await staff.Admin.SendJson("DELETE", $"{notes}/{moderatorNote}", new { }, adminCsrf)).Status);
		Assert.Equal(404, (await staff.Admin.SendJson("DELETE", $"/api/v1/admin/players/{staff.ModeratorUser.ID}/notes/{adminNote}", new { }, adminCsrf)).Status);
		Assert.Equal(204, (await staff.Admin.SendJson("DELETE", $"{notes}/{adminNote}", new { }, adminCsrf)).Status);
		Assert.Equal(0, Json(await staff.Moderator.Get(notes)).GetProperty("notes").GetArrayLength());

		await using AppDbContext db = probe.Open();
		Assert.Equal(2, await db.PlayerNotes.CountAsync(n => n.UserID == staff.Suspect.ID && n.DeletedAt != null));
		Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerNoteAdd && a.TargetID == staff.Suspect.ID));
		Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.PlayerNoteDelete && a.TargetID == staff.Suspect.ID));
	}

	[Theory]
	[InlineData(1, 1000, 1, 2000, true)]
	[InlineData(1, 1000, 2, 2000, false)]
	[InlineData(1, 2000, 2, 1000, true)]
	[InlineData(1, 1000, 2, 1000, false)]
	public void TheAuthorOrAHigherRankMayRemove(long me, int myRank, long author, int authorRank, bool may) =>
		Assert.Equal(may, PlayerNoteActions.MayRemove(me, myRank, author, authorRank));
}
