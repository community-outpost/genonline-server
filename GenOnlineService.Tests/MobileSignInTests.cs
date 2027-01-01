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

using GenOnlineService.Failover;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// The Android app signs in as the chat client, then sends the same browser through a second sign-in for its game
[Collection(AdminAreaCollection.Name)]
public sealed class MobileSignInTests : IAsyncLifetime
{
	private const string Mobile = "genonline_mobile";

	private static readonly FieldInfo s_hub = typeof(RealtimeOut).GetField("s_hub", BindingFlags.NonPublic | BindingFlags.Static)!;

	private static readonly (string Key, string Value)[] s_clients = new[]
		{
			(ID: "genonline_zerohour", Kind: "game", Game: "zerohour"),
			(ID: "genonline_generals", Kind: "game", Game: "generals"),
			(ID: "genonline_launcher", Kind: "launcher", Game: "none"),
			(ID: "genonline_chat", Kind: "chat", Game: "none"),
			(ID: Mobile, Kind: "game", Game: "zerohour")
		}
		.SelectMany((c, i) => new[]
		{
			($"Accounts:clients:{i}:client_id", c.ID),
			($"Accounts:clients:{i}:display_name", c.ID),
			($"Accounts:clients:{i}:kind", c.Kind),
			($"Accounts:clients:{i}:game", c.Game),
			($"Accounts:clients:{i}:redirect_uris:0", "http://127.0.0.1/callback")
		}).ToArray();

	private readonly IServiceProvider m_previousServices = ServiceLocator.Services;
	private readonly object? m_previousHub = s_hub.GetValue(null);
	private readonly LobbyManager m_previousLobbies = SessionRegistry.Shared.Lobbies;
	private readonly LobbyManager m_previousQueueLobbies = ProbeServices.Queue.Lobbies;
	private readonly IConfiguration? m_previousConfig = Program.g_Config;
	private long m_userID;

