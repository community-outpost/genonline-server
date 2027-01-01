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

using GenOnlineService.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class PasskeyPagesTests
{
	private static Dictionary<string, string?> Off() => new() { ["Accounts:passkeys:enabled"] = "false" };

	// Pages that never query run without a database: the context is built, and would only connect on a query.
	private sealed class OfflineFactory : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext()
			=> new PostgresAppDbContext(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=offline;Username=offline;Password=offline").Options);
	}

	private static AccountsBrowser Browser(Dictionary<string, string?>? settings = null)
		=> new(null!, settings ?? new(), services => services.AddSingleton<IDbContextFactory<AppDbContext>>(new OfflineFactory()));

	private static Task<PageResponse> PostToken(AccountsBrowser browser, string path, PageResponse page, params (string Key, string Value)[] extra)
	{
		Dictionary<string, string> form = new() { ["__go_consent_token"] = AccountsBrowser.Token(page) };
		foreach ((string key, string value) in extra)
		{
			form[key] = value;
		}
		return browser.Post(path, form);
	}

	[Fact]
	public async Task SignUpWorksWithPasskeysOnAndPasswordOff()
	{
		PageResponse page = await Browser().Get("/users/sign_up");
		Assert.Equal(200, page.Status);
		Assert.Contains("name=\"method\" value=\"passkey\"", page.Body);
		Assert.Contains("name=\"display_name\"", page.Body);
		Assert.DoesNotContain("name=\"password\"", page.Body);
		Assert.DoesNotContain("name=\"email\"", page.Body);
	}

	[Fact]
	public async Task PasswordSignUpKeepsItsPageWhenBothAreOn()
	{
		PageResponse page = await Browser(PasswordPagesTests.Enabled()).Get("/users/sign_up");
		Assert.Equal(200, page.Status);
		Assert.Contains("name=\"password\"", page.Body);
		Assert.DoesNotContain("value=\"passkey\"", page.Body);
	}

	[Fact]
	public async Task ClosingPasswordSignUpClosesSignUp()
	{
		AccountsBrowser browser = Browser(PasswordPagesTests.Enabled(("Accounts:password:allow_sign_up", "false")));
		Assert.Equal(404, (await browser.Get("/users/sign_up")).Status);
		Assert.Equal(404, (await browser.Post("/users/sign_up", new() { ["display_name"] = "Nobody", ["method"] = "passkey" })).Status);
	}

	[Fact]
	public async Task SignUpIsGoneWhenPasswordAndPasskeysAreOff()
	{
		AccountsBrowser browser = Browser(Off());
		Assert.Equal(404, (await browser.Get("/users/sign_up")).Status);
		Assert.Equal(404, (await browser.Post("/users/sign_up", new() { ["display_name"] = "Nobody" })).Status);
	}

	[Fact]
	public async Task PasskeySignUpClosedByItsOwnSetting()
	{
		Dictionary<string, string?> settings = new() { ["Accounts:passkeys:allow_sign_up"] = "false" };
		Assert.Equal(404, (await Browser(settings).Get("/users/sign_up")).Status);

		PageResponse both = await Browser(PasswordPagesTests.Enabled(("Accounts:passkeys:allow_sign_up", "false"))).Get("/users/sign_up");
		Assert.Equal(200, both.Status);
		Assert.DoesNotContain("value=\"passkey\"", both.Body);
	}

	[Fact]
	public async Task SignInPageOffersThePasskeyButton()
	{
		PageResponse page = await Browser().Get("/users/sign_in?ReturnUrl=%2Foauth%2Fauthorize");
		Assert.Equal(200, page.Status);
		Assert.Contains("data-options=\"/users/passkey/options\"", page.Body);
		Assert.Contains("action=\"/users/passkey/sign_in\"", page.Body);
		Assert.Contains("Sign in with a passkey", page.Body);
		Assert.Matches("<script src=\"/portal/passkeys([.][^\"]+)?[.]js\" defer>", page.Body);
	}

	[Fact]
	public async Task SignInPageWithoutPasskeysKeepsItsOldBehaviour()
	{
		Assert.Equal(503, (await Browser(Off()).Get("/users/sign_in")).Status);

		PageResponse password = await Browser(new(PasswordPagesTests.Enabled(("Accounts:passkeys:enabled", "false")))).Get("/users/sign_in");
		Assert.Equal(200, password.Status);
		Assert.DoesNotContain("passkey", password.Body, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task SignInOptionsAreIssuedForThisHost()
	{
		AccountsBrowser browser = Browser();
		PageResponse page = await browser.Get("/users/sign_in");
		PageResponse options = await PostToken(browser, "/users/passkey/options", page);
		Assert.Equal(200, options.Status);
		using JsonDocument json = JsonDocument.Parse(options.Body);
		Assert.False(String.IsNullOrEmpty(json.RootElement.GetProperty("challenge").GetString()));
		Assert.Equal("accounts.test", json.RootElement.GetProperty("rpId").GetString());
		Assert.Equal("required", json.RootElement.GetProperty("userVerification").GetString());
	}

	[Fact]
	public async Task OptionsNeedTheFormTokenAndAnEnabledSetting()
	{
		AccountsBrowser browser = Browser();
		await browser.Get("/users/sign_in");
		Assert.Equal(400, (await browser.Post("/users/passkey/options", new())).Status);

		AccountsBrowser off = Browser(Off());
		Assert.Equal(404, (await off.Post("/users/passkey/options", new())).Status);
		Assert.Equal(404, (await off.Post("/users/passkey/sign_in", new())).Status);
	}

	[Fact]
	public async Task AnUnverifiableCredentialIsRefusedWithTheSignInPage()
	{
		AccountsBrowser browser = Browser();
		PageResponse page = await browser.Get("/users/sign_in?ReturnUrl=%2Foauth%2Fauthorize");
		PageResponse empty = await PostToken(browser, "/users/passkey/sign_in", page, ("ReturnUrl", "/oauth/authorize"));
		Assert.Equal(401, empty.Status);
		Assert.Contains("The passkey could not be verified.", empty.Body);

		PageResponse garbage = await PostToken(browser, "/users/passkey/sign_in", page, ("credential", "{\"id\":\"AAAA\"}"), ("ReturnUrl", "/oauth/authorize"));
		Assert.Equal(401, garbage.Status);
		Assert.False(browser.SignedIn);
	}

	[Fact]
	public async Task RegistrationNeedsASignedInAccount()
	{
		AccountsBrowser browser = Browser();
		PageResponse page = await browser.Get("/users/sign_in");
		Assert.Equal(302, (await browser.Get("/profile/passkeys/new")).Status);
		Assert.Equal(401, (await PostToken(browser, "/profile/passkeys/options", page)).Status);
		Assert.Equal(302, (await PostToken(browser, "/profile/passkeys", page, ("credential", "{}"))).Status);
		Assert.Equal(302, (await PostToken(browser, "/profile/passkeys/remove", page, ("credential_id", "AQID"))).Status);
	}

	[Fact]
	public void ServerDomainIsTheParentOfSplitHosts()
	{
		Assert.Null(Passkeys.ServerDomain(HostSettings.Single));
		Assert.Equal("example.org", Passkeys.ServerDomain(Split("login.example.org", "portal.example.org")));
		Assert.Equal("example.org", Passkeys.ServerDomain(Split("sign.in.example.org", "Portal.Example.org:8443")));
		Assert.Null(Passkeys.ServerDomain(Split("login.test", "portal.test")));
	}

	private static HostSettings Split(string login, string portal)
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["Hosts:api"] = "api." + login.Split('.', 2)[1], ["Hosts:login"] = login, ["Hosts:portal"] = portal
		}).Build();
		return HostSettings.Read(config, "https://" + login + "/");
	}

	[Theory]
	[InlineData(false, 0, 0, false)]
	[InlineData(true, 0, 0, true)]
	[InlineData(false, 1, 0, true)]
	[InlineData(false, 0, 1, true)]
	public void TheLastSignInMethodIsKept(bool password, int identities, int passkeys, bool allowed)
	{
		Assert.Equal(allowed, Passkeys.OtherMethodRemains(password, identities, passkeys));
	}

	private static UserPasskeyInfo Passkey(byte id, string name) => new([id, 2, 3], [9], DateTimeOffset.UtcNow, 0, [], true, false, false, [1], [2]) { Name = name };

	private static async Task<(AccountsBrowser Browser, User User)> PasskeyAccount(ProbeDatabase probe, Dictionary<string, string?>? settings = null)
	{
		var browser = new AccountsBrowser(probe, settings ?? new());
		PageResponse page = await browser.Get("/users/sign_up?ReturnUrl=%2Fprofile");
		PageResponse created = await PostToken(browser, "/users/sign_up", page, ("display_name", "Keyholder"), ("method", "passkey"), ("ReturnUrl", "/profile"),
			("agree_terms", page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal) ? "1" : ""));
		Assert.Equal(302, created.Status);
		Assert.Equal("/profile/passkeys/new?ReturnUrl=%2Fprofile", created.Location);
		Assert.True(browser.SignedIn);

		await using AppDbContext db = probe.Open();
		return (browser, await db.Users.AsNoTracking().SingleAsync(u => u.Username == "Keyholder"));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task PasskeySignUpCreatesAnAccountWithoutPasswordOrAddress(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, User user) = await PasskeyAccount(probe);
		Assert.Null(user.PasswordHash);
		Assert.Null(user.Email);
		Assert.Equal(UserStates.Active, user.State);

		PageResponse register = await browser.Get("/profile/passkeys/new?ReturnUrl=%2Fprofile");
		Assert.Equal(200, register.Status);
		PageResponse options = await PostToken(browser, "/profile/passkeys/options", register);
		Assert.Equal(200, options.Status);
		using JsonDocument json = JsonDocument.Parse(options.Body);
		string handle = json.RootElement.GetProperty("user").GetProperty("id").GetString()!;
		Assert.Equal(user.ID.ToString(), System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(handle)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task PasskeySignUpKeepsTheNameRulesAndTheHoneypot(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AccountsBrowser(probe, new());
		PageResponse page = await browser.Get("/users/sign_up");

		PageResponse reserved = await PostToken(browser, "/users/sign_up", page, ("display_name", "TheAdmin"), ("method", "passkey"), ("agree_terms", "1"));
		Assert.Equal(400, reserved.Status);
		Assert.Contains("This name contains a reserved word.", reserved.Body);

		PageResponse bot = await PostToken(browser, "/users/sign_up", page, ("display_name", "Robot"), ("method", "passkey"), ("website", "http://spam.test"), ("agree_terms", "1"));
		Assert.Equal(400, bot.Status);
		Assert.False(browser.SignedIn);
		await using AppDbContext db = probe.Open();
		Assert.False(await db.Users.AnyAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLastSignInMethodCannotBeRemovedButAnotherPasskeyCan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser browser, User user) = await PasskeyAccount(probe);
		var store = new GoUserStore(new ProbeFactory(probe), new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), ProbeServices.AccountSupport(probe), ProbeServices.UserRows, new GenOnlineService.Names.DisplayNameRepository());
		await store.AddOrUpdatePasskeyAsync(user, Passkey(1, "Laptop"), CancellationToken.None);

		PageResponse account = await browser.Get("/profile");
		Assert.Equal(200, account.Status);
		Assert.Contains("Laptop", account.Body);

		PageResponse refused = await PostToken(browser, "/profile/passkeys/remove", account, ("credential_id", Convert.ToBase64String([1, 2, 3]).TrimEnd('=')));
		Assert.Equal(400, refused.Status);
		Assert.Contains("cannot remove your last way to sign in", refused.Body);
		Assert.Single(await store.GetPasskeysAsync(user, CancellationToken.None));

		await store.AddOrUpdatePasskeyAsync(user, Passkey(2, "Phone"), CancellationToken.None);
		PageResponse removed = await PostToken(browser, "/profile/passkeys/remove", account, ("credential_id", Convert.ToBase64String([1, 2, 3]).TrimEnd('=')));
		Assert.Equal(302, removed.Status);
		Assert.Equal("Phone", Assert.Single(await store.GetPasskeysAsync(user, CancellationToken.None)).Name);
	}
}

