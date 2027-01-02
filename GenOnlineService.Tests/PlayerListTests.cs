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

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Failover;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

// The sessions are process-wide and other tests connect players too, so every list here is narrowed with a name only this class uses
public class PlayerListTests
{
	private const string Forbidden = "{\"error\":\"forbidden\",\"params\":{}}";

	private static ClaimsPrincipal Token(params string[] permissions) =>
		new ClaimsPrincipal(new ClaimsIdentity(permissions.Select(permission => new Claim(TokenPrincipal.PermissionClaim, permission)), TokenPrincipal.AuthenticationType));

	private static ClaimsPrincipal Session(string role = "GameClient") =>
		new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, role)], "test"));

	private static readonly ClaimsPrincipal s_playersRead = Token(Permissions.PlayersRead);

	private sealed record Answer(int Status, JsonElement Body, string Json, IHeaderDictionary Headers, object? Value);

	private static async Task<Answer> List(ClaimsPrincipal user, string query, params Lobby[] lobbies)
	{
		DefaultHttpContext http = new DefaultHttpContext { User = user };
		http.Request.Path = "/api/v1/players";
		http.Request.QueryString = new QueryString(query);
		// the name search reads the database, which no call of these tests reaches
		PlayerListController controller = new PlayerListController(ProbeServices.Cards, null!, id => lobbies.FirstOrDefault(lobby => lobby.LobbyID == id), ProbeServices.Sessions) { ControllerContext = new ControllerContext { HttpContext = http } };
		JsonResult result = Assert.IsType<JsonResult>(await controller.List());
		string json = JsonSerializer.Serialize(result.Value, ApiResults.Json);
		return new Answer(result.StatusCode ?? 200, JsonDocument.Parse(json).RootElement, json, http.Response.Headers, result.Value);
	}

	private static JsonElement PlayerOf(Answer answer, long userID) => answer.Body.GetProperty("players").EnumerateArray().Single(player => player.GetProperty("id").GetInt64() == userID);

	private static string[] KeysOf(JsonElement player) => player.EnumerateObject().Select(property => property.Name).ToArray();

	private static UserSession GameSessionOf(long userID) => ProbeServices.Sessions.GetSessionFromUser(userID, EUserSessionType.GameClient)!;

	private static Lobby LobbyOf(long id, long member, string name, ELobbyState state, ELobbyType type = ELobbyType.CustomGame, ELobbyJoinability joinability = ELobbyJoinability.Public) => ProbeServices.LobbyOf(new LobbyLive
	{
		Id = id,
		Owner = member,
		Name = name,
		State = (int)state,
		Type = (int)type,
		Joinability = (int)joinability,
		StartPhase = state == ELobbyState.COUNTDOWN ? "countdown" : "none",
		CountdownEndsAtMs = state == ELobbyState.COUNTDOWN ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000 : null,
		Slots = Enumerable.Range(0, 8).Select(index => new LobbyMemberLive
		{
			SlotIndex = index,
			SlotState = (int)(index == 0 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
			UserId = index == 0 ? member : -1
		}).ToList()
	});

	private static Member SomeMember(long userID) => ProbeServices.Cards.Of(userID, "Someone", ClientType.Game, 7);

	[Fact]
	public void PlayersReadIsAMachinePermissionGrantedOverHttp()
	{
		Assert.Equal("players.read", Permissions.PlayersRead);
		Assert.True(Permissions.IsMachine(Permissions.PlayersRead));
		Assert.False(Permissions.IsPrivileged(Permissions.PlayersRead));
		Assert.DoesNotContain(Permissions.PlayersRead, Permissions.Human);
		Assert.DoesNotContain(PermissionCatalog.Entries, entry => entry.Name == Permissions.PlayersRead);
		Assert.Contains(ApiTokenAdmin.PermissionCatalog([], bMayManage: true), entry => entry.Name == Permissions.PlayersRead && entry.Grantable);

		HashSet<string> none = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> held = new HashSet<string>(StringComparer.Ordinal) { Permissions.PlayersRead };
		ApiTokenAdmin.CheckHttpGrant(Permissions.PlayersRead, none);
		ApiTokenAdmin.CheckScopes(ApiTokenOwnerKinds.ServiceAccount, [Permissions.PlayersRead], held, "service:website", bFromHost: false);
		ApiTokenAdminException refused = Assert.Throws<ApiTokenAdminException>(() => ApiTokenAdmin.CheckScopes(ApiTokenOwnerKinds.User, [Permissions.PlayersRead], held, "user:7", bFromHost: true));
		Assert.Equal("players.read is a machine permission and only service accounts hold it.", refused.Message);
	}

	[Fact]
	public void TheListAdmitsASessionOrAPlayersReadTokenAndNoOtherToken()
	{
		AuthorizeAttribute authorize = Assert.Single(typeof(PlayerListController).GetCustomAttributes<AuthorizeAttribute>(true));
		Assert.Equal(AuthPolicies.PlayerSessionOrPlayersRead, authorize.Policy);
		Assert.Empty(typeof(PlayerListController).GetMethod(nameof(PlayerListController.List))!.GetCustomAttributes<AuthorizeAttribute>());

		Assert.True(AuthPolicies.MayListPlayers(s_playersRead));
		Assert.True(AuthPolicies.MayListPlayers(Token(Permissions.LobbiesRead, Permissions.PlayersRead)));
		Assert.True(AuthPolicies.MayListPlayers(Session("GameClient")));
		Assert.True(AuthPolicies.MayListPlayers(Session("GameLauncher")));
		Assert.True(AuthPolicies.MayListPlayers(Session("ChatClient")));

		Assert.False(AuthPolicies.MayListPlayers(Token()));
		Assert.False(AuthPolicies.MayListPlayers(Token(Permissions.LobbiesRead)));
		Assert.False(AuthPolicies.MayListPlayers(Token(Permissions.MatchHistoryRead, Permissions.ModerationBan)));
		Assert.False(AuthPolicies.MayListPlayers(new ClaimsPrincipal(new ClaimsIdentity())));
		// a claim inside a session is no token permission
		Assert.False(AuthPolicies.MayListPlayers(new ClaimsPrincipal(new ClaimsIdentity([new Claim(TokenPrincipal.PermissionClaim, Permissions.PlayersRead)], "test"))));

		// and players.read opens nothing of the lobby list
		Assert.False(AuthPolicies.MayListLobbies(s_playersRead));
		Assert.True(AuthPolicies.MayListLobbies(Token(Permissions.LobbiesRead)));
		Assert.True(AuthPolicies.MayListLobbies(Session()));
	}

	[Fact]
	public void TheStatsBatchAdmitsASessionOrAStatsReadTokenAndNoOtherToken()
	{
		AuthorizeAttribute authorize = Assert.Single(typeof(PlayerStatsBatchController).GetCustomAttributes<AuthorizeAttribute>(true));
		Assert.Equal(AuthPolicies.PlayerSessionOrStatsRead, authorize.Policy);
		Assert.Empty(typeof(PlayerStatsBatchController).GetMethod(nameof(PlayerStatsBatchController.GetStatsBatch))!.GetCustomAttributes<AuthorizeAttribute>());
		Assert.True(IntegrationSelfService.IsMintable(Permissions.StatsRead));

		ClaimsPrincipal statsRead = Token(Permissions.StatsRead);
		Assert.True(AuthPolicies.MayReadStats(statsRead));
		Assert.True(AuthPolicies.MayReadStats(Session("GameClient")));
		Assert.True(AuthPolicies.MayReadStats(Session("GameLauncher")));
		Assert.True(AuthPolicies.MayReadStats(Session("ChatClient")));

		Assert.False(AuthPolicies.MayReadStats(Token()));
		Assert.False(AuthPolicies.MayReadStats(s_playersRead));
		Assert.False(AuthPolicies.MayReadStats(Token(Permissions.LobbiesRead, Permissions.MatchHistoryRead)));
		Assert.False(AuthPolicies.MayReadStats(new ClaimsPrincipal(new ClaimsIdentity())));
		// a claim inside a session is no token permission
		Assert.False(AuthPolicies.MayReadStats(new ClaimsPrincipal(new ClaimsIdentity([new Claim(TokenPrincipal.PermissionClaim, Permissions.StatsRead)], "test"))));

		// and stats.read opens neither list
		Assert.False(AuthPolicies.MayListPlayers(statsRead));
		Assert.False(AuthPolicies.MayListLobbies(statsRead));
	}

	[Fact]
	public async Task TheOtherPlayerRoutesStillRefuseAPlayersReadToken()
	{
		// every route of PlayersController is under the policy of its base class, and none is the list
		Assert.Equal(ApiAuthentication.GameSessionOrSignInCookie, Assert.Single(typeof(PlayersController).GetCustomAttributes<AuthorizeAttribute>(true)).Policy);
		MethodInfo[] actions = typeof(PlayersController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
		Assert.Equal(["Get", "GetStats"], actions.Select(action => action.Name).Order());
		Assert.All(actions, action => Assert.Empty(action.GetCustomAttributes<AuthorizeAttribute>()));
		Assert.All(actions, action => Assert.Null(action.GetCustomAttribute<AllowAnonymousAttribute>()));

		ServiceCollection services = new ServiceCollection();
		services.AddLogging();
		services.AddApiAuthentication(signInCookie: false);
		services.AddAuthorization();
		services.AddSingleton(ProbeServices.StaffRoleMap);
		await using ServiceProvider provider = services.BuildServiceProvider();
		IAuthorizationService authorization = provider.GetRequiredService<IAuthorizationService>();

		Assert.False((await authorization.AuthorizeAsync(s_playersRead, null, ApiAuthentication.GameSessionOrSignInCookie)).Succeeded);
		Assert.True((await authorization.AuthorizeAsync(Session(), null, ApiAuthentication.GameSessionOrSignInCookie)).Succeeded);
	}

	[Fact]
	public async Task ATokenReadsWhereEachPlayerIs()
	{
		using IDisposable menus = AgreementGateTests.Connected(9301, "Zqtokena");
		using IDisposable hosting = AgreementGateTests.Connected(9302, "Zqtokenb");
		using IDisposable playing = AgreementGateTests.Connected(9303, "Zqtokenc");
		using IDisposable matched = AgreementGateTests.Connected(9304, "Zqtokend");
		using IDisposable withFriends = AgreementGateTests.Connected(9305, "Zqtokene");
		using IDisposable playingWithFriends = AgreementGateTests.Connected(9306, "Zqtokenf");
		GameSessionOf(9302).currentLobbyID = 930002;
		GameSessionOf(9303).currentLobbyID = 930003;
		GameSessionOf(9304).currentLobbyID = 930004;
		GameSessionOf(9305).currentLobbyID = 930005;
		GameSessionOf(9306).currentLobbyID = 930006;

		Answer answer = await List(s_playersRead, "?online=true&search=zqtoken",
			LobbyOf(930002, 9302, "Open 2v2", ELobbyState.GAME_SETUP),
			LobbyOf(930003, 9303, "Started game", ELobbyState.INGAME),
			LobbyOf(930004, 9304, "Quick match lobby", ELobbyState.INGAME, ELobbyType.QuickMatch),
			LobbyOf(930005, 9305, "Friends night", ELobbyState.GAME_SETUP, joinability: ELobbyJoinability.FriendsOnly),
			LobbyOf(930006, 9306, "Friends match", ELobbyState.INGAME, joinability: ELobbyJoinability.FriendsOnly));

		Assert.Equal(200, answer.Status);
		Assert.IsType<OnlinePlayerListResponse>(answer.Value);
		Assert.Equal(new long[] { 9301, 9302, 9303, 9304, 9305, 9306 }, answer.Body.GetProperty("players").EnumerateArray().Select(player => player.GetProperty("id").GetInt64()));

		JsonElement inMenus = PlayerOf(answer, 9301);
		Assert.Equal(["id", "name", "tag", "badges", "client", "activity"], KeysOf(inMenus));
		Assert.Equal("Zqtokena", inMenus.GetProperty("name").GetString());
		Assert.Equal("0001", inMenus.GetProperty("tag").GetString());
		Assert.Equal("game", inMenus.GetProperty("client").GetString());
		Assert.Equal("menus", inMenus.GetProperty("activity").GetString());

		JsonElement inLobby = PlayerOf(answer, 9302);
		Assert.Equal(["id", "name", "tag", "badges", "client", "activity", "lobby_type", "lobby_name"], KeysOf(inLobby));
		Assert.Equal("lobby", inLobby.GetProperty("activity").GetString());
		Assert.Equal("custom", inLobby.GetProperty("lobby_type").GetString());
		Assert.Equal("Open 2v2", inLobby.GetProperty("lobby_name").GetString());

		// a public custom game keeps its name while the match runs
		JsonElement inMatch = PlayerOf(answer, 9303);
		Assert.Equal(["id", "name", "tag", "badges", "client", "activity", "lobby_type", "lobby_name"], KeysOf(inMatch));
		Assert.Equal("match", inMatch.GetProperty("activity").GetString());
		Assert.Equal("custom", inMatch.GetProperty("lobby_type").GetString());
		Assert.Equal("Started game", inMatch.GetProperty("lobby_name").GetString());

		JsonElement inQuickMatch = PlayerOf(answer, 9304);
		Assert.Equal("match", inQuickMatch.GetProperty("activity").GetString());
		Assert.Equal("quick_match", inQuickMatch.GetProperty("lobby_type").GetString());
		Assert.False(inQuickMatch.TryGetProperty("lobby_name", out _));

		JsonElement amongFriends = PlayerOf(answer, 9305);
		Assert.Equal("lobby", amongFriends.GetProperty("activity").GetString());
		Assert.Equal("custom", amongFriends.GetProperty("lobby_type").GetString());
		Assert.False(amongFriends.TryGetProperty("lobby_name", out _));

		JsonElement playingAmongFriends = PlayerOf(answer, 9306);
		Assert.Equal("match", playingAmongFriends.GetProperty("activity").GetString());
		Assert.Equal("custom", playingAmongFriends.GetProperty("lobby_type").GetString());
		Assert.False(playingAmongFriends.TryGetProperty("lobby_name", out _));

		Assert.DoesNotContain("Quick match lobby", answer.Json);
		Assert.DoesNotContain("Friends night", answer.Json);
		Assert.DoesNotContain("Friends match", answer.Json);
	}

	[Theory]
	[InlineData("GameClient")]
	[InlineData("GameLauncher")]
	[InlineData("ChatClient")]
	public async Task ASessionGetsTheAnswerItAlwaysGot(string role)
	{
		using IDisposable hosting = AgreementGateTests.Connected(9311, "Zqsessiona");
		using IDisposable other = AgreementGateTests.Connected(9312, "Zqsessionb");
		GameSessionOf(9311).currentLobbyID = 931001;

		Answer answer = await List(Session(role), "?online=true&search=zqsession", LobbyOf(931001, 9311, "Open 2v2", ELobbyState.GAME_SETUP));

		Assert.Equal(200, answer.Status);
		Assert.IsType<PlayerListResponse>(answer.Value);
		string expected = JsonSerializer.Serialize(new PlayerListResponse
		{
			Players = [ProbeServices.Cards.Of(9311, "Zqsessiona", ClientType.Game, 1), ProbeServices.Cards.Of(9312, "Zqsessionb", ClientType.Game, 1)]
		}, ApiResults.Json);
		Assert.Equal(expected, answer.Json);
		Assert.Equal("{\"players\":[{\"id\":9311,\"name\":\"Zqsessiona\",\"tag\":\"0001\",\"badges\":[],\"client\":\"game\"},{\"id\":9312,\"name\":\"Zqsessionb\",\"tag\":\"0001\",\"badges\":[],\"client\":\"game\"}]}", answer.Json);
	}

	[Fact]
	public async Task AnInvisiblePlayerIsLeftOutForEveryCaller()
	{
		using IDisposable seen = AgreementGateTests.Connected(9321, "Zqghosta");
		using IDisposable hidden = AgreementGateTests.Connected(9322, "Zqghostb");
		ProbeServices.Sessions.GetSharedDataForUser(9322)!.PresenceStatus = PresenceStatus.Invisible;

		foreach (ClaimsPrincipal caller in new[] { s_playersRead, Session() })
		{
			Answer answer = await List(caller, "?online=true&search=zqghost");
			Assert.Equal(new long[] { 9321 }, answer.Body.GetProperty("players").EnumerateArray().Select(player => player.GetProperty("id").GetInt64()));
			Assert.Equal("1", answer.Headers["X-Total"].ToString());
			Assert.DoesNotContain("Zqghostb", answer.Json);
		}
	}

	[Theory]
	[InlineData("?search=zqtoken")]
	[InlineData("?online=false&search=zqtoken")]
	[InlineData("?search=Zqtokena%230001")]
	public async Task ATokenCannotSearchByName(string query)
	{
		Answer answer = await List(s_playersRead, query);
		Assert.Equal(403, answer.Status);
		Assert.Equal(Forbidden, answer.Json);
	}

	[Fact]
	public async Task BadArgumentsAnswerAsBeforeForEveryCaller()
	{
		foreach (ClaimsPrincipal caller in new[] { s_playersRead, Session() })
		{
			Answer none = await List(caller, "");
			Assert.Equal(400, none.Status);
			Assert.Equal("{\"error\":\"invalid_argument\",\"params\":{\"field\":\"search\"}}", none.Json);
			Assert.Equal("{\"error\":\"invalid_argument\",\"params\":{\"field\":\"online\"}}", (await List(caller, "?online=yes")).Json);
			Assert.Equal("{\"error\":\"invalid_argument\",\"params\":{\"field\":\"search\"}}", (await List(caller, "?online=true&search=z")).Json);
		}
	}

	[Fact]
	public async Task ATokenMayAskForAThousandPlayersAndASessionForAHundred()
	{
		using IDisposable first = AgreementGateTests.Connected(9331, "Zqpagea");
		using IDisposable second = AgreementGateTests.Connected(9332, "Zqpageb");
		using IDisposable third = AgreementGateTests.Connected(9333, "Zqpagec");
		const string invalidPerPage = "{\"error\":\"invalid_argument\",\"params\":{\"field\":\"per_page\"}}";
		const string invalidPage = "{\"error\":\"invalid_argument\",\"params\":{\"field\":\"page\"}}";

		Answer all = await List(s_playersRead, "?online=true&search=zqpage&per_page=1000");
		Assert.Equal(200, all.Status);
		Assert.Equal(3, all.Body.GetProperty("players").GetArrayLength());
		Assert.Equal("3", all.Headers["X-Total"].ToString());
		Assert.Equal("1", all.Headers["X-Page"].ToString());
		Assert.Equal("1000", all.Headers["X-Per-Page"].ToString());
		Assert.Equal("", all.Headers["X-Next-Page"].ToString());
		Assert.Equal("", all.Headers.Link.ToString());

		Answer tooMany = await List(s_playersRead, "?online=true&per_page=1001");
		Assert.Equal(400, tooMany.Status);
		Assert.Equal(invalidPerPage, tooMany.Json);
		Assert.Equal(invalidPerPage, (await List(s_playersRead, "?online=true&per_page=0")).Json);

		// the default stays 20
		Assert.Equal("20", (await List(s_playersRead, "?online=true&search=zqpage")).Headers["X-Per-Page"].ToString());
		Assert.Equal("20", (await List(Session(), "?online=true&search=zqpage")).Headers["X-Per-Page"].ToString());

		Assert.Equal(200, (await List(Session(), "?online=true&search=zqpage&per_page=100")).Status);
		Answer sessionTooMany = await List(Session(), "?online=true&search=zqpage&per_page=101");
		Assert.Equal(400, sessionTooMany.Status);
		Assert.Equal(invalidPerPage, sessionTooMany.Json);
		Assert.Equal(invalidPerPage, (await List(Session(), "?online=true&per_page=1000")).Json);

		// (page - 1) * per_page stays inside an int under either cap
		Assert.Equal(200, (await List(Session(), $"?online=true&search=zqpage&page={int.MaxValue / 100}")).Status);
		Assert.Equal(invalidPage, (await List(Session(), $"?online=true&page={int.MaxValue / 100 + 1}")).Json);
		Assert.Equal(200, (await List(s_playersRead, $"?online=true&search=zqpage&per_page=1000&page={int.MaxValue / 1000}")).Status);
		Assert.Equal(invalidPage, (await List(s_playersRead, $"?online=true&per_page=1000&page={int.MaxValue / 1000 + 1}")).Json);
	}

	[Fact]
	public async Task ThePagingHeadersOfATokenWalkTheList()
	{
		using IDisposable first = AgreementGateTests.Connected(9341, "Zqwalka");
		using IDisposable second = AgreementGateTests.Connected(9342, "Zqwalkb");
		using IDisposable third = AgreementGateTests.Connected(9343, "Zqwalkc");

		Answer firstPage = await List(s_playersRead, "?online=true&search=zqwalk&per_page=2");
		Assert.Equal(new long[] { 9341, 9342 }, firstPage.Body.GetProperty("players").EnumerateArray().Select(player => player.GetProperty("id").GetInt64()));
		Assert.Equal("3", firstPage.Headers["X-Total"].ToString());
		Assert.Equal("1", firstPage.Headers["X-Page"].ToString());
		Assert.Equal("2", firstPage.Headers["X-Per-Page"].ToString());
		Assert.Equal("2", firstPage.Headers["X-Next-Page"].ToString());
		Assert.Equal("</api/v1/players?online=true&search=zqwalk&per_page=2&page=2>; rel=\"next\"", firstPage.Headers.Link.ToString());

		Answer secondPage = await List(s_playersRead, "?online=true&search=zqwalk&per_page=2&page=2");
		Assert.Equal(new long[] { 9343 }, secondPage.Body.GetProperty("players").EnumerateArray().Select(player => player.GetProperty("id").GetInt64()));
		Assert.Equal("3", secondPage.Headers["X-Total"].ToString());
		Assert.Equal("2", secondPage.Headers["X-Page"].ToString());
		Assert.Equal("", secondPage.Headers["X-Next-Page"].ToString());
		Assert.Equal("", secondPage.Headers.Link.ToString());
	}

	[Theory]
	[InlineData(ELobbyState.GAME_SETUP, PlayerActivity.Lobby)]
	[InlineData(ELobbyState.COUNTDOWN, PlayerActivity.Lobby)]
	[InlineData(ELobbyState.INGAME, PlayerActivity.Match)]
	[InlineData(ELobbyState.COMPLETE, PlayerActivity.Match)]
	public void TheActivityFollowsTheStateOfTheLobby(ELobbyState state, PlayerActivity activity)
	{
		UserSession session = new UserSession(9351, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0) { currentLobbyID = 935001 };
		Lobby lobby = LobbyOf(935001, 9351, "Open 2v2", state);
		Assert.Equal(state, lobby.State);

		OnlinePlayer view = OnlinePlayers.ViewOf(SomeMember(9351), [session], id => id == 935001 ? lobby : null)!;

		Assert.Equal(activity, view.Activity);
		Assert.Equal(LobbyType.Custom, view.LobbyType);
		// a public custom game is named in every state
		Assert.Equal("Open 2v2", view.LobbyName);
	}

	[Theory]
	[InlineData(ELobbyType.QuickMatch, ELobbyJoinability.Public, ELobbyState.GAME_SETUP)]
	[InlineData(ELobbyType.QuickMatch, ELobbyJoinability.Public, ELobbyState.COUNTDOWN)]
	[InlineData(ELobbyType.QuickMatch, ELobbyJoinability.Public, ELobbyState.INGAME)]
	[InlineData(ELobbyType.QuickMatch, ELobbyJoinability.Public, ELobbyState.COMPLETE)]
	[InlineData(ELobbyType.CustomGame, ELobbyJoinability.FriendsOnly, ELobbyState.GAME_SETUP)]
	[InlineData(ELobbyType.CustomGame, ELobbyJoinability.FriendsOnly, ELobbyState.COUNTDOWN)]
	[InlineData(ELobbyType.CustomGame, ELobbyJoinability.FriendsOnly, ELobbyState.INGAME)]
	[InlineData(ELobbyType.CustomGame, ELobbyJoinability.FriendsOnly, ELobbyState.COMPLETE)]
	public void AQuickMatchOrFriendsOnlyLobbyIsNeverNamed(ELobbyType type, ELobbyJoinability joinability, ELobbyState state)
	{
		UserSession session = new UserSession(9352, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0) { currentLobbyID = 935002 };
		Lobby lobby = LobbyOf(935002, 9352, "Secret name", state, type, joinability);
		Assert.Equal(state, lobby.State);
		Assert.False(RealtimeLobbies.IsNamePublic(lobby));
		Assert.False(RealtimeLobbies.IsPublicListed(lobby));

		OnlinePlayer view = OnlinePlayers.ViewOf(SomeMember(9352), [session], _ => lobby)!;

		Assert.Null(view.LobbyName);
		Assert.Equal(type == ELobbyType.QuickMatch ? LobbyType.QuickMatch : LobbyType.Custom, view.LobbyType);
		Assert.DoesNotContain("Secret name", JsonSerializer.Serialize(view, ApiResults.Json));
		Assert.DoesNotContain("lobby_name", JsonSerializer.Serialize(view, ApiResults.Json));
	}

	[Theory]
	[InlineData(ELobbyState.GAME_SETUP, true)]
	[InlineData(ELobbyState.COUNTDOWN, true)]
	[InlineData(ELobbyState.INGAME, false)]
	[InlineData(ELobbyState.COMPLETE, false)]
	public void TheLobbyListStillShowsOnlyOpenLobbiesWhileTheNameIsPublicInEveryState(ELobbyState state, bool listed)
	{
		Lobby open = LobbyOf(935003, 9353, "Open", state);
		Assert.Equal(listed, RealtimeLobbies.IsPublicListed(open));
		Assert.True(RealtimeLobbies.IsNamePublic(open));
		// the website's list also has the running match, and neither has a finished one
		Assert.Equal(state != ELobbyState.COMPLETE, RealtimeLobbies.IsListedForWebsite(open));
		Assert.False(RealtimeLobbies.IsListedForWebsite(LobbyOf(935003, 9353, "Open", state, ELobbyType.QuickMatch)));
		Assert.False(RealtimeLobbies.IsListedForWebsite(LobbyOf(935003, 9353, "Open", state, joinability: ELobbyJoinability.FriendsOnly)));

		Assert.False(RealtimeLobbies.IsPublicListed(LobbyOf(935003, 9353, "Open", state, ELobbyType.QuickMatch)));
		Assert.False(RealtimeLobbies.IsNamePublic(LobbyOf(935003, 9353, "Open", state, ELobbyType.QuickMatch)));
		Assert.False(RealtimeLobbies.IsPublicListed(LobbyOf(935003, 9353, "Open", state, joinability: ELobbyJoinability.FriendsOnly)));
		Assert.False(RealtimeLobbies.IsNamePublic(LobbyOf(935003, 9353, "Open", state, joinability: ELobbyJoinability.FriendsOnly)));
	}

	[Theory]
	[InlineData(ELobbyState.GAME_SETUP)]
	[InlineData(ELobbyState.INGAME)]
	public void TheNameFollowsTheVisibilityTheLobbyHasNow(ELobbyState state)
	{
		UserSession session = new UserSession(9358, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0) { currentLobbyID = 935008 };
		Lobby lobby = LobbyOf(935008, 9358, "Open 2v2", state);
		Assert.Equal("Open 2v2", OnlinePlayers.ViewOf(SomeMember(9358), [session], _ => lobby)!.LobbyName);

		lobby.UpdateJoinability(ELobbyJoinability.FriendsOnly);
		Assert.Null(OnlinePlayers.ViewOf(SomeMember(9358), [session], _ => lobby)!.LobbyName);

		lobby.UpdateJoinability(ELobbyJoinability.Public);
		Assert.Equal("Open 2v2", OnlinePlayers.ViewOf(SomeMember(9358), [session], _ => lobby)!.LobbyName);
	}

	[Fact]
	public void ASessionInALobbyWinsOverOneInTheMenus()
	{
		UserSession launcher = new UserSession(9354, EUserSessionType.GameLauncher, "genonline_launcher", "", "", 0, 0);
		UserSession chat = new UserSession(9354, EUserSessionType.ChatClient, "genonline_chat", "", "", 0, 0);
		UserSession game = new UserSession(9354, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0) { currentLobbyID = 935004 };
		Lobby lobby = LobbyOf(935004, 9354, "Open 2v2", ELobbyState.INGAME);

		Assert.Equal(PlayerActivity.Match, OnlinePlayers.ViewOf(SomeMember(9354), [launcher, chat, game], _ => lobby)!.Activity);
		Assert.Equal(PlayerActivity.Match, OnlinePlayers.ViewOf(SomeMember(9354), [game, launcher], _ => lobby)!.Activity);

		OnlinePlayer menus = OnlinePlayers.ViewOf(SomeMember(9354), [launcher, chat], _ => lobby)!;
		Assert.Equal(PlayerActivity.Menus, menus.Activity);
		Assert.Null(menus.LobbyType);
		Assert.Null(menus.LobbyName);
	}

	[Fact]
	public void ALobbyThatIsGoneStillCountsAsALobbyWithoutTypeOrName()
	{
		UserSession session = new UserSession(9355, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0) { currentLobbyID = 935005 };

		OnlinePlayer view = OnlinePlayers.ViewOf(SomeMember(9355), [session], _ => null)!;

		Assert.Equal(PlayerActivity.Lobby, view.Activity);
		Assert.Null(view.LobbyType);
		Assert.Null(view.LobbyName);
		Assert.Null(OnlinePlayers.ViewOf(SomeMember(9355), [], _ => null));
	}

	// a site that polls the list could log each player's play times from it, so it carries none
	[Fact]
	public void TheTokenViewSaysNotWhenAPlayerConnected()
	{
		UserSession earlier = new UserSession(9356, EUserSessionType.GameLauncher, "genonline_launcher", "", "", 0, 0);
		UserSession later = new UserSession(9356, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);

		string json = JsonSerializer.Serialize(OnlinePlayers.ViewOf(SomeMember(9356), [later, earlier], _ => null), ApiResults.Json);

		Assert.DoesNotContain("connected", json);
		Assert.Null(typeof(OnlinePlayer).GetProperty("ConnectedAt"));
	}

	[Fact]
	public void TheTokenViewKeepsEveryFieldOfTheMember()
	{
		Member member = ProbeServices.Cards.Of(9357, "Someone", ClientType.Launcher, 42) with { Clan = new ClanRef { Id = 5, Tag = "GO" }, Badges = ["admin"] };
		UserSession session = new UserSession(9357, EUserSessionType.GameLauncher, "genonline_launcher", "", "", 0, 0);

		JsonElement view = JsonSerializer.SerializeToElement(OnlinePlayers.ViewOf(member, [session], _ => null), ApiResults.Json);
		JsonElement plain = JsonSerializer.SerializeToElement(member, ApiResults.Json);

		foreach (JsonProperty property in plain.EnumerateObject())
		{
			Assert.Equal(property.Value.GetRawText(), view.GetProperty(property.Name).GetRawText());
		}
		Assert.Equal(KeysOf(plain).Concat(["activity"]), KeysOf(view));
	}

	private static string CallersOf(Type controller, string action)
	{
		MethodInfo method = controller.GetMethod(action)!;
		ControllerActionDescriptor descriptor = new ControllerActionDescriptor
		{
			ControllerTypeInfo = controller.GetTypeInfo(),
			MethodInfo = method,
			EndpointMetadata = controller.GetCustomAttributes(true).Concat(method.GetCustomAttributes(true)).ToList()
		};
		return ApiCallers.Of(descriptor).Describe("GET");
	}

	[Fact]
	public void TheDocumentNamesThePermissionOfEachTokenRoute()
	{
		Assert.Equal("Callers: an access token of a game client, chat client or launcher session, or a `gopat-` token with `players.read`.", CallersOf(typeof(PlayerListController), nameof(PlayerListController.List)));
		Assert.Equal("Callers: an access token of a game client, chat client or launcher session, or a `gopat-` token with `lobbies.read`.", CallersOf(typeof(LobbiesController), nameof(LobbiesController.List)));
		Assert.Equal("Callers: an access token of a game client, chat client or launcher session.", CallersOf(typeof(PlayersController), nameof(PlayersController.Get)));
		Assert.Equal("Callers: an access token of a game client, chat client or launcher session, or a `gopat-` token with `stats.read`.", CallersOf(typeof(PlayerStatsBatchController), nameof(PlayerStatsBatchController.GetStatsBatch)));

		MethodInfo list = typeof(PlayerListController).GetMethod(nameof(PlayerListController.List))!;
		Assert.Equal(typeof(OnlinePlayerListResponse), list.GetCustomAttribute<ApiAlternateResponseAttribute>()!.Type);
		Assert.Equal(typeof(PlayerListResponse), list.GetCustomAttribute<ProducesResponseTypeAttribute>()!.Type);
		ApiQueryParameterAttribute perPage = list.GetCustomAttributes<ApiQueryParameterAttribute>().Single(parameter => parameter.Name == "per_page");
		Assert.Equal(PlayerArgs.MaxOnlinePerPageWithToken, perPage.Maximum);
		Assert.Equal(1000, PlayerArgs.MaxOnlinePerPageWithToken);
		Assert.Equal("~/api/v1/players", list.GetCustomAttribute<HttpGetAttribute>()!.Template);
	}

	// The routes as the host serves them: routing, the policies of AuthPolicies.Register, then the controller.
	// The caller is set on the request, as the bearer schemes would leave it
	private sealed class Host
	{
		private readonly RequestDelegate m_pipeline;
		private readonly IServiceProvider m_services;

		public Host(params Lobby[] lobbies)
		{
			IConfiguration configuration = new ConfigurationBuilder().Build();
			LobbyManager lobbyManager = new LobbyManager(ProbeServices.NoRecords, null!, null!, null!, NullLogger<LobbyManager>.Instance, ProbeServices.Sessions, ProbeServices.Queue, null!, ProbeServices.Ratings, ProbeServices.LobbyClients, null!);
			var held = (ConcurrentDictionary<long, Lobby>)typeof(LobbyManager).GetField("m_dictLobbies", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobbyManager)!;
			foreach (Lobby lobby in lobbies)
			{
				held[lobby.LobbyID] = lobby;
			}

			ServiceCollection services = new();
			services.AddLogging();
			services.AddSingleton(configuration);
			var diagnostics = new DiagnosticListener(nameof(PlayerListTests));
			services.AddSingleton(diagnostics);
			services.AddSingleton<DiagnosticSource>(diagnostics);
			services.AddSingleton<IWebHostEnvironment>(new TestEnvironment());
			services.AddSingleton<IHostEnvironment>(sp => sp.GetRequiredService<IWebHostEnvironment>());
			services.AddSingleton<IDbContextFactory<AppDbContext>>(new NoDatabase());
			services.AddSingleton(ProbeServices.StaffRoleMap);
		services.AddIntegrations();
			GenOnlineService.Identity.AccountWiring.AddAccountSupport(services);
			services.AddSingleton(lobbyManager);
			services.AddApiAuthentication(signInCookie: false);
			services.AddRouting();
			services.AddSingleton(ProbeServices.Sessions);
			services.AddSingleton<PlayerPresence>();
			services.AddSingleton(ProbeServices.Queue);
			services.AddControllers().AddApplicationPart(typeof(PlayerListController).Assembly);
			services.AddAuthorization(AuthPolicies.Register);
			services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
			services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
			services.AddApiDocs(configuration);
			m_services = services.BuildServiceProvider();

			var app = new ApplicationBuilder(m_services);
			app.UseRouting();
			app.Use(RestSetup.StatusBodies);
			app.UseAuthorization();
			app.UseEndpoints(endpoints =>
			{
				endpoints.MapControllers();
				endpoints.MapApiDocs(configuration);
			});
			m_pipeline = app.Build();
		}

		public async Task<(int Status, string Body, IHeaderDictionary Headers)> Get(ClaimsPrincipal? user, string pathAndQuery)
		{
			using IServiceScope scope = m_services.CreateScope();
			DefaultHttpContext context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
			if (user != null)
			{
				context.User = user;
			}
			context.Request.Method = "GET";
			context.Request.Scheme = "https";
			context.Request.Host = new HostString("api.test");
			int query = pathAndQuery.IndexOf('?');
			context.Request.Path = query < 0 ? pathAndQuery : pathAndQuery.Substring(0, query);
			context.Request.QueryString = query < 0 ? QueryString.Empty : new QueryString(pathAndQuery.Substring(query));
			MemoryStream body = new MemoryStream();
			context.Response.Body = body;

			await m_pipeline(context);

			return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), context.Response.Headers);
		}

		private sealed class NoDatabase : IDbContextFactory<AppDbContext>
		{
			public AppDbContext CreateDbContext() => throw new InvalidOperationException("No route of these tests reads the database");
		}

		private sealed class TestEnvironment : IWebHostEnvironment
		{
			public string ApplicationName { get; set; } = typeof(PlayerListController).Assembly.GetName().Name!;
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
			public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
			public string EnvironmentName { get; set; } = Environments.Development;
			public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
			public string WebRootPath { get; set; } = AppContext.BaseDirectory;
		}
	}

	private static ClaimsPrincipal NumberedToken(long tokenID, string permission) =>
		new ClaimsPrincipal(new ClaimsIdentity([new Claim(TokenPrincipal.PermissionClaim, permission), new Claim(ApiTokenHandler.TokenIDClaim, tokenID.ToString(CultureInfo.InvariantCulture))], TokenPrincipal.AuthenticationType));

	[Fact]
	public void EveryMachineReadRouteCountsTheCallsOfAToken()
	{
		Assert.NotNull(typeof(LobbiesController).GetCustomAttribute<TokenRateLimitAttribute>());
		Assert.NotNull(typeof(PlayerListController).GetCustomAttribute<TokenRateLimitAttribute>());
		Assert.NotNull(typeof(PlayerStatsBatchController).GetCustomAttribute<TokenRateLimitAttribute>());
		foreach (string action in new[] { nameof(MatchesController.List), nameof(MatchesController.OfPlayer), nameof(MatchesController.Get) })
		{
			Assert.NotNull(typeof(MatchesController).GetMethod(action)!.GetCustomAttribute<TokenRateLimitAttribute>());
		}
		Assert.Equal(120, TokenRateLimitAttribute.Limiter.Units);
	}

	[Fact]
	public async Task ATokenGetsTheCallsOfOneMinuteAndASessionIsNeverCounted()
	{
		Host host = new Host();
		ClaimsPrincipal token = NumberedToken(937001, Permissions.LobbiesRead);
		for (int i = 0; i < TokenRateLimitAttribute.Limiter.Units; ++i)
		{
			Assert.Equal(StatusCodes.Status200OK, (await host.Get(token, "/api/v1/lobbies")).Status);
		}

		(int status, string body, IHeaderDictionary headers) = await host.Get(token, "/api/v1/lobbies");
		Assert.Equal(StatusCodes.Status429TooManyRequests, status);
		Assert.StartsWith("{\"error\":\"rate_limited\"", body);
		Assert.InRange(int.Parse(headers.RetryAfter.ToString(), CultureInfo.InvariantCulture), 1, 60);

		// another token has its own window
		Assert.Equal(StatusCodes.Status200OK, (await host.Get(NumberedToken(937002, Permissions.LobbiesRead), "/api/v1/lobbies")).Status);

		// and the sessions of players are never counted
		for (int i = 0; i <= TokenRateLimitAttribute.Limiter.Units; ++i)
		{
			Assert.Equal(StatusCodes.Status200OK, (await host.Get(Session(), "/api/v1/lobbies")).Status);
		}
	}

	[Fact]
	public async Task ThroughTheRoutesATokenReadsTheConnectedPlayersAndNothingElse()
	{
		using IDisposable hosting = AgreementGateTests.Connected(9361, "Zqroutea");
		using IDisposable other = AgreementGateTests.Connected(9362, "Zqrouteb");
		GameSessionOf(9361).currentLobbyID = 936001;
		GameSessionOf(9362).currentLobbyID = 936002;
		Host host = new Host(LobbyOf(936001, 9361, "Open 2v2", ELobbyState.GAME_SETUP), LobbyOf(936002, 9362, "Running game", ELobbyState.INGAME));

		(int status, string body, IHeaderDictionary headers) = await host.Get(s_playersRead, "/api/v1/players?online=true&search=zqroute&per_page=1000");
		Assert.Equal(200, status);
		Assert.Equal("2", headers["X-Total"].ToString());
		JsonElement players = JsonDocument.Parse(body).RootElement.GetProperty("players");
		Assert.Equal(2, players.GetArrayLength());
		Assert.Equal("lobby", players[0].GetProperty("activity").GetString());
		Assert.Equal("custom", players[0].GetProperty("lobby_type").GetString());
		Assert.Equal("Open 2v2", players[0].GetProperty("lobby_name").GetString());
		Assert.Equal("match", players[1].GetProperty("activity").GetString());
		Assert.Equal("custom", players[1].GetProperty("lobby_type").GetString());
		Assert.Equal("Running game", players[1].GetProperty("lobby_name").GetString());
		Assert.False(players[1].TryGetProperty("connected_at", out _));

		// the name search and every other route of a player answer the token as they did before
		foreach (string path in new[] { "/api/v1/players?search=zqroute", "/api/v1/players/9361", "/api/v1/players/9361/stats", "/api/v1/players/stats?ids=9361", "/api/v1/lobbies" })
		{
			(int refusedStatus, string refusedBody, _) = await host.Get(s_playersRead, path);
			Assert.True(refusedStatus == 403, $"{path}: {refusedStatus} {refusedBody}");
			Assert.Equal(Forbidden, refusedBody);
		}
		(int matchesStatus, string matchesBody, _) = await host.Get(s_playersRead, "/api/v1/players/9361/matches");
		Assert.Equal(403, matchesStatus);
		Assert.Equal("{\"error\":\"forbidden\",\"params\":{\"permission\":\"match_history.read\"}}", matchesBody);

		// a token without players.read gets the refusal every token got
		foreach (ClaimsPrincipal caller in new[] { Token(), Token(Permissions.LobbiesRead), Token(Permissions.MatchHistoryRead, Permissions.ModerationBan) })
		{
			(int refusedStatus, string refusedBody, _) = await host.Get(caller, "/api/v1/players?online=true&search=zqroute");
			Assert.Equal(403, refusedStatus);
			Assert.Equal(Forbidden, refusedBody);
		}

		// a session reads what it always read, and the lobby list still answers its own token
		(int sessionStatus, string sessionBody, _) = await host.Get(Session(), "/api/v1/players?online=true&search=zqroute");
		Assert.Equal(200, sessionStatus);
		Assert.Equal("{\"players\":[{\"id\":9361,\"name\":\"Zqroutea\",\"tag\":\"0001\",\"badges\":[],\"client\":\"game\"},{\"id\":9362,\"name\":\"Zqrouteb\",\"tag\":\"0001\",\"badges\":[],\"client\":\"game\"}]}", sessionBody);
		Assert.Equal(400, (await host.Get(Session(), "/api/v1/players?online=true&per_page=1000")).Status);
		(int lobbiesStatus, string lobbiesBody, _) = await host.Get(Token(Permissions.LobbiesRead), "/api/v1/lobbies");
		Assert.Equal(200, lobbiesStatus);
		// the website's lobby list also shows the running match, which its state tells apart
		JsonElement[] listed = JsonDocument.Parse(lobbiesBody).RootElement.GetProperty("lobbies").EnumerateArray().ToArray();
		Assert.Equal(["Open 2v2", "Running game"], listed.Select(lobby => lobby.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
		Assert.Equal("in_game", listed.Single(lobby => lobby.GetProperty("name").GetString() == "Running game").GetProperty("state").GetString());
		Assert.Equal("setup", listed.Single(lobby => lobby.GetProperty("name").GetString() == "Open 2v2").GetProperty("state").GetString());
		// a player's lobby list keeps only lobbies one can join
		(int playerLobbiesStatus, string playerLobbiesBody, _) = await host.Get(Session(), "/api/v1/lobbies");
		Assert.Equal(200, playerLobbiesStatus);
		Assert.DoesNotContain("Running game", playerLobbiesBody);
	}

	[Fact]
	public async Task TheDocumentDescribesBothAnswersOfTheList()
	{
		(int status, string body, _) = await new Host().Get(null, "/api/openapi/v1.json");
		Assert.Equal(200, status);
		JsonElement document = JsonDocument.Parse(body).RootElement;
		JsonElement list = document.GetProperty("paths").GetProperty("/api/v1/players").GetProperty("get");

		Assert.Equal(["Players"], list.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
		string description = list.GetProperty("description").GetString()!;
		Assert.Contains("or a `gopat-` token with `players.read`.", description);
		Assert.Contains("`online=true` is required", description);
		Assert.Contains("`lobby_name` when the lobby is a custom game that is not friends-only (also while its match runs; never for quick match)", description);
		Assert.Contains(list.GetProperty("security").EnumerateArray(), requirement => requirement.TryGetProperty("personal_access_token", out _));

		// an empty list is a valid answer of both kinds, so the contract says anyOf: oneOf would refuse it
		JsonElement listed = list.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
		Assert.False(listed.TryGetProperty("oneOf", out _));
		JsonElement[] answers = listed.GetProperty("anyOf").EnumerateArray().ToArray();
		Assert.Equal(["#/components/schemas/PlayerListResponse", "#/components/schemas/OnlinePlayerListResponse"], answers.Select(answer => answer.GetProperty("$ref").GetString()));

		JsonElement schemas = document.GetProperty("components").GetProperty("schemas");
		JsonElement player = schemas.GetProperty("OnlinePlayerListResponse").GetProperty("properties").GetProperty("players").GetProperty("items").GetProperty("properties");
		Assert.Equal(["id", "name", "tag", "badges", "client", "clan", "activity", "lobby_type", "lobby_name"], player.EnumerateObject().Select(property => property.Name));
		Assert.Equal(["menus", "lobby", "match"], player.GetProperty("activity").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
		Assert.Equal(["custom", "quick_match"], player.GetProperty("lobby_type").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
		// the answer of a session is the member it always was
		Assert.Equal("#/components/schemas/Member", schemas.GetProperty("PlayerListResponse").GetProperty("properties").GetProperty("players").GetProperty("items").GetProperty("$ref").GetString());
		Assert.Equal(["id", "name", "tag", "badges", "client", "status", "clan"], schemas.GetProperty("Member").GetProperty("properties").EnumerateObject().Select(property => property.Name));

		JsonElement perPage = list.GetProperty("parameters").EnumerateArray().Single(parameter => parameter.GetProperty("name").GetString() == "per_page");
		Assert.Equal(1000, perPage.GetProperty("schema").GetProperty("maximum").GetInt32());

		// the other routes say what they said
		JsonElement paths = document.GetProperty("paths");
		Assert.Contains("or a `gopat-` token with `lobbies.read`.", paths.GetProperty("/api/v1/lobbies").GetProperty("get").GetProperty("description").GetString());
		JsonElement profile = paths.GetProperty("/api/v1/players/{userID}").GetProperty("get");
		Assert.Equal(["Players"], profile.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
		Assert.DoesNotContain("gopat", profile.GetProperty("description").GetString());
		Assert.DoesNotContain(profile.GetProperty("security").EnumerateArray(), requirement => requirement.TryGetProperty("personal_access_token", out _));
	}
}
