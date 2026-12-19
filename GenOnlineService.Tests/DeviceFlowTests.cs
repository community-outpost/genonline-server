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
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using OidcPermissions = OpenIddict.Abstractions.OpenIddictConstants.Permissions;

namespace GenOnlineService.Tests;

// RFC 8628 for the game: a code on the screen, the approval on a phone
[Collection(AdminAreaCollection.Name)]
public class DeviceFlowTests
{
	private const string Scope = "openid profile offline_access game";

	private static readonly (string Key, string Value)[] s_clients =
	{
		("Accounts:clients:0:client_id", "genonline_zerohour"),
		("Accounts:clients:0:display_name", "Generals Online (Zero Hour)"),
		("Accounts:clients:0:kind", "game"),
		("Accounts:clients:0:game", "zerohour"),
		("Accounts:clients:0:redirect_uris:0", "http://127.0.0.1/callback"),
		("Accounts:clients:1:client_id", "genonline_launcher"),
		("Accounts:clients:1:display_name", "Generals Online Launcher"),
		("Accounts:clients:1:kind", "launcher"),
		("Accounts:clients:1:game", "none"),
		("Accounts:clients:1:redirect_uris:0", "http://127.0.0.1/callback")
	};

	internal sealed class ManualClock : TimeProvider
	{
		private DateTimeOffset m_now = DateTimeOffset.UtcNow;

		public override DateTimeOffset GetUtcNow() => m_now;

		public void Advance(TimeSpan by) => m_now += by;
	}

	private static async Task<(AdminBrowser Browser, ManualClock Clock)> PlayerAsync(ProbeDatabase probe, string name)
	{
		var clock = new ManualClock();
		var browser = new AdminBrowser(probe, services => services.AddSingleton<TimeProvider>(clock).AddSingleton(new PermissionTickets(null, null, "test")), s_clients);
		await browser.SeedClients();
		await browser.SignUp(name, name.ToLowerInvariant() + "@example.org");
		return (browser, clock);
	}

	private static async Task<JsonElement> Authorize(AdminBrowser browser, string clientID = "genonline_zerohour")
	{
		PageResponse issued = await browser.Post(DeviceFlow.AuthorizationPath, new() { ["client_id"] = clientID, ["scope"] = Scope });
		Assert.True(issued.Status == 200, issued.Body);
		return JsonDocument.Parse(issued.Body).RootElement.Clone();
	}

	private static Task<PageResponse> Poll(AdminBrowser browser, string deviceCode, string clientID = "genonline_zerohour")
		=> browser.Post("/oauth/token", new() { ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = deviceCode, ["client_id"] = clientID });

	private static string Error(PageResponse response, int status = 400)
	{
		Assert.Equal(status, response.Status);
		return JsonDocument.Parse(response.Body).RootElement.GetProperty("error").GetString()!;
	}

