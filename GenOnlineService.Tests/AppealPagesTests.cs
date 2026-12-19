using System.Collections;
using System.Globalization;
using System.Net;
using System.Resources;
using System.Text.RegularExpressions;
using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class AppealPagesTextTests
{
	private static Dictionary<string, string> Texts(CultureInfo culture)
	{
		ResourceSet set = AccountsText.Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!;
		return set.Cast<DictionaryEntry>().Where(e => ((string)e.Key).StartsWith("Appeals.", StringComparison.Ordinal)).ToDictionary(e => (string)e.Key, e => (string)e.Value!);
	}

	[Fact]
	public void EveryAppealTextIsInGermanRussianAndArabicWithTheSamePlaceholders()
	{
		Dictionary<string, string> english = Texts(CultureInfo.InvariantCulture);
		Assert.NotEmpty(english);
		foreach (string language in new[] { "de", "ru", "ar" })
		{
			Dictionary<string, string> translated = Texts(CultureInfo.GetCultureInfo(language));
			Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translated.Keys.Order(StringComparer.Ordinal));
			foreach ((string key, string text) in english)
			{
				string[] wanted = Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
				string[] found = Regex.Matches(translated[key], @"\{\d\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
				Assert.True(wanted.SequenceEqual(found), $"{language} {key} has {String.Join(",", found)} for {String.Join(",", wanted)}");
			}
		}
	}

	[Fact]
	public void EveryStatusAndTypeTheServiceSendsHasAText()
	{
		Dictionary<string, string> english = Texts(CultureInfo.InvariantCulture);
		foreach (string status in new[] { AppealStatuses.Open, AppealStatuses.Upheld, AppealStatuses.Lifted, AppealStatuses.Shortened })
		{
			Assert.Contains("Appeals.Outcome." + status, english.Keys);
		}
		foreach (string type in new[] { SanctionTypes.Ban, SanctionTypes.Mute })
		{
			Assert.Contains("Appeals.Type." + type, english.Keys);
			Assert.Contains("Appeals.Card." + type, english.Keys);
		}
	}
}

[Collection(AdminAreaCollection.Name)]
public class AppealPagesProbeTests
{
	private static async Task<PageResponse> Send(AdminBrowser browser, long sanctionID, string text)
	{
		PageResponse page = await browser.Get(AccountsController.AppealsPath);
		Assert.Equal(200, page.Status);
		return await browser.Post(AccountsController.AppealsPath + "/" + sanctionID.ToString(CultureInfo.InvariantCulture),
			new() { ["__go_consent_token"] = AccountsBrowser.Token(page), ["text"] = text });
	}

	private static void AnsweredWith(PageResponse response, string answer)
	{
		Assert.True(response.Status == 302, $"answered {response.Status}: {response.Body}");
		Assert.Equal($"{AccountsController.AppealsPath}?r={answer}", response.Location);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABannedPlayerAppealsOnceFromTheAccountPageAndSeesTheDecision(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var player = new AdminBrowser(probe);
		await player.SignUp("Exile", "exile@example.org");
		User me = (await PasswordPagesTests.UserByEmail(probe, "exile@example.org"))!;

		PageResponse empty = await player.Get(AccountsController.AppealsPath);
		Assert.Equal(200, empty.Status);
		Assert.Contains(AccountsText.Get("Appeals.EmptyTitle"), empty.Body);
		Assert.Contains($"href=\"{AccountsController.AppealsPath}\"", empty.Body);

		long ban, kick, foreign;
		await using (AppDbContext db = probe.Open())
		{
			long moderator = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 4021, StaffRoles.Moderator);
			long other = await LiveControlsRoomProbeTests.AddUser(db, "Bystander", 4022);
			var banned = new Sanction { UserID = me.ID, Type = SanctionTypes.Ban, Reason = "map hack", CreatedByKind = AuditActorKinds.User, CreatedByID = moderator, CreatedAt = DateTime.UtcNow };
			var kicked = new Sanction { UserID = me.ID, Type = SanctionTypes.Kick, Reason = "afk", CreatedByKind = AuditActorKinds.User, CreatedByID = moderator, CreatedAt = DateTime.UtcNow };
			var theirs = new Sanction { UserID = other, Type = SanctionTypes.Ban, Reason = "other", CreatedByKind = AuditActorKinds.User, CreatedByID = moderator, CreatedAt = DateTime.UtcNow };
			db.Sanctions.AddRange(banned, kicked, theirs);
			await db.SaveChangesAsync();
			(ban, kick, foreign) = (banned.ID, kicked.ID, theirs.ID);
		}

		PageResponse listed = await player.Get(AccountsController.AppealsPath);
		Assert.Contains("map hack", listed.Body);
		Assert.Contains(AccountsText.Get("Appeals.Permanent"), listed.Body);
		Assert.Contains($"action=\"{AccountsController.AppealsPath}/{ban}\"", listed.Body);
		Assert.DoesNotContain("afk", listed.Body);

		// a form without the antiforgery token changes nothing
		Assert.Equal(400, (await player.Post($"{AccountsController.AppealsPath}/{ban}", new() { ["text"] = "Please" })).Status);
		PageResponse blank = await Send(player, ban, "   ");
		Assert.Equal(400, blank.Status);
		Assert.Contains(WebUtility.HtmlEncode(AccountsText.Format("Appeals.Error.Text", null, Database.Appeals.MaxTextLength)), blank.Body);
		AnsweredWith(await Send(player, kick, "Please"), "closed");
		AnsweredWith(await Send(player, foreign, "Please"), "closed");

		AnsweredWith(await Send(player, ban, "  It was my brother.  "), "sent");
		AnsweredWith(await Send(player, ban, "Again"), "exists");
		await using (AppDbContext db = probe.Open())
		{
			Appeal appeal = await db.Appeals.AsNoTracking().SingleAsync();
			Assert.Equal((ban, me.ID, "It was my brother."), (appeal.SanctionID, appeal.UserID, appeal.Text));
			await db.Appeals.ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, AppealStatuses.Upheld).SetProperty(a => a.DecisionReason, "the hack was yours").SetProperty(a => a.DecidedAt, DateTime.UtcNow));
		}

		PageResponse decided = await player.Get(AccountsController.AppealsPath);
		Assert.Contains("It was my brother.", decided.Body);
		Assert.Contains(AccountsText.Get("Appeals.Outcome.upheld"), decided.Body);
		Assert.Contains("the hack was yours", decided.Body);
		Assert.DoesNotContain($"action=\"{AccountsController.AppealsPath}/{ban}\"", decided.Body);
	}
}
