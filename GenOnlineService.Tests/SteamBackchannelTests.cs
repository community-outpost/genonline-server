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

using AspNet.Security.OpenId.Steam;
using GenOnlineService.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GenOnlineService.Tests;

public class SteamBackchannelTests
{
	private sealed class Recorder : HttpMessageHandler
	{
		public HttpRequestMessage? Request;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Request = request;
			return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
		}
	}

	private static UpstreamProviderSettings Steam(params (string Key, string Value)[] values)
	{
		IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(
			values.Select(v => new KeyValuePair<string, string?>("Accounts:providers:steam:" + v.Key, v.Value))
				.Append(new KeyValuePair<string, string?>("Accounts:providers:steam:enabled", "true"))).Build();
		return AccountsSettings.Read(config).Providers.Single();
	}

	private static async Task<HttpRequestMessage> SendToFakeSteam(UpstreamProviderSettings steam)
	{
		Recorder fakeSteam = new();
		using HttpClient client = new(new AccountsSetup.SteamClientHeaderHandler(fakeSteam, steam.Headers));
		using HttpRequestMessage request = new(HttpMethod.Post, "https://steamcommunity.com/openid/login");
		request.Headers.TryAddWithoutValidation("Client", "Other");
		await client.SendAsync(request);
		return fakeSteam.Request!;
	}

	[Fact]
	public async Task EverySteamRequestCarriesTheConfiguredHeaders()
	{
		HttpRequestMessage request = await SendToFakeSteam(Steam(("headers:Client", "GeneralsOnline")));

		Assert.Equal(["GeneralsOnline"], request.Headers.GetValues("Client"));
	}

	[Fact]
	public async Task WithoutHeadersARequestGoesOutUnchanged()
	{
		HttpRequestMessage request = await SendToFakeSteam(Steam());

		Assert.Equal(["Other"], request.Headers.GetValues("Client"));
	}

	[Theory]
	[InlineData("headers:Bad Name", "x")]
	[InlineData("headers:Client", "line\r\nbreak")]
	public void AnInvalidHeaderIsRefusedAtStartup(string key, string value)
	{
		Assert.Throws<InvalidOperationException>(() => Steam((key, value)));
	}

	[Fact]
	public void OnlyASteamProviderTakesHeaders()
	{
		IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["Accounts:providers:discord:enabled"] = "true",
			["Accounts:providers:discord:client_id"] = "id",
			["Accounts:providers:discord:client_secret"] = "secret",
			["Accounts:providers:discord:headers:Client"] = "GeneralsOnline"
		}).Build();

		Assert.Throws<InvalidOperationException>(() => AccountsSettings.Read(config));
	}

	[Fact]
	public void TheSteamProviderSendsThroughTheClientHeader()
	{
		ServiceCollection services = new();
		services.AddLogging();
		AccountsSetup.AddSteamProviders(services.AddAuthentication(), [new UpstreamProviderSettings { Name = "steam", Kind = ProviderKind.Steam, DisplayName = "Steam" }]);
		using ServiceProvider provider = services.BuildServiceProvider();

		SteamAuthenticationOptions options = provider.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("steam");

		Assert.IsType<AccountsSetup.SteamClientHeaderHandler>(options.BackchannelHttpHandler);
	}

	// a reply without its correlation cookie used to surface as an unhandled 500
	[Fact]
	public async Task ARefusedSteamReplyEndsOnTheCallbackFailurePage()
	{
		ServiceCollection services = new();
		services.AddLogging();
		UpstreamProviderSettings steam = new() { Name = "steam", Kind = ProviderKind.Steam, DisplayName = "Steam" };
		AccountsSetup.AddSteamProviders(services.AddAuthentication(), [steam]);
		using ServiceProvider provider = services.BuildServiceProvider();
		SteamAuthenticationOptions options = provider.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("steam");

		Microsoft.AspNetCore.Http.DefaultHttpContext http = new() { RequestServices = provider };
		RemoteFailureContext context = new(http, new AuthenticationScheme("steam", "Steam", typeof(SteamAuthenticationHandler)), options,
			new AuthenticationFailureException("The anti-forgery token was invalid."));
		await options.Events.RemoteFailure(context);

		Assert.True(context.Result?.Handled);
		Assert.Equal(302, http.Response.StatusCode);
		Assert.Equal("/users/auth/steam/callback", http.Response.Headers.Location.ToString());
	}
}