// The game client registry is process-wide, as in the other authorize tests.
[Collection(AdminAreaCollection.Name)]
public class PasskeyAuthorizeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAccountWithoutAPasskeyGetsNoGameTokens(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AccountsBrowser browser = await EmailConfirmationTests.Browser(probe, null, null, ("Accounts:password:enabled", "false"));
		PageResponse page = await browser.Get("/users/sign_up");
		Dictionary<string, string> form = new() { ["__go_consent_token"] = AccountsBrowser.Token(page), ["display_name"] = "Keyless", ["method"] = "passkey" };
		if (page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal))
		{
			form["agree_terms"] = "1";
		}
		Assert.Equal(302, (await browser.Post("/users/sign_up", form)).Status);

		PageResponse authorized = await browser.Get("/oauth/authorize" + EmailConfirmationTests.AuthorizeQuery);
		Assert.StartsWith("/profile/passkeys/new?ReturnUrl=", authorized.Location);

		await using (AppDbContext db = probe.Open())
		{
			User user = await db.Users.AsNoTracking().SingleAsync(u => u.Username == "Keyless");
			db.UserPasskeys.Add(new UserPasskey { UserID = user.ID, CredentialId = [1, 2, 3], PublicKey = [9], Name = "key", CreatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}
		Assert.StartsWith("http://127.0.0.1/callback?code=", (await browser.Get("/oauth/authorize" + EmailConfirmationTests.AuthorizeQuery)).Location);
	}
}
