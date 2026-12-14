/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using System.Text;
using System.Text.Json;
using GenOnlineService.Portal.Client;
using GenOnlineService.Rest;
using GenOnlineService.Service;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GenOnlineService.Tests;

public class CaseMediaFileTests
{
	public static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 2, 0, 0, 0, 2, 8, 6, 0, 0, 0];

	public static byte[] Jpeg() => [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1];

	public static byte[] Webp() => [.. "RIFF"u8, 30, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0];

	public static byte[] Mp4() => [0, 0, 0, 24, .. "ftypisom"u8, 0, 0, 2, 0, .. "isomiso2"u8, 0, 0, 0, 8, .. "free"u8];

	public static byte[] Webm() => [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0x82, 0x84, .. "webm"u8, 0x42, 0x87, 0x81, 0x04];

	[Fact]
	public void TheTypeComesFromTheFirstBytes()
	{
		Assert.Equal((CaseMediaKinds.Screenshot, "image/png", "png"), CaseMediaActions.Sniff(Png()));
		Assert.Equal((CaseMediaKinds.Screenshot, "image/jpeg", "jpg"), CaseMediaActions.Sniff(Jpeg()));
		Assert.Equal((CaseMediaKinds.Screenshot, "image/webp", "webp"), CaseMediaActions.Sniff(Webp()));
		Assert.Equal((CaseMediaKinds.Video, "video/mp4", "mp4"), CaseMediaActions.Sniff(Mp4()));
		Assert.Equal((CaseMediaKinds.Video, "video/webm", "webm"), CaseMediaActions.Sniff(Webm()));
	}

	[Fact]
	public void OtherFilesHaveNoType()
	{
		Assert.Null(CaseMediaActions.Sniff("GIF89a......"u8));
		Assert.Null(CaseMediaActions.Sniff("<html><script>alert(1)</script>"u8));
		Assert.Null(CaseMediaActions.Sniff([]));
		// a Matroska file that is not WebM
		Assert.Null(CaseMediaActions.Sniff([0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0x82, 0x88, .. "matroska"u8]));
	}

	[Fact]
	public async Task TheDiskStoreKeepsKeysInsideItsFolder()
	{
		string root = Path.Combine(Path.GetTempPath(), "go-case-media-" + Guid.NewGuid().ToString("N"));
		try
		{
			var store = new DiskObjectStore(root);
			await store.PutAsync("case-media/7/a.png", new StoredObject(Png(), "image/png"));
			StoredObject? read = await store.GetAsync("case-media/7/a.png");
			Assert.Equal(Png(), read!.Bytes);
			Assert.Equal("image/png", read.ContentType);
			Assert.Equal(["case-media/7/a.png"], await store.ListAsync("case-media/"));
			foreach (string key in new[] { "../outside.png", "case-media/../../x", "/etc/passwd", "C:/x.png", "a\\b.png", "case-media//x.png" })
			{
				await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(key));
			}
			await store.DeleteAsync("case-media/7/a.png");
			Assert.Null(await store.GetAsync("case-media/7/a.png"));
			await Assert.ThrowsAsync<NotSupportedException>(() => store.MakePublicAsync("case-media/7/a.png"));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	// a folder set with a separator at the end, as in disk_path "/var/lib/go/media/", works as without one
	[Fact]
	public async Task TheDiskStoreTakesAFolderWithASeparatorAtTheEnd()
	{
		string root = Path.Combine(Path.GetTempPath(), "go-case-media-" + Guid.NewGuid().ToString("N"));
		try
		{
			foreach (string configured in new[] { root + Path.DirectorySeparatorChar, root + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar, root + "/" })
			{
				var store = new DiskObjectStore(configured);
				await store.PutAsync("case-media/7/a.png", new StoredObject(Png(), "image/png"));
				Assert.Equal(Png(), (await store.GetAsync("case-media/7/a.png"))!.Bytes);
				Assert.NotNull(await store.HeadAsync("case-media/7/a.png"));
				Assert.Equal(["case-media/7/a.png"], await store.ListAsync("case-media/"));
				await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync("../outside.png"));
				await store.DeleteAsync("case-media/7/a.png");
				Assert.Null(await store.GetAsync("case-media/7/a.png"));
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Theory]
	[InlineData("", null)]
	[InlineData("75", 75.0)]
	[InlineData("12:34", 754.0)]
	[InlineData("1:02:03", 3723.0)]
	public void TheTimeInTheGameReadsAsMinutesAndSeconds(string text, double? seconds)
	{
		Assert.True(PortalCaseMediaText.TryParseInGame(text, out double? read));
		Assert.Equal(seconds, read);
	}

	[Theory]
	[InlineData("12:60")]
	[InlineData("abc")]
	[InlineData("1:2:3:4")]
	[InlineData("-5")]
	[InlineData("12:")]
	public void ATimeThatIsNoTimeIsRefused(string text)
	{
		Assert.False(PortalCaseMediaText.TryParseInGame(text, out _));
	}

	[Fact]
	public void TheTimeShowsAsMinutesAndSeconds()
	{
		Assert.Equal("0:05", PortalCaseMediaText.InGame(5.7));
		Assert.Equal("12:34", PortalCaseMediaText.InGame(754));
		Assert.Equal("1:02:03", PortalCaseMediaText.InGame(3723));
	}
}

[Collection(AdminAreaCollection.Name)]
public class CaseMediaTests
{
	private sealed record Staff(AdminBrowser Moderator, AdminBrowser Admin, AdminBrowser PlayerBrowser, User Player, User Other, long ReportID, long ModuleID, long OtherReportID);

	// a store that signs links, as the S3 bucket does
	private sealed class SigningStore(IMatchDataStore inner) : IMatchDataStore
	{
		public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default) => inner.ListAsync(prefix, cancellationToken);
		public Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken = default) => inner.HeadAsync(key, cancellationToken);
		public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken = default) => inner.GetAsync(key, cancellationToken);
		public Task PutAsync(string key, StoredObject value, CancellationToken cancellationToken = default) => inner.PutAsync(key, value, cancellationToken);
		public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
		public Task MakePublicAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException("case media is never public");
		public Task<string?> SignedReadUrlAsync(string key, string contentType, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
			Task.FromResult<string?>($"https://bucket.example.org/{key}?type={Uri.EscapeDataString(contentType)}&ttl={(int)lifetime.TotalSeconds}&sig=x");
	}

	private static async Task<Staff> SetUpAsync(ProbeDatabase probe, CaseMediaSettings? settings)
	{
		void Configure(IServiceCollection services)
		{
			if (settings != null)
			{
				services.AddSingleton(settings);
			}
		}
		var moderator = new AdminBrowser(probe, Configure);
		await moderator.SignUp("Warden", "warden@example.org");
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Moderator);
		var admin = new AdminBrowser(probe, Configure);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		var player = new AdminBrowser(probe, Configure);
		await player.SignUp("Suspect", "suspect@example.org");
		await new AdminBrowser(probe).SignUp("Witness", "witness@example.org");
		await new AdminBrowser(probe).SignUp("Bystander", "bystander@example.org");
		await using AppDbContext db = probe.Open();
		await StaffRoles.Reload(db);
		User suspect = (await PasswordPagesTests.UserByEmail(probe, "suspect@example.org"))!;
		User witness = (await PasswordPagesTests.UserByEmail(probe, "witness@example.org"))!;
		User bystander = (await PasswordPagesTests.UserByEmail(probe, "bystander@example.org"))!;
		DateTime now = DateTime.UtcNow;
		var report = new PlayerReport
		{
			ReporterID = witness.ID, ReportedUserID = suspect.ID, Category = PlayerReportCategories.Cheating, Reason = "map hack",
			Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = now.AddMinutes(-3)
		};
		var other = new PlayerReport
		{
			ReporterID = witness.ID, ReportedUserID = bystander.ID, Category = PlayerReportCategories.Other,
			Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = now.AddMinutes(-2)
		};
		var module = new AnticheatModuleReport { UserId = suspect.ID, MatchId = 0, ModuleName = "inject.dll", ModulePath = "C:\\tmp\\", ModuleSize = 4096, CreatedAt = now.AddMinutes(-1) };
		db.PlayerReports.AddRange(report, other);
		db.AnticheatModuleReports.Add(module);
		await db.SaveChangesAsync();
		return new Staff(moderator, admin, player, suspect, bystander, report.ID, module.ReportId, other.ID);
	}

	private static CaseMediaSettings DiskSettings(string root, long maxScreenshot = CaseMediaSettings.DefaultMaxScreenshotBytes, long maxVideo = CaseMediaSettings.DefaultMaxVideoBytes, bool signing = false)
	{
		IMatchDataStore store = new DiskObjectStore(root);
		if (signing)
		{
			store = new SigningStore(store);
		}
		return new CaseMediaSettings(() => store, maxScreenshot, maxVideo);
	}

	private static async Task<PageResponse> UploadAsync(AdminBrowser browser, long userID, string signalKind, long signalID, string kind, byte[] file,
		Dictionary<string, string>? csrf, string? caption = null, string? matchID = null, string? atS = null, string fileName = "proof.bin")
	{
		using var form = new MultipartFormDataContent();
		if (signalKind != "")
		{
			form.Add(new StringContent(signalKind), "signal_kind");
			form.Add(new StringContent(signalID.ToString()), "signal_id");
		}
		form.Add(new StringContent(kind), "kind");
		if (caption != null)
		{
			form.Add(new StringContent(caption), "caption");
		}
		if (matchID != null)
		{
			form.Add(new StringContent(matchID), "match_id");
		}
		if (atS != null)
		{
			form.Add(new StringContent(atS), "at_s");
		}
		form.Add(new ByteArrayContent(file), "file", fileName);
		byte[] body = await form.ReadAsByteArrayAsync();
		return await browser.SendBody("POST", signalKind == "" ? $"/api/v1/admin/players/{userID}/media" : $"/api/v1/admin/players/{userID}/case/media", body, form.Headers.ContentType!.ToString(), csrf);
	}

	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	private static string? FieldOf(PageResponse response) => Json(response).TryGetProperty("params", out JsonElement p) && p.TryGetProperty("field", out JsonElement f) ? f.GetString() : null;

	private static string TempRoot() => Path.Combine(Path.GetTempPath(), "go-case-media-" + Guid.NewGuid().ToString("N"));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffAddVideosAndScreenshotsThatTheCaseListsAndRemoveThemAgain(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();

			PageResponse shot = await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf, caption: "  Units seen through the fog  ", matchID: "9000001", atS: "754");
			Assert.Equal(201, shot.Status);
			JsonElement shotView = Json(shot);
			long shotID = shotView.GetProperty("id").GetInt64();
			Assert.Equal("screenshot", shotView.GetProperty("kind").GetString());
			Assert.Equal("image/png", shotView.GetProperty("content_type").GetString());
			Assert.Equal("Units seen through the fog", shotView.GetProperty("caption").GetString());
			Assert.Equal(9000001, shotView.GetProperty("match_id").GetInt64());
			Assert.Equal(754, shotView.GetProperty("at_s").GetDouble());
			Assert.Equal("staff", shotView.GetProperty("source").GetString());
			Assert.Equal($"/api/v1/admin/case-media/{shotID}/file", shotView.GetProperty("url").GetString());
			Assert.Equal("Chief", shotView.GetProperty("added_by").GetProperty("name").GetString());

			PageResponse clip = await UploadAsync(staff.Admin, staff.Player.ID, "modules", staff.ModuleID, "video", CaseMediaFileTests.Mp4(), csrf, fileName: "clip.mp4");
			Assert.Equal(201, clip.Status);
			long clipID = Json(clip).GetProperty("id").GetInt64();
			Assert.Equal("video/mp4", Json(clip).GetProperty("content_type").GetString());
			// the moderator may add to a report, which any staff member works
			PageResponse fromModerator = await UploadAsync(staff.Moderator, staff.Player.ID, "report", staff.ReportID, "video", CaseMediaFileTests.Webm(), await staff.Moderator.Csrf());
			Assert.Equal(201, fromModerator.Status);

			JsonElement detail = Json(await staff.Admin.Get($"/api/v1/admin/players/{staff.Player.ID}/case"));
			JsonElement report = detail.GetProperty("signals").EnumerateArray().Single(s => s.GetProperty("kind").GetString() == "report");
			Assert.Equal(["screenshot", "video"], report.GetProperty("media").EnumerateArray().Select(m => m.GetProperty("kind").GetString()!).Order().ToArray());
			JsonElement modules = detail.GetProperty("signals").EnumerateArray().Single(s => s.GetProperty("kind").GetString() == "modules");
			Assert.Equal(clipID, Assert.Single(modules.GetProperty("media").EnumerateArray()).GetProperty("id").GetInt64());

			PageResponse file = await staff.Admin.Get($"/api/v1/admin/case-media/{shotID}/file");
			Assert.Equal(200, file.Status);
			Assert.Equal(CaseMediaFileTests.Png(), file.Raw);
			Assert.Equal("image/png", file.Headers!.ContentType.ToString());
			Assert.Equal("nosniff", file.Headers["X-Content-Type-Options"].ToString());
			Assert.StartsWith("private", file.Headers.CacheControl.ToString());

			await using (AppDbContext db = probe.Open())
			{
				CaseMedia row = await db.CaseMedia.SingleAsync(m => m.ID == shotID);
				Assert.StartsWith($"case-media/{staff.Player.ID}/", row.ObjectKey);
				Assert.Equal(staff.Player.ID, row.UserID);
				Assert.Equal(AuditActorKinds.User, row.AddedByKind);
				Assert.Equal(3, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseMediaAdd && a.TargetID == staff.Player.ID));
				Assert.True(File.Exists(Path.Combine(root, row.ObjectKey)));
			}

			PageResponse removed = await staff.Admin.SendJson("DELETE", $"/api/v1/admin/case-media/{shotID}", new { }, csrf);
			Assert.Equal(204, removed.Status);
			Assert.Equal(404, (await staff.Admin.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);
			Assert.Equal(404, (await staff.Admin.SendJson("DELETE", $"/api/v1/admin/case-media/{shotID}", new { }, csrf)).Status);
			await using (AppDbContext db = probe.Open())
			{
				Assert.False(await db.CaseMedia.AnyAsync(m => m.ID == shotID));
				Assert.Equal(2, await db.CaseMedia.CountAsync());
				Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseMediaDelete && a.TargetID == staff.Player.ID));
			}
			Assert.Equal(2, Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count());
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WrongFilesTooLargeFilesAndForeignSignalsAreRefusedAndStoreNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root, maxScreenshot: 64, maxVideo: 128));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			long user = staff.Player.ID;

			PageResponse gif = await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", [.. "GIF89a"u8, 1, 0, 1, 0], csrf);
			Assert.Equal(400, gif.Status);
			Assert.Equal("file", FieldOf(gif));
			// a picture sent as a video, and a script with an image name
			Assert.Equal("file", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "video", CaseMediaFileTests.Png(), csrf, fileName: "clip.mp4")));
			Assert.Equal("file", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", "<script>alert(1)</script>"u8.ToArray(), csrf, fileName: "a.png")));
			Assert.Equal("file", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", [], csrf)));

			byte[] bigPng = [.. CaseMediaFileTests.Png(), .. new byte[64]];
			PageResponse big = await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", bigPng, csrf);
			Assert.Equal(413, big.Status);
			Assert.Equal(64, Json(big).GetProperty("params").GetProperty("max").GetInt64());
			byte[] bigMp4 = [.. CaseMediaFileTests.Mp4(), .. new byte[128]];
			Assert.Equal(413, (await UploadAsync(staff.Admin, user, "report", staff.ReportID, "video", bigMp4, csrf)).Status);

			Assert.Equal("kind", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "gif", CaseMediaFileTests.Png(), csrf)));
			Assert.Equal("signal_kind", FieldOf(await UploadAsync(staff.Admin, user, "nonsense", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf)));
			Assert.Equal("caption", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf, caption: new string('x', 513))));
			Assert.Equal("match_id", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf, matchID: "-4")));
			Assert.Equal("at_s", FieldOf(await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf, atS: "100000")));

			// another player's signal, and one that does not exist
			Assert.Equal(404, (await UploadAsync(staff.Admin, user, "report", staff.OtherReportID, "screenshot", CaseMediaFileTests.Png(), csrf)).Status);
			Assert.Equal(404, (await UploadAsync(staff.Admin, user, "modules", staff.ModuleID + 1000, "screenshot", CaseMediaFileTests.Png(), csrf)).Status);

			// without the page's CSRF header
			Assert.Equal(400, (await UploadAsync(staff.Admin, user, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), null)).Status);

			await using AppDbContext db = probe.Open();
			Assert.Equal(0, await db.CaseMedia.CountAsync());
			Assert.False(await db.AuditLog.AnyAsync(a => a.Action == ModerationActions.CaseMediaAdd));
			Assert.False(Directory.Exists(Path.Combine(root, "case-media")) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyStaffWhoMayWorkTheSignalAddReadOrRemoveItsMedia(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			long clipID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "modules", staff.ModuleID, "video", CaseMediaFileTests.Mp4(), csrf)).GetProperty("id").GetInt64();
			long shotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf)).GetProperty("id").GetInt64();

			// the moderator lacks anticheat.review: the module signal's media is not theirs to add, read or remove
			Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
			Assert.Equal(403, (await UploadAsync(staff.Moderator, staff.Player.ID, "modules", staff.ModuleID, "screenshot", CaseMediaFileTests.Png(), moderatorCsrf)).Status);
			Assert.Equal(403, (await staff.Moderator.Get($"/api/v1/admin/case-media/{clipID}/file")).Status);
			Assert.Equal(403, (await staff.Moderator.SendJson("DELETE", $"/api/v1/admin/case-media/{clipID}", new { }, moderatorCsrf)).Status);
			Assert.Equal(200, (await staff.Moderator.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);

			// a signed-in player who is no staff, the player of the case included; the portal gives them no CSRF token, so a write stops at
			// that check or at the permission
			Assert.Equal(403, (await staff.PlayerBrowser.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);
			Assert.Contains((await UploadAsync(staff.PlayerBrowser, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), null)).Status, new[] { 400, 403 });
			Assert.Contains((await staff.PlayerBrowser.SendJson("DELETE", $"/api/v1/admin/case-media/{shotID}", new { })).Status, new[] { 400, 403 });

			// no session at all
			var anonymous = new AdminBrowser(probe, services => services.AddSingleton(DiskSettings(root)));
			PageResponse signedOut = await anonymous.Get($"/api/v1/admin/case-media/{shotID}/file");
			Assert.Equal(401, signedOut.Status);
			Assert.NotEqual(CaseMediaFileTests.Png(), signedOut.Raw);

			await using AppDbContext db = probe.Open();
			Assert.Equal(2, await db.CaseMedia.CountAsync());
			Assert.False(await db.AuditLog.AnyAsync(a => a.Action == ModerationActions.CaseMediaDelete));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABucketThatSignsLinksSendsTheBrowserToAShortLivedLink(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root, signing: true));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			JsonElement view = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "video", CaseMediaFileTests.Webm(), csrf));
			PageResponse file = await staff.Admin.Get(view.GetProperty("url").GetString()!);
			Assert.Equal(302, file.Status);
			Assert.StartsWith("https://bucket.example.org/case-media/", file.Location);
			Assert.Contains("type=video%2Fwebm", file.Location);
			Assert.Contains("ttl=300", file.Location);
			Assert.Equal("private, no-store", file.Headers!.CacheControl.ToString());
			// the signed link is for staff only too
			Assert.Equal(403, (await staff.PlayerBrowser.Get(view.GetProperty("url").GetString()!)).Status);
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WithoutAStoreTheCaseStillLoadsAndUploadsAnswer503(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Staff staff = await SetUpAsync(probe, null);
		PageResponse upload = await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), await staff.Admin.Csrf());
		Assert.Equal(503, upload.Status);
		Assert.Equal(200, (await staff.Admin.Get($"/api/v1/admin/players/{staff.Player.ID}/case")).Status);
	}

	private static JsonElement[] HistoryOf(PageResponse response) => Json(response).GetProperty("media").EnumerateArray().ToArray();

	private static JsonElement ItemOf(PageResponse response, long mediaID) => HistoryOf(response).Single(i => i.GetProperty("media").GetProperty("id").GetInt64() == mediaID);

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheProfileKeepsEveryMediaThroughACaseCloseASanctionLiftAndThePurges(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			long shotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf, caption: "Radar through the fog")).GetProperty("id").GetInt64();
			long clipID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "modules", staff.ModuleID, "video", CaseMediaFileTests.Mp4(), csrf)).GetProperty("id").GetInt64();
			await UploadAsync(staff.Admin, staff.Other.ID, "report", staff.OtherReportID, "screenshot", CaseMediaFileTests.Png(), csrf);
			string history = $"/api/v1/admin/players/{staff.Player.ID}/media";

			// both wait in the open case; another player's media is not listed
			PageResponse open = await staff.Admin.Get(history);
			Assert.Equal(200, open.Status);
			Assert.Equal([clipID, shotID], HistoryOf(open).Select(i => i.GetProperty("media").GetProperty("id").GetInt64()).ToArray());
			Assert.All(HistoryOf(open), i => Assert.Equal("waiting", i.GetProperty("case").GetProperty("status").GetString()));
			Assert.Equal("2", open.Headers!["X-Total"].ToString());
			Assert.Equal([shotID], HistoryOf(await staff.Admin.Get(history + "?kind=screenshot")).Select(i => i.GetProperty("media").GetProperty("id").GetInt64()).ToArray());
			PageResponse first = await staff.Admin.Get(history + "?per_page=1");
			Assert.Single(HistoryOf(first));
			Assert.Equal("2", first.Headers!["X-Next-Page"].ToString());
			Assert.Equal(400, (await staff.Admin.Get(history + "?kind=gif")).Status);
			Assert.Equal(404, (await staff.Admin.Get("/api/v1/admin/players/999999999/media")).Status);

			// closing the report with a mute keeps the screenshot, now under the closed case; the module still waits
			Assert.Equal(200, (await staff.Admin.SendJson("PUT", $"/api/v1/admin/players/{staff.Player.ID}/case/claim", new { }, csrf)).Status);
			PageResponse closed = await staff.Admin.SendJson("POST", $"/api/v1/admin/players/{staff.Player.ID}/case/close",
				new { signals = new[] { new { kind = "report", id = staff.ReportID } }, outcome = "sanctioned", sanction = new { type = "mute", duration_s = 600, reason = "abuse" } }, csrf);
			Assert.Equal(200, closed.Status);
			long sanctionID = Json(closed).GetProperty("sanction_id").GetInt64();
			JsonElement shot = ItemOf(await staff.Admin.Get(history), shotID).GetProperty("case");
			Assert.Equal("closed", shot.GetProperty("status").GetString());
			Assert.Equal("sanctioned", shot.GetProperty("outcome").GetString());
			Assert.Equal("mute", shot.GetProperty("sanction_type").GetString());
			Assert.Equal("active", shot.GetProperty("sanction_state").GetString());
			long caseID = shot.GetProperty("case_id").GetInt64();
			Assert.Equal("waiting", ItemOf(await staff.Admin.Get(history), clipID).GetProperty("case").GetProperty("status").GetString());

			// the decided case page still shows it
			JsonElement decided = Json(await staff.Admin.Get($"/api/v1/admin/cases/{caseID}"));
			Assert.Contains(decided.GetProperty("signals").EnumerateArray(), s => s.TryGetProperty("media", out JsonElement m) && m.EnumerateArray().Any(x => x.GetProperty("id").GetInt64() == shotID));

			// lifting the mute keeps it and says so
			await using (AppDbContext db = probe.Open())
			{
				Assert.Equal(1, await Database.Moderation.LiftActiveSanctions(db, staff.Player.ID, SanctionTypes.Mute, "appeal granted", GenOnlineService.Realtime.SanctionActions.ApiActorOf((await PasswordPagesTests.UserByEmail(probe, "chief@example.org"))!.ID)));
			}
			Assert.Equal("lifted", ItemOf(await staff.Admin.Get(history), shotID).GetProperty("case").GetProperty("sanction_state").GetString());

			// the purges remove the resolved report, the ended targets and then the lifted sanction; the media and their files stay
			await using (AppDbContext db = probe.Open())
			{
				await Database.Chat.PurgeExpired(db, DateTime.UtcNow.AddDays(60));
				Assert.False(await db.PlayerReports.AnyAsync(r => r.ID == staff.ReportID));
				await Database.Moderation.PurgeEndedTargets(db, DateTime.UtcNow.AddYears(3));
				(int sanctions, _) = await Database.Moderation.PurgeExpired(db, DateTime.UtcNow.AddYears(3));
				Assert.True(sanctions >= 1);
				Assert.False(await db.Sanctions.AnyAsync(s => s.ID == sanctionID));
			}
			PageResponse later = await staff.Admin.Get(history);
			Assert.Equal(2, HistoryOf(later).Length);
			JsonElement kept = ItemOf(later, shotID).GetProperty("case");
			Assert.Equal("closed", kept.GetProperty("status").GetString());
			Assert.Equal(caseID, kept.GetProperty("case_id").GetInt64());
			Assert.Equal("sanctioned", kept.GetProperty("outcome").GetString());
			Assert.Equal("deleted", kept.GetProperty("sanction_state").GetString());
			Assert.Equal("Radar through the fog", ItemOf(later, shotID).GetProperty("media").GetProperty("caption").GetString());
			PageResponse file = await staff.Admin.Get($"/api/v1/admin/case-media/{shotID}/file");
			Assert.Equal(200, file.Status);
			Assert.Equal(CaseMediaFileTests.Png(), file.Raw);

			// closing the module signal with no action: the clip moves to that case
			PageResponse noAction = await staff.Admin.SendJson("POST", $"/api/v1/admin/players/{staff.Player.ID}/case/close",
				new { signals = new[] { new { kind = "modules", id = staff.ModuleID } }, outcome = "no_action" }, csrf);
			Assert.Equal(200, noAction.Status);
			JsonElement clip = ItemOf(await staff.Admin.Get(history), clipID).GetProperty("case");
			Assert.Equal("closed", clip.GetProperty("status").GetString());
			Assert.Equal("no_action", clip.GetProperty("outcome").GetString());
			Assert.False(clip.TryGetProperty("sanction_state", out _));
			await using (AppDbContext db = probe.Open())
			{
				Assert.Equal(2, await db.CaseMedia.CountAsync(m => m.UserID == staff.Player.ID && m.CaseID != null));
			}
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ACaseCloseLinksOnlyTheMediaOfTheSignalsItDecidedAndALateUploadFindsTheCase(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			CaseMediaSettings settings = DiskSettings(root);
			Staff staff = await SetUpAsync(probe, settings);
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			long adminID = (await PasswordPagesTests.UserByEmail(probe, "chief@example.org"))!.ID;
			long elsewhereID;
			await using (AppDbContext db = probe.Open())
			{
				var elsewhere = new PlayerReport
				{
					ReporterID = staff.Other.ID, ReportedUserID = staff.Player.ID, Category = PlayerReportCategories.Other,
					Evidence = "{\"messages\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow.AddMinutes(-1)
				};
				db.PlayerReports.Add(elsewhere);
				await db.SaveChangesAsync();
				elsewhereID = elsewhere.ID;
			}
			long shotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf)).GetProperty("id").GetInt64();
			long elsewhereShotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", elsewhereID, "screenshot", CaseMediaFileTests.Png(), csrf)).GetProperty("id").GetInt64();

			// one selected report is resolved outside the case while the page is open; the close skips it and leaves its media alone
			await using (AppDbContext db = probe.Open())
			{
				Assert.True(await Database.Chat.ResolveReport(db, elsewhereID, PlayerReportStatuses.Dismissed, null, AuditActorKinds.User, adminID));
			}
			Assert.Equal(200, (await staff.Admin.SendJson("PUT", $"/api/v1/admin/players/{staff.Player.ID}/case/claim", new { }, csrf)).Status);
			Assert.Equal(200, (await staff.Admin.SendJson("POST", $"/api/v1/admin/players/{staff.Player.ID}/case/close",
				new { signals = new[] { new { kind = "report", id = staff.ReportID }, new { kind = "report", id = elsewhereID } }, outcome = "no_action" }, csrf)).Status);
			await using (AppDbContext db = probe.Open())
			{
				long caseID = (await db.PlayerReports.AsNoTracking().SingleAsync(r => r.ID == staff.ReportID)).CaseID!.Value;
				Assert.Equal(caseID, (await db.CaseMedia.AsNoTracking().SingleAsync(m => m.ID == shotID)).CaseID);
				Assert.Null((await db.CaseMedia.AsNoTracking().SingleAsync(m => m.ID == elsewhereShotID)).CaseID);

				// an upload that read the signal before the close stores its row after it: the row still gets the case
				var late = new CaseMedia
				{
					UserID = staff.Player.ID, SignalKind = CaseSignalKinds.Report, SignalID = staff.ReportID, Kind = CaseMediaKinds.Screenshot,
					ObjectKey = $"{CaseMediaSettings.Prefix}{staff.Player.ID}/{Guid.NewGuid():N}.png", ContentType = "image/png", SizeBytes = CaseMediaFileTests.Png().LongLength,
					Source = CaseMediaSources.Staff, CaseID = null, AddedAt = DateTime.UtcNow, AddedByKind = AuditActorKinds.User, AddedByID = adminID
				};
				await CaseMediaActions.AddAsync(db, settings.Store!, late, CaseMediaFileTests.Png(), GenOnlineService.Realtime.SanctionActions.ApiActorOf(adminID), CancellationToken.None);
				Assert.Equal(caseID, (await db.CaseMedia.AsNoTracking().SingleAsync(m => m.ID == late.ID)).CaseID);
			}
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyStaffWhoMayWorkTheSignalsSeeTheProfileMedia(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			long shotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "report", staff.ReportID, "screenshot", CaseMediaFileTests.Png(), csrf)).GetProperty("id").GetInt64();
			await UploadAsync(staff.Admin, staff.Player.ID, "modules", staff.ModuleID, "video", CaseMediaFileTests.Mp4(), csrf);
			string history = $"/api/v1/admin/players/{staff.Player.ID}/media";

			// a moderator without anticheat.review sees the report's media only
			PageResponse moderator = await staff.Moderator.Get(history);
			Assert.Equal(200, moderator.Status);
			Assert.Equal(shotID, Assert.Single(HistoryOf(moderator)).GetProperty("media").GetProperty("id").GetInt64());
			Assert.Equal("1", moderator.Headers!["X-Total"].ToString());
			Assert.Equal(2, HistoryOf(await staff.Admin.Get(history)).Length);

			// the player, even about themself, and a browser without a session are refused
			Assert.Equal(403, (await staff.PlayerBrowser.Get(history)).Status);
			Assert.Equal(401, (await new AdminBrowser(probe).Get(history)).Status);
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffAddMediaToThePlayerOnlyAndLinkItToASignalLater(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			Dictionary<string, string> csrf = await staff.Admin.Csrf();
			Dictionary<string, string> moderatorCsrf = await staff.Moderator.Csrf();
			string history = $"/api/v1/admin/players/{staff.Player.ID}/media";
			string waiting = $"/api/v1/admin/players/{staff.Player.ID}/case";

			// a moderator adds a screenshot without a signal: on the profile as not linked, on no case
			PageResponse added = await UploadAsync(staff.Moderator, staff.Player.ID, "", 0, "screenshot", CaseMediaFileTests.Png(), moderatorCsrf, caption: "Lobby name");
			Assert.Equal(201, added.Status);
			long shotID = Json(added).GetProperty("id").GetInt64();
			Assert.Equal(JsonValueKind.Null, Json(added).GetProperty("signal_kind").ValueKind);
			JsonElement item = ItemOf(await staff.Admin.Get(history), shotID);
			Assert.Equal("unlinked", item.GetProperty("case").GetProperty("status").GetString());
			Assert.All(Json(await staff.Admin.Get(waiting)).GetProperty("signals").EnumerateArray(), s => Assert.Equal(0, s.TryGetProperty("media", out JsonElement m) && m.ValueKind == JsonValueKind.Array ? m.GetArrayLength() : 0));
			Assert.Equal(200, (await staff.Moderator.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);
			// a signal half named, or a player that does not exist, is refused
			using (var half = new MultipartFormDataContent())
			{
				half.Add(new StringContent("7"), "signal_id");
				half.Add(new StringContent("screenshot"), "kind");
				half.Add(new ByteArrayContent(CaseMediaFileTests.Png()), "file", "a.png");
				Assert.Equal(400, (await staff.Admin.SendBody("POST", history, await half.ReadAsByteArrayAsync(), half.Headers.ContentType!.ToString(), csrf)).Status);
			}
			Assert.Equal(404, (await UploadAsync(staff.Admin, 999999999, "", 0, "screenshot", CaseMediaFileTests.Png(), csrf)).Status);

			// the signals to link to: the moderator sees the report only, the admin also the module
			Assert.Equal(["report"], Json(await staff.Moderator.Get(history + "/signals")).GetProperty("signals").EnumerateArray().Select(s => s.GetProperty("kind").GetString()!).ToArray());
			Assert.Equal(["modules", "report"], Json(await staff.Admin.Get(history + "/signals")).GetProperty("signals").EnumerateArray().Select(s => s.GetProperty("kind").GetString()!).Order().ToArray());

			// the moderator may not link it to a module signal, nobody to another player's signal
			string link = $"/api/v1/admin/case-media/{shotID}/link";
			Assert.Equal(403, (await staff.Moderator.SendJson("POST", link, new { signal_kind = "modules", signal_id = staff.ModuleID }, moderatorCsrf)).Status);
			Assert.Equal(404, (await staff.Admin.SendJson("POST", link, new { signal_kind = "report", signal_id = staff.OtherReportID }, csrf)).Status);
			Assert.Equal(400, (await staff.Admin.SendJson("POST", link, new { signal_kind = "nope", signal_id = 1 }, csrf)).Status);

			// linked to the report, it shows on the case and stays on the profile; a second link is refused
			PageResponse linked = await staff.Moderator.SendJson("POST", link, new { signal_kind = "report", signal_id = staff.ReportID }, moderatorCsrf);
			Assert.Equal(200, linked.Status);
			Assert.Equal("report", Json(linked).GetProperty("signal_kind").GetString());
			JsonElement report = Json(await staff.Admin.Get(waiting)).GetProperty("signals").EnumerateArray().Single(s => s.GetProperty("kind").GetString() == "report");
			Assert.Equal(shotID, Assert.Single(report.GetProperty("media").EnumerateArray()).GetProperty("id").GetInt64());
			Assert.Equal("waiting", ItemOf(await staff.Admin.Get(history), shotID).GetProperty("case").GetProperty("status").GetString());
			Assert.Equal(409, (await staff.Admin.SendJson("POST", link, new { signal_kind = "modules", signal_id = staff.ModuleID }, csrf)).Status);

			// a second player-only item is removed again
			long clipID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "", 0, "video", CaseMediaFileTests.Webm(), csrf)).GetProperty("id").GetInt64();
			Assert.Equal(204, (await staff.Moderator.SendJson("DELETE", $"/api/v1/admin/case-media/{clipID}", new { }, moderatorCsrf)).Status);
			Assert.Single(HistoryOf(await staff.Admin.Get(history)));

			await using AppDbContext db = probe.Open();
			Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseMediaLink && a.TargetID == staff.Player.ID));
			Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseMediaAdd && a.TargetID == staff.Player.ID));
			Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.CaseMediaDelete && a.TargetID == staff.Player.ID));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyStaffAddReadLinkOrRemoveMediaOfThePlayerOnly(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		string root = TempRoot();
		try
		{
			Staff staff = await SetUpAsync(probe, DiskSettings(root));
			long shotID = Json(await UploadAsync(staff.Admin, staff.Player.ID, "", 0, "screenshot", CaseMediaFileTests.Png(), await staff.Admin.Csrf())).GetProperty("id").GetInt64();

			// the player, about themself, and a browser without a session
			Assert.Contains((await UploadAsync(staff.PlayerBrowser, staff.Player.ID, "", 0, "screenshot", CaseMediaFileTests.Png(), null)).Status, new[] { 400, 403 });
			Assert.Equal(403, (await staff.PlayerBrowser.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);
			Assert.Equal(403, (await staff.PlayerBrowser.Get($"/api/v1/admin/players/{staff.Player.ID}/media/signals")).Status);
			Assert.Contains((await staff.PlayerBrowser.SendJson("POST", $"/api/v1/admin/case-media/{shotID}/link", new { signal_kind = "report", signal_id = staff.ReportID })).Status, new[] { 400, 403 });
			Assert.Contains((await staff.PlayerBrowser.SendJson("DELETE", $"/api/v1/admin/case-media/{shotID}", new { })).Status, new[] { 400, 403 });
			var anonymous = new AdminBrowser(probe);
			Assert.Equal(401, (await anonymous.Get($"/api/v1/admin/case-media/{shotID}/file")).Status);
			Assert.Equal(401, (await anonymous.Get($"/api/v1/admin/players/{staff.Player.ID}/media/signals")).Status);

			await using AppDbContext db = probe.Open();
			CaseMedia kept = await db.CaseMedia.SingleAsync(m => m.ID == shotID);
			Assert.Null(kept.SignalKind);
			Assert.Equal(1, await db.CaseMedia.CountAsync());
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[Fact]
	public void TheSettingsReadTheStoreAndTheCaps()
	{
		static CaseMediaSettings Read(params (string, string?)[] values) =>
			CaseMediaSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build());

		CaseMediaSettings defaults = Read();
		Assert.Equal(CaseMediaSettings.DefaultMaxScreenshotBytes, defaults.MaxScreenshotBytes);
		Assert.Equal(CaseMediaSettings.DefaultMaxVideoBytes, defaults.MaxVideoBytes);
		Assert.True(defaults.SignedLinks);

		string root = TempRoot();
		try
		{
			CaseMediaSettings disk = Read(("CaseMedia:store", "disk"), ("CaseMedia:disk_path", root), ("CaseMedia:max_video_bytes", "1000"), ("CaseMedia:signed_links", "false"));
			Assert.IsType<DiskObjectStore>(disk.Store);
			Assert.Equal(1000, disk.MaxVideoBytes);
			Assert.False(disk.SignedLinks);
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
		Assert.Throws<InvalidOperationException>(() => Read(("CaseMedia:store", "disk")));
		Assert.Throws<InvalidOperationException>(() => Read(("CaseMedia:store", "ftp")));
		Assert.Throws<InvalidOperationException>(() => Read(("CaseMedia:max_screenshot_bytes", "0")));
	}
}