	private static async Task<PageResponse> Decide(AdminBrowser browser, string typedCode, string decision)
	{
		PageResponse page = await browser.Get(DeviceFlow.VerificationPath + "?user_code=" + Uri.EscapeDataString(typedCode));
		Assert.True(page.Status == 200, page.Body);
		Assert.Contains("Generals Online (Zero Hour)", page.Body);
		string shown = Regex.Match(page.Body, "name=\"user_code\" value=\"([^\"]+)\"").Groups[1].Value;
		return await browser.Post(DeviceFlow.VerificationPath, new()
		{
			["__go_consent_token"] = AccountsBrowser.Token(page), ["user_code"] = shown, ["decision"] = decision
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task DiscoveryAdvertisesTheDeviceEndpoint(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AdminBrowser(probe, s_clients);

		JsonElement discovery = JsonDocument.Parse((await browser.Get("/.well-known/openid-configuration")).Body).RootElement;
		Assert.EndsWith(DeviceFlow.AuthorizationPath, discovery.GetProperty("device_authorization_endpoint").GetString());
		Assert.Contains("urn:ietf:params:oauth:grant-type:device_code", discovery.GetProperty("grant_types_supported").EnumerateArray().Select(g => g.GetString()));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnApprovedCodeGivesTheTokensOfTheBrowserSignIn(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser browser, ManualClock clock) = await PlayerAsync(probe, "Phone");

		JsonElement issued = await Authorize(browser);
		string userCode = issued.GetProperty("user_code").GetString()!;
		string deviceCode = issued.GetProperty("device_code").GetString()!;
		Assert.Matches("^[BCDFGHJKLMNPQRSTVWXZ]{4}-[BCDFGHJKLMNPQRSTVWXZ]{4}$", userCode);
		Assert.Equal("http://accounts.test/device", issued.GetProperty("verification_uri").GetString());
		Assert.Equal("http://accounts.test/device?user_code=" + userCode, issued.GetProperty("verification_uri_complete").GetString());
		Assert.InRange(issued.GetProperty("expires_in").GetInt32(), 590, 600);
		Assert.Equal(5, issued.GetProperty("interval").GetInt32());

		Assert.Equal("authorization_pending", Error(await Poll(browser, deviceCode)));
		// too soon: slow_down, and the client adds five seconds
		Assert.Equal("slow_down", Error(await Poll(browser, deviceCode)));
		clock.Advance(TimeSpan.FromSeconds(10));
		Assert.Equal("authorization_pending", Error(await Poll(browser, deviceCode)));

		// typed by hand: lower case, without the dash
		PageResponse approved = await Decide(browser, userCode.Replace("-", "").ToLowerInvariant(), "allow");
		Assert.Equal(302, approved.Status);
		Assert.EndsWith(AccountsController.DeviceApprovedPath, approved.Location);
		Assert.Equal(200, (await browser.Get(approved.Location!)).Status);

		clock.Advance(TimeSpan.FromSeconds(10));
		PageResponse tokens = await Poll(browser, deviceCode);
		Assert.True(tokens.Status == 200, tokens.Body);
		JsonElement body = JsonDocument.Parse(tokens.Body).RootElement;
		Assert.Equal(new[] { "game", "offline_access", "openid", "profile" }, body.GetProperty("scope").GetString()!.Split(' ').Order());
		Assert.True(body.TryGetProperty("id_token", out _));
		string access = body.GetProperty("access_token").GetString()!;
		string refresh = body.GetProperty("refresh_token").GetString()!;
		Assert.Equal(200, (await browser.Get("/api/v1/me", new Dictionary<string, string> { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" })).Status);

		// the refresh token works like one from the browser sign-in
		PageResponse refreshed = await browser.Post("/oauth/token", new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = "genonline_zerohour" });
		Assert.True(refreshed.Status == 200, refreshed.Body);

		// signing out ends the device's sign-in, which only works when the sign-in names the player
		string renewed = JsonDocument.Parse(refreshed.Body).RootElement.GetProperty("refresh_token").GetString()!;
		Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, new Dictionary<string, string> { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" })).Status);
		Assert.Equal("invalid_grant", Error(await browser.Post("/oauth/token", new() { ["grant_type"] = "refresh_token", ["refresh_token"] = renewed, ["client_id"] = "genonline_zerohour" })));

		// a device code is spent once
		clock.Advance(TimeSpan.FromSeconds(10));
		Assert.Equal("invalid_grant", Error(await Poll(browser, deviceCode)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADeniedCodeAnswersAccessDenied(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser browser, ManualClock clock) = await PlayerAsync(probe, "Denier");

		JsonElement issued = await Authorize(browser);
		PageResponse denied = await Decide(browser, issued.GetProperty("user_code").GetString()!, "deny");
		Assert.Equal(302, denied.Status);
		Assert.EndsWith(AccountsController.DeviceDeniedPath, denied.Location);

		clock.Advance(TimeSpan.FromSeconds(10));
		Assert.Equal("access_denied", Error(await Poll(browser, issued.GetProperty("device_code").GetString()!)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnExpiredCodeAnswersExpiredToken(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser browser, ManualClock clock) = await PlayerAsync(probe, "Sleeper");

		JsonElement issued = await Authorize(browser);
		clock.Advance(DeviceFlow.Lifetime + TimeSpan.FromMinutes(1));

		Assert.Equal("expired_token", Error(await Poll(browser, issued.GetProperty("device_code").GetString()!)));
		// and the page no longer takes its user code
		PageResponse page = await browser.Get(DeviceFlow.VerificationPath + "?user_code=" + Uri.EscapeDataString(issued.GetProperty("user_code").GetString()!));
		Assert.Equal(400, page.Status);
		Assert.DoesNotContain("name=\"decision\"", page.Body);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyTheGameClientsMayUseIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser browser, _) = await PlayerAsync(probe, "Launcher");

		PageResponse refused = await browser.Post(DeviceFlow.AuthorizationPath, new() { ["client_id"] = "genonline_launcher", ["scope"] = Scope });
		Assert.Equal("unauthorized_client", Error(refused));
		PageResponse unknown = await browser.Post(DeviceFlow.AuthorizationPath, new() { ["client_id"] = "nobody_here", ["scope"] = Scope });
		Assert.Equal("invalid_client", Error(unknown, 401));

		// a zerohour device code is no use to another client either
		JsonElement issued = await Authorize(browser);
		Assert.NotEqual(200, (await Poll(browser, issued.GetProperty("device_code").GetString()!, "genonline_launcher")).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePageAsksForSignInAndTakesATypedCode(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser browser, _) = await PlayerAsync(probe, "Typist");

		PageResponse form = await browser.Get(DeviceFlow.VerificationPath);
		Assert.Equal(200, form.Status);
		Assert.Contains("method=\"get\" action=\"/device\"", form.Body);

		PageResponse wrong = await browser.Get(DeviceFlow.VerificationPath + "?user_code=BCDF-GHJK");
		Assert.Equal(400, wrong.Status);
		Assert.Contains("not valid", wrong.Body);

		var stranger = new AdminBrowser(probe, s_clients);
		PageResponse signIn = await stranger.Get(DeviceFlow.VerificationPath + "?user_code=BCDF-GHJK");
		Assert.Equal(302, signIn.Status);
		Assert.Contains("/users/sign_in?ReturnUrl=%2Fdevice%3Fuser_code%3DBCDF-GHJK", signIn.Location);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StartupGrantsItToRegisteredGameClients(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var browser = new AdminBrowser(probe, s_clients);
		await browser.SeedClients();

		async Task<List<string>> PermissionsOf(string clientID)
		{
			using IServiceScope scope = browser.Services.CreateScope();
			var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
			return (await manager.GetPermissionsAsync((await manager.FindByClientIdAsync(clientID))!)).ToList();
		}

		using (IServiceScope scope = browser.Services.CreateScope())
		{
			var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
			object application = (await manager.FindByClientIdAsync("genonline_zerohour"))!;
			var descriptor = new OpenIddictApplicationDescriptor();
			await manager.PopulateAsync(descriptor, application);
			descriptor.Permissions.ExceptWith(DeviceFlow.Permissions);
			await manager.UpdateAsync(application, descriptor);
		}
		Assert.DoesNotContain(OidcPermissions.GrantTypes.DeviceCode, await PermissionsOf("genonline_zerohour"));

		await browser.SeedClients();
		await browser.SeedClients();
		List<string> permissions = await PermissionsOf("genonline_zerohour");
		Assert.Contains(OidcPermissions.GrantTypes.DeviceCode, permissions);
		Assert.Contains(OidcPermissions.Endpoints.DeviceAuthorization, permissions);
		Assert.Equal(permissions.Count, permissions.Distinct().Count());
		Assert.DoesNotContain(OidcPermissions.GrantTypes.DeviceCode, await PermissionsOf("genonline_launcher"));
	}

	[Fact]
	public void TheDevicePageIsTranslated()
	{
		List<string> keys = AccountsText.Resources.GetResourceSet(AccountsText.English, true, true)!.Cast<System.Collections.DictionaryEntry>()
			.Select(e => (string)e.Key).Where(k => k.StartsWith("Device.", StringComparison.Ordinal) && k != "Device.Code").ToList();
		Assert.NotEmpty(keys);
		foreach (System.Globalization.CultureInfo culture in AccountsText.Supported.Where(c => c.Name != AccountsText.English.Name))
		{
			foreach (string key in keys)
			{
				Assert.True(AccountsText.Get(key, culture) != AccountsText.Get(key, AccountsText.English), $"{key} has no {culture.Name} text");
			}
			Assert.Contains("{0}", AccountsText.Get("Device.Asks", culture));
		}
	}

	[Fact]
	public void TypedCodesAreNormalised()
	{
		Assert.Equal("BCDF-GHJK", DeviceFlow.Normalize("bcdfghjk"));
		Assert.Equal("BCDF-GHJK", DeviceFlow.Normalize(" bcdf ghjk "));
		Assert.Equal("BCDF-GHJK", DeviceFlow.Normalize("BCDF-GHJK"));
		Assert.Equal("short", DeviceFlow.Normalize("short"));
		Assert.Null(DeviceFlow.Normalize(null));
	}
}
