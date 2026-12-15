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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace GenOnlineService.Tests;

public class SignUpAbuseTests
{
	private const string VisitorId = "0123456789abcdef0123456789abcdef";

	private sealed class FakeSiteVerify : HttpMessageHandler
	{
		public string Answer { get; set; } = "{\"success\":true}";
		public bool Fail { get; set; }
		public List<string> Posted { get; } = new();

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
		{
			Posted.Add(await request.Content!.ReadAsStringAsync(cancel));
			if (Fail)
			{
				throw new HttpRequestException("down");
			}
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer) };
		}
	}

	private static Dictionary<string, string?> WithCaptcha(params (string Key, string Value)[] extra)
		=> PasswordPagesTests.Enabled(new[] { ("Accounts:captcha:turnstile_site_key", "site-key"), ("Accounts:captcha:turnstile_secret", "secret-key") }.Concat(extra).ToArray());

	private static async Task<PageResponse> Post(AccountsBrowser browser, string name, string email, params (string Key, string Value)[] extra)
	{
		PageResponse page = await browser.Get("/users/sign_up");
		Dictionary<string, string> form = new()
		{
			["__go_consent_token"] = AccountsBrowser.Token(page),
			["display_name"] = name,
			["email"] = email,
			["password"] = "a long enough password"
		};
		if (page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal))
		{
			form["agree_terms"] = "1";
		}
		foreach ((string key, string value) in extra)
		{
			form[key] = value;
		}
		return await browser.Post("/users/sign_up", form);
	}

	private static AccountsSettings Accounts(params (string Key, string Value)[] values)
		=> AccountsSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build());

	private static SignUpCaptcha Captcha(AccountsSettings settings, FakeSiteVerify verify)
	{
		var services = new ServiceCollection();
		services.AddHttpClient(SignUpCaptcha.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => verify);
		return new SignUpCaptcha(settings, services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>());
	}

	[Fact]
	public async Task CaptchaIsOffWithoutBothKeysAndFailsClosedWhenOn()
	{
		var verify = new FakeSiteVerify();
		SignUpCaptcha off = Captcha(Accounts(("Accounts:captcha:turnstile_site_key", "site")), verify);
		Assert.False(off.Enabled);
		Assert.True(await off.Verify(null, null));
		Assert.Empty(verify.Posted);

		SignUpCaptcha on = Captcha(Accounts(("Accounts:captcha:turnstile_site_key", "site"), ("Accounts:captcha:turnstile_secret", "secret")), verify);
		Assert.True(on.Enabled);
		Assert.False(await on.Verify("", "203.0.113.9"));
		Assert.Empty(verify.Posted);
		Assert.True(await on.Verify("tok", "203.0.113.9"));
		Assert.Contains("secret=secret", verify.Posted.Single());
		Assert.Contains("response=tok", verify.Posted.Single());
		Assert.Contains("remoteip=203.0.113.9", verify.Posted.Single());
		verify.Answer = "{\"success\":false}";
		Assert.False(await on.Verify("tok", null));
		verify.Answer = "not json";
		Assert.False(await on.Verify("tok", null));
		verify.Fail = true;
		Assert.False(await on.Verify("tok", null));
	}

	[Fact]
	public void TheLimiterCountsPerAddressAndCanBeOff()
	{
		using var limiter = new SignUpLimiter(Accounts(("Accounts:password:sign_up_per_address_per_hour", "2")));
		Assert.True(limiter.TryAcquire("203.0.113.1"));
		Assert.True(limiter.TryAcquire("203.0.113.1"));
		Assert.False(limiter.TryAcquire("203.0.113.1"));
		Assert.True(limiter.TryAcquire("203.0.113.2"));
		Assert.True(limiter.TryAcquire(null));

		using var off = new SignUpLimiter(Accounts(("Accounts:password:sign_up_per_address_per_hour", "0")));
		for (int i = 0; i < 20; i++)
		{
			Assert.True(off.TryAcquire("203.0.113.1"));
		}
	}

	[Fact]
	public void VisitorIdsAreCheckedAtTheBoundary()
	{
		Assert.Equal(VisitorId, BrowserFingerprints.Clean(VisitorId));
		Assert.Equal(VisitorId, BrowserFingerprints.Clean(VisitorId.ToUpperInvariant()));
		Assert.Null(BrowserFingerprints.Clean(null));
		Assert.Null(BrowserFingerprints.Clean(""));
		Assert.Null(BrowserFingerprints.Clean("abc"));
		Assert.Null(BrowserFingerprints.Clean(new string('a', 65)));
		Assert.Null(BrowserFingerprints.Clean("0123456789abcdef0123456789abcdeg"));
		Assert.Null(BrowserFingerprints.Clean(VisitorId + "'; --"));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task NoCaptchaWidgetOrCheckWithoutKeys(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AccountsBrowser(probe, PasswordPagesTests.Enabled());
		PageResponse page = await browser.Get("/users/sign_up");
		Assert.DoesNotContain("cf-turnstile", page.Body);
		Assert.DoesNotContain("challenges.cloudflare.com", page.Headers!.ContentSecurityPolicy.ToString());
		Assert.Contains("name=\"fp_visitor_id\"", page.Body);
		// the asset route carries a content hash once the build manifest exists
		Assert.Matches(@"<script src=""/portal/fp\.umd\.min(\.\w+)?\.js""", page.Body);
		Assert.Matches(@"<script src=""/portal/browser-fingerprint(\.\w+)?\.js""", page.Body);
		Assert.Equal(302, (await Post(browser, "Plain", "plain@example.org")).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TurnstileMustPassBeforeAnAccountIsCreated(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var verify = new FakeSiteVerify();
		var browser = new AccountsBrowser(probe, WithCaptcha(), services => services.AddHttpClient(SignUpCaptcha.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => verify)) { Ip = IPAddress.Parse("203.0.113.9") };

		PageResponse page = await browser.Get("/users/sign_up");
		Assert.Contains("data-sitekey=\"site-key\"", page.Body);
		Assert.Contains("challenges.cloudflare.com", page.Headers!.ContentSecurityPolicy.ToString());

		PageResponse missing = await Post(browser, "NoToken", "notoken@example.org");
		Assert.Equal(400, missing.Status);
		Assert.Contains("The check that you are not a robot failed.", missing.Body);
		Assert.Empty(verify.Posted);

		verify.Answer = "{\"success\":false}";
		Assert.Equal(400, (await Post(browser, "Refused", "refused@example.org", ("cf-turnstile-response", "bad"))).Status);

		verify.Fail = true;
		Assert.Equal(400, (await Post(browser, "Down", "down@example.org", ("cf-turnstile-response", "any"))).Status);
		Assert.Null(await PasswordPagesTests.UserByEmail(probe, "down@example.org"));

		verify.Fail = false;
		verify.Answer = "{\"success\":true}";
		Assert.Equal(302, (await Post(browser, "Human", "human@example.org", ("cf-turnstile-response", "good"))).Status);
		string sent = verify.Posted.Last();
		Assert.Contains("secret=secret-key", sent);
		Assert.Contains("response=good", sent);
		Assert.Contains("remoteip=203.0.113.9", sent);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APasskeySignUpNeedsTheCaptchaToo(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var verify = new FakeSiteVerify();
		// passkey sign-up opens only with passwords off
		Dictionary<string, string?> passkeysOnly = new() { ["Accounts:captcha:turnstile_site_key"] = "site-key", ["Accounts:captcha:turnstile_secret"] = "secret-key" };
		var browser = new AccountsBrowser(probe, passkeysOnly, services => services.AddHttpClient(SignUpCaptcha.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => verify)) { Ip = IPAddress.Parse("203.0.113.10") };

		PageResponse missing = await Post(browser, "KeyBot", "unused@example.org", ("method", "passkey"));
		Assert.Equal(400, missing.Status);
		Assert.Contains("The check that you are not a robot failed.", missing.Body);
		await using (AppDbContext db = probe.Open())
		{
			Assert.False(await db.Users.AnyAsync(u => u.Username == "KeyBot"));
		}

		verify.Answer = "{\"success\":true}";
		PageResponse human = await Post(browser, "KeyHuman", "unused@example.org", ("method", "passkey"), ("cf-turnstile-response", "good"), ("fp_visitor_id", VisitorId));
		Assert.Equal(302, human.Status);
		await using (AppDbContext db = probe.Open())
		{
			User user = await db.Users.AsNoTracking().SingleAsync(u => u.Username == "KeyHuman");
			Assert.True(await db.Devices.AnyAsync(d => d.UserID == user.ID && d.Kind == DeviceKinds.BrowserFingerprint));
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task SignUpAttemptsAreLimitedPerAddress(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AccountsBrowser(probe, PasswordPagesTests.Enabled(("Accounts:password:sign_up_per_address_per_hour", "2"))) { Ip = IPAddress.Parse("203.0.113.1") };
		Assert.Equal(302, (await Post(browser, "One", "one@example.org")).Status);
		Assert.Equal(400, (await Post(browser, "One", "one@example.org")).Status);
		PageResponse limited = await Post(browser, "Three", "three@example.org");
		Assert.Equal(429, limited.Status);
		Assert.Contains("Too many sign-up attempts", limited.Body);
		Assert.Null(await PasswordPagesTests.UserByEmail(probe, "three@example.org"));

		AccountsBrowser other = browser.Fork();
		other.Ip = IPAddress.Parse("203.0.113.2");
		Assert.Equal(302, (await Post(other, "Four", "four@example.org")).Status);
	}

	private static async Task<List<Device>> BrowserDevices(ProbeDatabase probe, string email)
	{
		User user = (await PasswordPagesTests.UserByEmail(probe, email))!;
		await using AppDbContext db = probe.Open();
		return await db.Devices.AsNoTracking().Where(d => d.UserID == user.ID && d.Kind == DeviceKinds.BrowserFingerprint).ToListAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheVisitorIdIsKeptAsABrowserFingerprintDevice(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AccountsBrowser(probe, PasswordPagesTests.Enabled());
		Assert.Equal(302, (await Post(browser, "Seen", "seen@example.org", ("fp_visitor_id", VisitorId))).Status);

		Device created = Assert.Single(await BrowserDevices(probe, "seen@example.org"));
		Assert.Equal(DeviceHasher.HashRaw(VisitorId), created.ValueHmac);
		Assert.Equal(VisitorId.ToUpperInvariant(), created.ValueRaw);

		Assert.Equal(302, (await PasswordPagesTests.SignIn(new AccountsBrowser(probe, PasswordPagesTests.Enabled()), "seen@example.org", "a long enough password")).Status);
		Assert.Single(await BrowserDevices(probe, "seen@example.org"));

		var again = new AccountsBrowser(probe, PasswordPagesTests.Enabled());
		PageResponse page = await again.Get("/users/sign_in");
		Assert.Equal(302, (await again.Post("/users/sign_in", new()
		{
			["__go_consent_token"] = AccountsBrowser.Token(page),
			["email"] = "seen@example.org",
			["password"] = "a long enough password",
			["fp_visitor_id"] = "ABCDEF0123456789ABCDEF0123456789"
		})).Status);
		Assert.Equal(2, (await BrowserDevices(probe, "seen@example.org")).Count);

		Assert.Equal(302, (await Post(new AccountsBrowser(probe, PasswordPagesTests.Enabled()), "Junk", "junk@example.org", ("fp_visitor_id", "not a visitor id"))).Status);
		Assert.Empty(await BrowserDevices(probe, "junk@example.org"));
	}

	[Fact]
	public void TheFormFieldWinsOverTheLoadersCookieAndBothAreChecked()
	{
		var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
		context.Request.Headers.Cookie = $"{BrowserFingerprints.Cookie}=ABCDEF0123456789ABCDEF0123456789";
		Assert.Equal(VisitorId, BrowserFingerprints.FromRequest(context.Request, VisitorId));
		Assert.Equal("abcdef0123456789abcdef0123456789", BrowserFingerprints.FromRequest(context.Request, null));
		Assert.Equal("abcdef0123456789abcdef0123456789", BrowserFingerprints.FromRequest(context.Request, "not a visitor id"));

		var junk = new Microsoft.AspNetCore.Http.DefaultHttpContext();
		junk.Request.Headers.Cookie = $"{BrowserFingerprints.Cookie}=x'%3B--";
		Assert.Null(BrowserFingerprints.FromRequest(junk.Request, null));
		Assert.Null(BrowserFingerprints.FromRequest(new Microsoft.AspNetCore.Http.DefaultHttpContext().Request, null));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSignInPageLoadsTheFingerprintScriptsEvenWithoutAPasswordForm(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		// passkeys only: the page has no password form, yet the loader must run for the passkey and provider buttons
		PageResponse page = await new AccountsBrowser(probe, new Dictionary<string, string?>()).Get("/users/sign_in");
		Assert.Equal(200, page.Status);
		Assert.DoesNotContain("name=\"fp_visitor_id\"", page.Body);
		Assert.Matches(@"<script src=""/portal/browser-fingerprint(\.\w+)?\.js""", page.Body);

		PageResponse withPassword = await new AccountsBrowser(probe, PasswordPagesTests.Enabled()).Get("/users/sign_in");
		Assert.Contains("name=\"fp_visitor_id\"", withPassword.Body);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(withPassword.Body, @"browser-fingerprint(\.\w+)?\.js"));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ASignInWithoutTheFieldTakesTheLoadersCookie(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Assert.Equal(302, (await Post(new AccountsBrowser(probe, PasswordPagesTests.Enabled()), "Cookie", "cookie@example.org")).Status);
		Assert.Empty(await BrowserDevices(probe, "cookie@example.org"));

		var browser = new AccountsBrowser(probe, PasswordPagesTests.Enabled());
		browser.SetCookie(BrowserFingerprints.Cookie, VisitorId);
		Assert.Equal(302, (await PasswordPagesTests.SignIn(browser, "cookie@example.org", "a long enough password")).Status);
		Assert.Equal(DeviceHasher.HashRaw(VisitorId), Assert.Single(await BrowserDevices(probe, "cookie@example.org")).ValueHmac);
	}
}
