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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// The Android app signs in once as a mobile client: it keeps the refresh token and hands the game a play pass, renewed with scope=play
[Collection(AdminAreaCollection.Name)]
public sealed class MobileClientTests : IAsyncLifetime
{
	private const string Mobile = "genonline_mobile";
	private const string AllScopes = "openid%20profile%20offline_access%20game%20play";
	private const string ChatScopes = "openid profile offline_access game";

	private static readonly FieldInfo s_hub = typeof(RealtimeOut).GetField("s_hub", BindingFlags.NonPublic | BindingFlags.Static)!;

	private static readonly (string Key, string Value)[] s_clients = new[]
		{
			(ID: "genonline_zerohour", Kind: "game", Game: "zerohour"),
			(ID: "genonline_generals", Kind: "game", Game: "generals"),
			(ID: "genonline_launcher", Kind: "launcher", Game: "none"),
			(ID: "genonline_chat", Kind: "chat", Game: "none"),
			(ID: Mobile, Kind: "mobile", Game: "zerohour")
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
	private readonly LobbyManager m_previousQueueLobbies = MatchmakingQueue.Shared.Lobbies;
	private long m_userID;

	public Task InitializeAsync() => Task.CompletedTask;

	// The session registry is shared by the process, and the next probe database gives out the same user ids
	public async Task DisposeAsync()
	{
		if (m_userID != 0)
		{
			await SessionRegistry.Shared.DisconnectUser(m_userID, CloseCodes.AuthRevoked, false);
			GameSessions.ForgetCached();
		}
		ServiceLocator.Services = m_previousServices;
		SessionRegistry.Shared.Lobbies = m_previousLobbies;
		MatchmakingQueue.Shared.Lobbies = m_previousQueueLobbies;
		s_hub.SetValue(null, m_previousHub);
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
			services.AddSingleton(sp => new LobbyManager(sp, sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), new LobbyMembershipConnections(SessionRegistry.Shared), null!, NullLogger<LobbyManager>.Instance, SessionRegistry.Shared, MatchmakingQueue.Shared));
		}, [.. s_clients, .. settings ?? []]);
		ServiceLocator.Services = browser.Services;
		SessionRegistry.Shared.Lobbies = browser.Services.GetRequiredService<LobbyManager>();
		MatchmakingQueue.Shared.Lobbies = SessionRegistry.Shared.Lobbies;
		RealtimeOut.Initialize(browser.Services.GetRequiredService<IHubContext<RealtimeHub, IRealtimeClient>>());
		await browser.SeedClients();
		await browser.SignUp("Ranger", "ranger@example.org");
		User user = role == null ? (await PasswordPagesTests.UserByEmail(probe, "ranger@example.org"))! : await AdminArea.Grant(probe, "ranger@example.org", role);
		m_userID = user.ID;
		await using AppDbContext db = probe.Open();
		await StaffRoles.Reload(db);
		await AccessControl.Reload(db);
		return (browser, user);
	}

	private static Dictionary<string, string> Bearer(string access) => new() { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" };

	private static Task<PageResponse> Renew(AdminBrowser browser, string refresh, string? scope, string clientID = Mobile)
	{
		Dictionary<string, string> form = new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientID };
		if (scope != null)
		{
			form["scope"] = scope;
		}
		return browser.Post("/oauth/token", form);
	}

	private static async Task<(string Access, string Refresh)> Renewed(AdminBrowser browser, string refresh, string? scope, string clientID = Mobile)
	{
		PageResponse answer = await Renew(browser, refresh, scope, clientID);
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
		Assert.Null(await RealtimeAdmission.CheckAsync(true, caller, null, () => GameSessions.LoadAsync(db, userID, type)));
		var pipes = new Pipes(new Pipe().Reader, new Pipe().Writer);
		var transport = new HubConnectionContext(new DefaultConnectionContext($"mobile-{type}-{Guid.NewGuid():N}", pipes, pipes), new HubConnectionContextOptions(), NullLoggerFactory.Instance) { Protocol = new JsonHubProtocol() };
		return (await SessionRegistry.Shared.CreateSession(db, type, false, userID, RealtimeClaims.ClientID(caller), "", "", "", 0, 0, transport, RealtimeClaims.AuthorizationID(caller)))!;
	}

	private static async Task<string?> StoredSession(ProbeDatabase probe, long userID, EUserSessionType type)
	{
		await using AppDbContext db = probe.Open();
		return (await global::Database.GameSessionStore.Load(db, userID, type))?.ClientID;
	}

	private static async Task AssertSignInEnded(AdminBrowser browser, string access, string refresh, string clientID = Mobile)
	{
		PageResponse refused = await Renew(browser, refresh, null, clientID);
		Assert.Equal((400, "invalid_grant"), (refused.Status, ErrorOf(refused)));
		Assert.Equal(401, (await browser.Get("/api/v1/me", Bearer(access))).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheScopeOfARenewalPicksTheSessionOfThePass(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe);
		(string first, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		Assert.Equal("Player,ChatClient", await RolesOf(browser, first));

		(string play, refresh) = await Renewed(browser, refresh, "play");
		Assert.Equal("Player,GameClient", await RolesOf(browser, play));
		Assert.True((await CallerOf(browser, play)).HasClaim(c => c.Type == SessionTokenHandler.PlayOnlyClaim));

		// the narrow renewal narrows neither the refresh token it returns nor the chat pass from before
		(string chat, refresh) = await Renewed(browser, refresh, ChatScopes);
		Assert.Equal("Player,ChatClient", await RolesOf(browser, chat));
		Assert.False((await CallerOf(browser, chat)).HasClaim(c => c.Type == SessionTokenHandler.PlayOnlyClaim));
		Assert.Equal("Player,ChatClient", await RolesOf(browser, first));

		(string bare, refresh) = await Renewed(browser, refresh, "openid profile offline_access");
		Assert.Equal("", await RolesOf(browser, bare));

		(string all, _) = await Renewed(browser, refresh, null);
		Assert.Equal("Player,ChatClient", await RolesOf(browser, all));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OtherClientsGetNoPlayPassAndKeepTheirSession(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		foreach ((string clientID, string role) in new[] { ("genonline_chat", "ChatClient"), ("genonline_launcher", "GameLauncher"), ("genonline_zerohour", "GameClient"), ("genonline_generals", "GameClient") })
		{
			(string access, string refresh) = await AccountSupportTests.GameSignIn(browser, clientID);
			Assert.Equal("Player," + role, await RolesOf(browser, access));

			PageResponse refused = await Renew(browser, refresh, "play", clientID);
			Assert.Equal((400, "invalid_request"), (refused.Status, ErrorOf(refused)));

			(access, refresh) = await Renewed(browser, refresh, null, clientID);
			ClaimsPrincipal caller = await CallerOf(browser, access);
			Assert.Equal("Player," + role, await RolesOf(browser, access));
			Assert.False(caller.HasClaim(c => c.Type == SessionTokenHandler.PlayOnlyClaim));

			Assert.Equal(200, (await Register(browser, access)).Status);
			Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(access))).Status);
			Assert.Null(await StoredSession(probe, user.ID, RealtimeClaims.SessionType(caller)));
			await AssertSignInEnded(browser, access, refresh, clientID);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARenewalGetsOnlyTheScopesOfTheSignIn(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe);
		(_, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, "openid%20offline_access%20game");

		PageResponse refused = await Renew(browser, refresh, "play");
		Assert.Equal((400, "invalid_grant"), (refused.Status, ErrorOf(refused)));
		(string access, _) = await Renewed(browser, refresh, null);
		Assert.Equal("Player,ChatClient", await RolesOf(browser, access));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlayPassCarriesNoStaffPermission(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, _) = await PlayerAsync(probe, StaffRoles.Admin);
		(string chat, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		(string play, _) = await Renewed(browser, refresh, "play");

		Assert.Equal(200, (await browser.Get("/-/self_check/version", Bearer(chat))).Status);
		Assert.Equal(403, (await browser.Get("/-/self_check/version", Bearer(play))).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AMobileGameRegistrationNamesItsBuild(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(_, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		(string play, _) = await Renewed(browser, refresh, "play");

		PageResponse refused = await Register(browser, play, new { ini_crc = 2u, anticheat_id = 3 });
		Assert.Equal(400, refused.Status);
		Assert.Contains("exe_crc", refused.Body);

		PageResponse registered = await Register(browser, play);
		Assert.True(registered.Status == 200, registered.Body);
		Assert.Equal("GameClient", JsonDocument.Parse(registered.Body).RootElement.GetProperty("session_type").GetString());
		Assert.Equal(Mobile, await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.Equal("zerohour", GameSessions.Get(user.ID, EUserSessionType.GameClient)!.Game);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePcSessionStaysWhenTheAppOpensAndWhenThePhoneGameLogsOut(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string pc, _) = await AccountSupportTests.GameSignIn(browser);
		Assert.Equal(200, (await Register(browser, pc)).Status);
		RealtimeConnection pcConnection = await Connect(probe, browser, pc);

		(string chat, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		await Connect(probe, browser, chat);
		Assert.Equal("genonline_zerohour", await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.True(pcConnection.IsOpen);

		// a play pass that never registered, or lost its session to the PC, ends nothing of the PC
		(string play, _) = await Renewed(browser, refresh, "play");
		Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(play))).Status);
		Assert.Equal("genonline_zerohour", await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.True(pcConnection.IsOpen);
	}

	private static async Task<(string Chat, string Play, string Refresh, RealtimeConnection App, RealtimeConnection Game)> BothConnected(ProbeDatabase probe, AdminBrowser browser)
	{
		(string chat, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		RealtimeConnection app = await Connect(probe, browser, chat);
		(string play, refresh) = await Renewed(browser, refresh, "play");
		Assert.Equal(200, (await Register(browser, play)).Status);
		RealtimeConnection game = await Connect(probe, browser, play);

		Assert.Equal(app.OwnerSession.AuthorizationID, game.OwnerSession.AuthorizationID);
		Assert.True(app.IsOpen && game.IsOpen);
		return (chat, play, refresh, app, game);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LeavingWithAPlayPassEndsOnlyTheGameSession(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string play, string refresh, RealtimeConnection app, RealtimeConnection game) = await BothConnected(probe, browser);

		Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(play))).Status);

		Assert.False(game.IsOpen);
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.Null(GameSessions.Get(user.ID, EUserSessionType.GameClient));
		Assert.Null(SessionRegistry.Shared.GetSessionFromUser(user.ID, EUserSessionType.GameClient));
		Assert.True(app.IsOpen);
		Assert.Equal(Mobile, await StoredSession(probe, user.ID, EUserSessionType.ChatClient));
		Assert.NotNull(SessionRegistry.Shared.GetSessionFromUser(user.ID, EUserSessionType.ChatClient));
		Assert.Equal(200, (await browser.Get("/api/v1/me", Bearer(chat))).Status);

		(string again, _) = await Renewed(browser, refresh, "play");
		Assert.Equal(200, (await Register(browser, again)).Status);
		Assert.True((await Connect(probe, browser, again)).IsOpen);
		Assert.True(app.IsOpen);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlayPassOwesTheAgreementsWhileOnlyTheAppIsConnected(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe, settings: AgreementsTests.Configured());
		await AgreementGateTests.Owing(probe, user.ID);
		await AgreementGateTests.Agree(probe, user.ID, "rules", "2026-11");
		await AgreementGateTests.Agree(probe, user.ID, "terms", "1");
		(string chat, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		await Connect(probe, browser, chat);
		(string play, refresh) = await Renewed(browser, refresh, "play");
		await AgreementGateTests.Owing(probe, user.ID);

		PageResponse refused = await Renew(browser, refresh, "play");
		Assert.Equal((400, "invalid_grant"), (refused.Status, ErrorOf(refused)));
		Assert.Contains("agreements", refused.Body);
		(_, refresh) = await Renewed(browser, refresh, ChatScopes);

		// a running game renews its pass, as a PC game does
		Assert.Equal(200, (await Register(browser, play)).Status);
		await Connect(probe, browser, play);
		await Renewed(browser, refresh, "play");
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlayPassRenewedWithoutAScopeOwesTheAgreementsToo(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe, settings: AgreementsTests.Configured());
		await AgreementGateTests.Owing(probe, user.ID);
		await AgreementGateTests.Agree(probe, user.ID, "rules", "2026-11");
		await AgreementGateTests.Agree(probe, user.ID, "terms", "1");
		(string chat, _) = await AccountSupportTests.GameSignIn(browser, Mobile, AllScopes);
		Assert.Equal(200, (await Register(browser, chat, new { })).Status);
		await Connect(probe, browser, chat);
		(string play, string refresh) = await AccountSupportTests.GameSignIn(browser, Mobile, "openid%20offline_access%20play");
		Assert.Equal("Player,GameClient", await RolesOf(browser, play));
		await AgreementGateTests.Owing(probe, user.ID);

		foreach (string? scope in new[] { null, " " })
		{
			PageResponse refused = await Renew(browser, refresh, scope);
			Assert.Equal((400, "invalid_grant"), (refused.Status, ErrorOf(refused)));
			Assert.Contains("agreements", refused.Body);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADroppedGameDelaysTheAgreementsOnlyDuringAMatch(string provider)
	{
		const long LobbyID = 987001;
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe, settings: AgreementsTests.Configured());
		await AgreementGateTests.Owing(probe, user.ID);
		await AgreementGateTests.Agree(probe, user.ID, "rules", "2026-11");
		await AgreementGateTests.Agree(probe, user.ID, "terms", "1");
		(_, _, string refresh, _, RealtimeConnection game) = await BothConnected(probe, browser);
		await AgreementGateTests.Owing(probe, user.ID);

		UserSession session = game.OwnerSession;
		await SessionRegistry.Shared.DeleteSession(user.ID, EUserSessionType.GameClient, game, false, session);
		Assert.Same(session, SessionRegistry.Shared.GetSessionFromUser(user.ID, EUserSessionType.GameClient));
		PageResponse refused = await Renew(browser, refresh, "play");
		Assert.Equal((400, "invalid_grant"), (refused.Status, ErrorOf(refused)));

		// the running match still waits for the player
		var lobbies = (ConcurrentDictionary<long, Lobby>)typeof(LobbyManager).GetField("m_dictLobbies", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(SessionRegistry.Shared.Lobbies)!;
		lobbies[LobbyID] = Lobby.FromLive(new LobbyLive { Id = LobbyID, Owner = user.ID, State = (int)ELobbyState.INGAME, StartPhase = "none", Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(i => new LobbyMemberLive { SlotIndex = i, SlotState = (int)EPlayerType.SLOT_OPEN, UserId = -1 }).ToList() });
		session.UpdateSessionLobbyID(LobbyID);
		await Renewed(browser, refresh, "play");
		session.UpdateSessionLobbyID(-1);
	}

	// Every read and write of the stored game sessions fails until it is renamed back
	private static async Task RenameStore(ProbeDatabase probe, string from, string to)
	{
		await using AppDbContext db = probe.Open();
#pragma warning disable EF1002 // both names are constants of these tests
		await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {from} RENAME TO {to}");
#pragma warning restore EF1002
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LeavingAnswers503UntilTheStoredGameSessionIsGone(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string play, string refresh, RealtimeConnection app, RealtimeConnection game) = await BothConnected(probe, browser);

		await RenameStore(probe, "game_sessions", "game_sessions_away");
		PageResponse failed = await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(play));
		await RenameStore(probe, "game_sessions_away", "game_sessions");
		Assert.Equal(503, failed.Status);
		Assert.Contains("service.unavailable", failed.Body);
		Assert.False(game.IsOpen);
		Assert.True(app.IsOpen);
		Assert.Equal(Mobile, await StoredSession(probe, user.ID, EUserSessionType.GameClient));

		Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(play))).Status);
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		Assert.Equal(200, (await browser.Get("/api/v1/me", Bearer(chat))).Status);
		await Renewed(browser, refresh, ChatScopes);
	}

	private sealed class Caller : HubCallerContext
	{
		public override string ConnectionId => "mobile";
		public override string? UserIdentifier => null;
		public override ClaimsPrincipal? User => null;
		public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
		public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
		public override CancellationToken ConnectionAborted => CancellationToken.None;
		public override void Abort() { }
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AConnectionThatOpensWhileThePhoneGameLeavesIsRefused(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(_, string play, _, _, _) = await BothConnected(probe, browser);
		ClaimsPrincipal caller = await CallerOf(browser, play);
		IServiceProvider services = browser.Services;
		using IServiceScope scope = services.CreateScope();
		var hub = new RealtimeHub(services.GetRequiredService<IDbContextFactory<AppDbContext>>(), null!, null!, scope.ServiceProvider.GetRequiredService<OpenIddict.Abstractions.IOpenIddictAuthorizationManager>(), NullLogger<RealtimeHub>.Instance, null!, SessionRegistry.Shared, MatchmakingQueue.Shared) { Context = new Caller() };
		Assert.True(await hub.IsSignInStillValidAsync(caller, user.ID, EUserSessionType.GameClient));

		// the cached registration may be one another copy already deleted, so a failed read refuses without calling it a leave
		await RenameStore(probe, "game_sessions", "game_sessions_away");
		Assert.NotNull(GameSessions.Get(user.ID, EUserSessionType.GameClient));
		Assert.Null(await hub.IsSignInStillValidAsync(caller, user.ID, EUserSessionType.GameClient));
		await RenameStore(probe, "game_sessions_away", "game_sessions");

		// the connection read the registration just before the leave deleted it, so this copy's cache still holds it
		await using (AppDbContext db = probe.Open())
		{
			await global::Database.GameSessionStore.DeleteSignIn(db, RealtimeClaims.AuthorizationID(caller)!, EUserSessionType.GameClient);
		}
		Assert.NotNull(GameSessions.Get(user.ID, EUserSessionType.GameClient));
		Assert.False(await hub.IsSignInStillValidAsync(caller, user.ID, EUserSessionType.GameClient));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePhoneLeavesThePcAloneThatTookItsSessionOver(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string play, _, RealtimeConnection app, RealtimeConnection game) = await BothConnected(probe, browser);
		(string pc, _) = await AccountSupportTests.GameSignIn(browser);
		Assert.Equal(200, (await Register(browser, pc)).Status);
		RealtimeConnection pcConnection = await Connect(probe, browser, pc);
		Assert.False(game.IsOpen);

		foreach (string pass in new[] { play, chat })
		{
			Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(pass))).Status);
			Assert.Equal("genonline_zerohour", await StoredSession(probe, user.ID, EUserSessionType.GameClient));
			Assert.True(pcConnection.IsOpen);
		}
		Assert.False(app.IsOpen);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LeavingWithAChatPassEndsBothSessionsAndTheSignIn(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string play, string refresh, RealtimeConnection app, RealtimeConnection game) = await BothConnected(probe, browser);

		Assert.Equal(204, (await browser.SendJson("DELETE", "/api/v1/auth/session", new { }, Bearer(chat))).Status);

		Assert.False(app.IsOpen || game.IsOpen);
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.ChatClient));
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		await AssertSignInEnded(browser, play, refresh);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABanClosesBothSessions(string provider)
	{
		await using ProbeDatabase probe = (await ProbeDatabase.Create(provider))!;
		(AdminBrowser browser, User user) = await PlayerAsync(probe);
		(string chat, string play, string refresh, RealtimeConnection app, RealtimeConnection game) = await BothConnected(probe, browser);

		await SessionRevocation.RevokeUser(user.ID, true, "banned", new PlayBan("cheating", null));

		Assert.False(app.IsOpen || game.IsOpen);
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.ChatClient));
		Assert.Null(await StoredSession(probe, user.ID, EUserSessionType.GameClient));
		await AssertSignInEnded(browser, play, refresh);
		Assert.Equal(401, (await browser.Get("/api/v1/me", Bearer(chat))).Status);
	}

	private sealed class NoDatabase : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => throw new InvalidOperationException("no database");
	}

	[Fact]
	public async Task AFailedRegistrationReadIsNotALeave()
	{
		var hub = new RealtimeHub(new NoDatabase(), null!, null!, null!, NullLogger<RealtimeHub>.Instance, null!, SessionRegistry.Shared, MatchmakingQueue.Shared) { Context = new Caller() };
		var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(SessionTokenHandler.PlayOnlyClaim, "1"), new Claim(SessionTokenHandler.AuthorizationIDClaim, "a")], SessionTokenHandler.AuthenticationType));
		Assert.Null(await hub.IsSignInStillValidAsync(caller, 987002, EUserSessionType.GameClient));
	}

	public class DeadSubscriber : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new InvalidOperationException("redis is away");
	}

	[Fact]
	public async Task ACloseThatIsNotPublishedSaysSo()
	{
		CloseRequest nobody = CloseRequest.ForSignIn("no-such-sign-in", CloseCodes.AuthRevoked, EUserSessionType.GameClient);
		Assert.Equal(new CloseResult(false, true), await RealtimeControl.RequestClose(nobody));

		FieldInfo subscriber = typeof(RealtimeControl).GetField("s_subscriber", BindingFlags.NonPublic | BindingFlags.Static)!;
		object? previous = subscriber.GetValue(null);
		subscriber.SetValue(null, DispatchProxy.Create<StackExchange.Redis.ISubscriber, DeadSubscriber>());
		try
		{
			Assert.Equal(new CloseResult(false, false), await RealtimeControl.RequestClose(nobody));
		}
		finally
		{
			subscriber.SetValue(null, previous);
		}
	}

	[Fact]
	public void AMobileClientNamesItsGameAndAloneHoldsThePlayScope()
	{
		string[] redirects = ["http://127.0.0.1/callback"];
		string? Check(string kind, string game, IReadOnlyCollection<string> scopes) => ClientRegistry.Validate("some_client", kind, game, false, scopes, redirects);

		List<string> scopes = AccountsSetup.DefaultScopes(ClientKinds.Mobile);
		Assert.Equal(["openid", "profile", "offline_access", "game", "play"], scopes);
		Assert.Null(Check("mobile", "zerohour", scopes));
		Assert.NotNull(Check("mobile", "none", scopes));
		Assert.NotNull(Check("mobile", "zerohour", AccountsSetup.DefaultScopes(ClientKinds.Chat)));
		foreach ((string kind, string game) in new[] { ("game", "zerohour"), ("launcher", "none"), ("chat", "none"), ("app", "none") })
		{
			Assert.DoesNotContain("play", AccountsSetup.DefaultScopes(kind));
			Assert.Null(Check(kind, game, AccountsSetup.DefaultScopes(kind)));
			Assert.NotNull(Check(kind, game, [.. AccountsSetup.DefaultScopes(kind), "play"]));
		}
	}

	[Theory]
	[InlineData("mobile", "ChatClient,GameClient")]
	[InlineData("game", "GameClient")]
	[InlineData("launcher", "GameLauncher")]
	[InlineData("chat", "ChatClient")]
	[InlineData("app", "")]
	public void AClientOpensOnlyTheSessionsOfItsKind(string kind, string allowed)
	{
		var client = new RegisteredClient(1, "some_client", kind, "none", true, true, null, []);
		EUserSessionType[] types = [EUserSessionType.None, EUserSessionType.ChatClient, EUserSessionType.GameClient, EUserSessionType.GameLauncher];
		Assert.Equal(allowed, String.Join(",", types.Where(client.Allows)));
	}
}
