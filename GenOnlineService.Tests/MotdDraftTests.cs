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

using GenOnlineService.Rest;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class MotdDraftTests
{
	private static JsonElement Of(PageResponse page)
	{
		Assert.True(page.Status == 200, page.Status + " " + page.Body);
		return JsonDocument.Parse(page.Body).RootElement;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStagedMessageReachesPlayersOnlyWhenItIsPublished(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.RoleRows.EnsureSeedAsync(db, DateTime.UtcNow);
		}
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}

		Dictionary<string, string> csrf = await admin.Csrf();
		Assert.Equal(404, (await admin.SendJson("POST", "/api/v1/application/settings/motd_draft/publish", new { }, csrf)).Status);
		Of(await admin.SendJson("PUT", "/api/v1/application/settings", new { motd = "Live message" }, csrf));

		JsonElement staged = Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "Next message" }, csrf));
		Assert.Equal("Live message", staged.GetProperty("motd").GetString());
		Assert.True(staged.GetProperty("has_motd_draft").GetBoolean());
		Assert.Equal("Next message", staged.GetProperty("motd_draft").GetString());

		// the live message and an image the draft keeps survive a save of the live message
		JsonElement resaved = Of(await admin.SendJson("PUT", "/api/v1/application/settings", new { motd = "Live message again" }, csrf));
		Assert.Equal("Next message", resaved.GetProperty("motd_draft").GetString());

		JsonElement published = Of(await admin.SendJson("POST", "/api/v1/application/settings/motd_draft/publish", new { }, csrf));
		Assert.Equal("Next message", published.GetProperty("motd").GetString());
		Assert.False(published.TryGetProperty("has_motd_draft", out _));

		Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "Dropped" }, csrf));
		JsonElement discarded = Of(await admin.SendJson("DELETE", "/api/v1/application/settings/motd_draft", new { }, csrf));
		Assert.Equal("Next message", discarded.GetProperty("motd").GetString());
		Assert.False(discarded.TryGetProperty("has_motd_draft", out _));

		Assert.Equal(400, (await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = new string('x', 2001) }, csrf)).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APublishOfADraftThatChangedMeanwhileIsRefusedAndTheDraftImagesFollowTheDraft(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.RoleRows.EnsureSeedAsync(db, DateTime.UtcNow);
		}
		var admin = new AdminBrowser(probe);
		await admin.SignUp("Chief", "chief@example.org");
		await AdminArea.Grant(probe, "chief@example.org", StaffRoles.Admin);
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}
		Dictionary<string, string> csrf = await admin.Csrf();

		MotdImageResponse image;
		await using (AppDbContext db = probe.Open())
		{
			image = (await MotdImages.StoreAsync(db, MotdImageHeaderTests.Png(300, 120), "test")).Image!;
		}
		async Task<bool> Stored()
		{
			await using AppDbContext db = probe.Open();
			return await Database.Upstream.GetSetting(db, MotdImages.KeyOf(image.Id)) != null;
		}

		Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "[img=" + image.Id + "]" }, csrf));
		Assert.True(await Stored());
		Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "No image" }, csrf));
		Assert.False(await Stored());

		await using (AppDbContext db = probe.Open())
		{
			image = (await MotdImages.StoreAsync(db, MotdImageHeaderTests.Png(300, 120), "test")).Image!;
		}
		Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "[img=" + image.Id + "]" }, csrf));
		Of(await admin.SendJson("DELETE", "/api/v1/application/settings/motd_draft", new { }, csrf));
		Assert.False(await Stored());

		Of(await admin.SendJson("PUT", "/api/v1/application/settings/motd_draft", new { motd = "Second" }, csrf));
		Assert.Equal(409, (await admin.SendJson("POST", "/api/v1/application/settings/motd_draft/publish", new { motd_draft = "First" }, csrf)).Status);
		Assert.Equal("Second", Of(await admin.Get("/api/v1/application/settings")).GetProperty("motd_draft").GetString());
		Assert.Equal("Second", Of(await admin.SendJson("POST", "/api/v1/application/settings/motd_draft/publish", new { motd_draft = "Second" }, csrf)).GetProperty("motd").GetString());
	}
}