	// A release build reads the TURN settings when a session ends
	public Task InitializeAsync()
	{
		Program.g_Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["TURN:key"] = "test", ["TURN:token"] = "test"
		}).Build();
		return Task.CompletedTask;
	}

	// The session registry is shared by the process, and the next probe database gives out the same user ids
	public async Task DisposeAsync()
	{
		if (m_userID != 0)
		{
			await SessionRegistry.Shared.DisconnectUser(m_userID, CloseCodes.AuthRevoked, false);
		}
		ServiceLocator.Services = m_previousServices;
		SessionRegistry.Shared.Lobbies = m_previousLobbies;
		ProbeServices.Queue.Lobbies = m_previousQueueLobbies;
		s_hub.SetValue(null, m_previousHub);
		Program.g_Config = m_previousConfig;
	}

	// The service as it runs: its own permission check, session registry and lobby manager
	private async Task<(AdminBrowser Browser, User User)> PlayerAsync(ProbeDatabase probe, string? role = null, (string Key, string Value)[]? settings = null)
	{
		var browser = new AdminBrowser(probe, services =>
		{
			services.Remove(services.Single(s => s.ServiceType == typeof(IAuthorizationHandler) && s.ImplementationType?.Name == "ProbeRolesHandler"));
			services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
			services.AddSignalR();
			services.AddSingleton(new PermissionTickets(null, null, "test"));
			services.AddSingleton(sp => new LobbyManager(ProbeServices.NoRecords, sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), new LobbyMembershipConnections(SessionRegistry.Shared), null!, NullLogger<LobbyManager>.Instance, SessionRegistry.Shared, ProbeServices.Queue, null!, ProbeServices.Ratings, new RealtimeLobbyClients(SessionRegistry.Shared)));
		}, [.. s_clients, .. settings ?? []]);
		ServiceLocator.Services = browser.Services;
		SessionRegistry.Shared.Lobbies = browser.Services.GetRequiredService<LobbyManager>();
		ProbeServices.Queue.Lobbies = SessionRegistry.Shared.Lobbies;
		RealtimeOut.Initialize(browser.Services.GetRequiredService<IHubContext<RealtimeHub, IRealtimeClient>>());
		await browser.SeedClients();
		await browser.SignUp("Ranger", "ranger@example.org");
		User user = role == null ? (await PasswordPagesTests.UserByEmail(probe, "ranger@example.org"))! : await AdminArea.Grant(probe, "ranger@example.org", role);
		m_userID = user.ID;
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		await browser.Services.GetRequiredService<AccessControl>().Reload(db);
		return (browser, user);
	}

	private static GameSessions Registrations(AdminBrowser browser) => browser.Services.GetRequiredService<GameSessions>();

	private static Dictionary<string, string> Bearer(string access) => new() { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" };

	private static Task<PageResponse> Renew(AdminBrowser browser, string refresh, string clientID)
	{
		Dictionary<string, string> form = new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientID };
		return browser.Post("/oauth/token", form);
	}

	private static async Task<(string Access, string Refresh)> Renewed(AdminBrowser browser, string refresh, string clientID)
	{
		PageResponse answer = await Renew(browser, refresh, clientID);
		Assert.True(answer.Status == 200, answer.Body);
		JsonElement tokens = JsonDocument.Parse(answer.Body).RootElement;
		return (tokens.GetProperty("access_token").GetString()!, tokens.GetProperty("refresh_token").GetString()!);
	}

	private static string ErrorOf(PageResponse answer) => JsonDocument.Parse(answer.Body).RootElement.GetProperty("error").GetString()!;

	private static async Task<ClaimsPrincipal> CallerOf(AdminBrowser browser, string access)
	{
		using IServiceScope scope = browser.Services.CreateScope();
		var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
		context.Request.Scheme = "http";
		context.Request.Host = new HostString(AdminBrowser.Host);
		context.Request.Headers.Authorization = "Bearer " + access;
		AuthenticateResult? result = null;
		var app = new ApplicationBuilder(browser.Services);
		app.UseAuthentication();
		app.Run(async http => result = await http.AuthenticateAsync(SessionTokenHandler.SchemeName));
		await app.Build()(context);
		Assert.True(result!.Succeeded, result.Failure?.Message);
		return result.Principal!;
	}

	private static async Task<string> RolesOf(AdminBrowser browser, string access)
		=> String.Join(",", (await CallerOf(browser, access)).FindAll(ClaimTypes.Role).Select(c => c.Value));

	private static Task<PageResponse> Register(AdminBrowser browser, string access, object? body = null)
		=> browser.SendJson("POST", "/api/v1/auth/session", body ?? new { exe_crc = 1u, ini_crc = 2u, anticheat_id = 3 }, Bearer(access));

	private sealed record Pipes(PipeReader Input, PipeWriter Output) : IDuplexPipe;

	private static async Task<RealtimeConnection> Connect(ProbeDatabase probe, AdminBrowser browser, string access)
	{
		ClaimsPrincipal caller = await CallerOf(browser, access);
		long userID = RealtimeClaims.UserID(caller);
		EUserSessionType type = RealtimeClaims.SessionType(caller);
		await using AppDbContext db = probe.Open();
		Assert.Null(await RealtimeAdmission.CheckAsync(true, caller, null, () => Registrations(browser).LoadAsync(db, userID, type)));
		var pipes = new Pipes(new Pipe().Reader, new Pipe().Writer);
		var transport = new HubConnectionContext(new DefaultConnectionContext($"mobile-{type}-{Guid.NewGuid():N}", pipes, pipes), new HubConnectionContextOptions(), NullLoggerFactory.Instance) { Protocol = new JsonHubProtocol() };
		return (await SessionRegistry.Shared.CreateSession(db, type, false, userID, RealtimeClaims.ClientID(caller), "", "", "", 0, 0, transport, RealtimeClaims.AuthorizationID(caller)))!;
	}

	private static async Task<string?> StoredSession(ProbeDatabase probe, long userID, EUserSessionType type)
	{
		await using AppDbContext db = probe.Open();
		return (await global::Database.GameSessionStore.Load(db, userID, type))?.ClientID;
	}

	private const string Chat = "genonline_chat";
	private const string Silent = "openid%20offline_access%20game&prompt=none";

	private static Task<PageResponse> Leave(AdminBrowser browser, string access) => browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(access));

	private static async Task<(string Chat, string ChatRefresh, string Game, string GameRefresh, RealtimeConnection App, RealtimeConnection Play)> Both(ProbeDatabase probe, AdminBrowser browser)
	{
		(string chat, string chatRefresh) = await AccountSupportTests.GameSignIn(browser, Chat);
		// prompt=none answers an error instead of showing any page, so a code proves that the player typed nothing
		(string game, string gameRefresh) = await AccountSupportTests.GameSignIn(browser, Mobile, Silent);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		RealtimeConnection app = await Connect(probe, browser, chat);
		Assert.Equal(200, (await Register(browser, game)).Status);
		RealtimeConnection play = await Connect(probe, browser, game);
		Assert.True(app.IsOpen && play.IsOpen);
		return (chat, chatRefresh, game, gameRefresh, app, play);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSecondSignInShowsNoPageAndIsItsOwn(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe);
		(string chat, _, string game, _, RealtimeConnection app, RealtimeConnection play) = await Both(probe, browser);
		Assert.Equal("Player,ChatClient", await RolesOf(browser, chat));
		Assert.Equal("Player,GameClient", await RolesOf(browser, game));
		Assert.NotEqual(app.OwnerSession.AuthorizationID, play.OwnerSession.AuthorizationID);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABrowserThatForgotThePlayerAsksToSignIn(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe);
		browser.Jar(AdminBrowser.Host).Clear();
		PageResponse answer = await browser.Get($"/oauth/authorize?client_id={Mobile}&response_type=code&redirect_uri=http%3A%2F%2F127.0.0.1%2Fcallback&scope={Silent}&state=s&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256");
		Assert.Contains("error=login_required", answer.Location);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LeavingTheGameKeepsTheApp(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string chatRefresh, string game, string gameRefresh, RealtimeConnection app, RealtimeConnection play) = await Both(probe, browser);

		Assert.Equal(204, (await Leave(browser, game)).Status);
		Assert.False(play.IsOpen);
		Assert.True(app.IsOpen);
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.Equal(Chat, await StoredSession(probe, user.ID, EUserSessionType.ChatClient));
		Assert.Equal(400, (await Renew(browser, gameRefresh, Mobile)).Status);
		Assert.Equal(200, (await browser.Get("/api/v1/me", Bearer(chat))).Status);
		await Renewed(browser, chatRefresh, Chat);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePhoneLeavesThePcAlone(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, _, string game, _, RealtimeConnection app, RealtimeConnection play) = await Both(probe, browser);
		(string pc, _) = await AccountSupportTests.GameSignIn(browser);
		Assert.Equal(200, (await Register(browser, pc)).Status);
		RealtimeConnection pcConnection = await Connect(probe, browser, pc);
		Assert.False(play.IsOpen);
		Assert.True(app.IsOpen);
		foreach (string access in new[] { game, chat })
		{
			Assert.Equal(204, (await Leave(browser, access)).Status);
			Assert.Equal("genonline_zerohour", await StoredSession(probe, user.ID, EUserSessionType.GameClient));
			Assert.True(pcConnection.IsOpen);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task SigningOutOfTheAppAloneKeepsTheGame(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe);
		(string chat, _, string game, _, RealtimeConnection app, RealtimeConnection play) = await Both(probe, browser);
		Assert.Equal(204, (await Leave(browser, chat)).Status);
		Assert.False(app.IsOpen);
		Assert.True(play.IsOpen);
		Assert.Equal(204, (await Leave(browser, game)).Status);
		Assert.False(play.IsOpen);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABanEndsBoth(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(_, string chatRefresh, _, string gameRefresh, RealtimeConnection app, RealtimeConnection play) = await Both(probe, browser);
		await browser.Services.GetRequiredService<SessionRevocation>().RevokeUser(user.ID, true, "banned", new PlayBan("cheating", null));
		Assert.False(app.IsOpen || play.IsOpen);
		Assert.Equal(400, (await Renew(browser, chatRefresh, Chat)).Status);
		Assert.Equal(400, (await Renew(browser, gameRefresh, Mobile)).Status);
	}

	// Accepted limits of two separate sign-ins
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnOpenAppHidesOwedAgreementsFromTheGamesRenewal(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe, settings: AgreementsTests.Configured());
		await AgreementGateTests.Owing(probe, user.ID);
		await AgreementGateTests.Agree(probe, user.ID, "rules", "2026-11");
		await AgreementGateTests.Agree(probe, user.ID, "terms", "1");
		(string chat, _) = await AccountSupportTests.GameSignIn(browser, Chat);
		(_, string gameRefresh) = await AccountSupportTests.GameSignIn(browser, Mobile, Silent);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		await Connect(probe, browser, chat);
		await AgreementGateTests.Owing(probe, user.ID);
		Assert.Equal(200, (await Renew(browser, gameRefresh, Mobile)).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheGameHoldsStaffPermissionsAsOnPc(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe, StaffRoles.Admin);
		await AccountSupportTests.GameSignIn(browser, Chat);
		(string game, _) = await AccountSupportTests.GameSignIn(browser, Mobile, Silent);
		(string pc, _) = await AccountSupportTests.GameSignIn(browser);
		PageResponse phone = await browser.Get("/-/self_check/version", Bearer(game));
		Assert.Equal((await browser.Get("/-/self_check/version", Bearer(pc))).Status, phone.Status);
		Assert.Equal(200, phone.Status);
		Assert.Contains(Mobile, phone.Body);
	}
}
