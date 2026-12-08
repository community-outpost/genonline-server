using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class ImportedNameConfirmationTests
{
	[ProbeTheory]
	[InlineData("keep")]
	[InlineData("rename")]
	[InlineData("staff-reset")]
	public async Task WelcomeHandlesImportedNamesBeforeAgreements(string action)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create("postgres");
		if (probe == null) return;
		var (browser, user) = await AgreementGateTests.SignedUp(probe, "ImportedName", AgreementsTests.Configured());
		var staffReset = action == "staff-reset";
		const string placeholder = "Player123456";
		await using (AppDbContext db = probe.Open())
		{
			var account = await db.Users.AsTracking().SingleAsync(u => u.ID == user.ID);
			account.NameRequiredAt = staffReset ? DateTime.UtcNow : DisplayNames.ImportedNameConfirmation;
			if (staffReset)
				account.Username = placeholder;
			await db.SaveChangesAsync();
		}

		const string path = "/users/sign_up/welcome";
		var page = await browser.Get(path);
		Assert.Equal(200, page.Status);
		if (staffReset)
			Assert.DoesNotContain("keep_imported_name", page.Body);
		else
			Assert.Contains(DisplayNames.Format(user.Username, user.NameTag), page.Body);

		var posted = await browser.Post(path, new()
		{
			["__go_consent_token"] = AccountsBrowser.Token(page),
			["keep_imported_name"] = action == "rename" ? "false" : "true",
			["display_name"] = action == "rename" ? "ChosenName" : "",
			["ReturnUrl"] = "/users/account"
		});
		await using AppDbContext check = probe.Open();
		var persisted = await check.Users.SingleAsync(u => u.ID == user.ID);
		if (staffReset)
		{
			Assert.Equal(400, posted.Status);
			Assert.Equal(placeholder, persisted.Username);
			Assert.NotNull(persisted.NameRequiredAt);
			return;
		}

		Assert.Equal(302, posted.Status);
		Assert.StartsWith("/users/agreements", posted.Location);
		Assert.Null(persisted.NameRequiredAt);
		Assert.Equal(action == "rename" ? "ChosenName" : user.Username, persisted.Username);
		if (action == "keep")
			Assert.Equal(user.NameTag, persisted.NameTag);
		Assert.Equal(302, (await browser.Get(path)).Status);
	}
}
