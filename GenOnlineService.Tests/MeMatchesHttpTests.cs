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

using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;
using static GenOnlineService.Tests.MatchesLegacyHttpTests;

namespace GenOnlineService.Tests;

public class MeMatchesHttpTests
{
	private const long Me = 5, Other = 6;

	private static async Task<(int Status, JsonElement Body)> Get(ProbeDatabase probe, string query, long me = Me)
	{
		DefaultHttpContext http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, me.ToString())], "test")) };
		http.Request.QueryString = new QueryString(query);
		return Read(await new MeMatchesController(ProbeServices.MatchReads(new OneContextFactory(probe))) { ControllerContext = new ControllerContext { HttpContext = http } }.List());
	}

	internal static void Seed(AppDbContext db, long me, long other)
	{
		for (long id = 1; id <= 5; ++id)
		{
			MatchSeed.Add(db, id, MatchSeed.Origin.AddMinutes(id), players: [new SeedPlayer(other, Side: 2, Result: MatchResults.Loss), new SeedPlayer(me, Side: 3)]);
		}
		MatchSeed.Add(db, 6, MatchSeed.Origin.AddMinutes(6), players: [new SeedPlayer(other), new SeedPlayer(other + 1)]);
		db.Matches.Add(new Match { Id = 7, Name = "running", MapName = "Tournament Desert", StartedAt = MatchSeed.Origin.AddMinutes(7) });
		db.MatchPlayers.Add(new MatchPlayer { MatchId = 7, Slot = 0, UserId = me, Side = 3 });
	}

	private static async Task<ProbeDatabase?> Seeded(string provider)
	{
		ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return null;
		await using AppDbContext db = probe.Open();
		db.Users.Add(new User { ID = Me, Username = "five", UsernameNormalized = "five", NameTag = 42, CreatedAt = MatchSeed.Origin, UpdatedAt = MatchSeed.Origin });
		Seed(db, Me, Other);
		await db.SaveChangesAsync();
		return probe;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheCallerPagesTheirOwnFinishedMatchesNewestFirst(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;

		(int status, JsonElement all) = await Get(probe, "");
		Assert.Equal(200, status);
		Assert.Equal(new long[] { 5, 4, 3, 2, 1 }, IdsOf(all));
		Assert.False(all.TryGetProperty("next_cursor", out _));
		JsonElement newest = all.GetProperty("matches")[0];
		Assert.Equal((3, "win"), (newest.GetProperty("side").GetInt32(), newest.GetProperty("result").GetString()));
		Assert.Equal(["loss", "win"], newest.GetProperty("players").EnumerateArray().Select(player => player.GetProperty("result").GetString()));
		Assert.Equal("0042", newest.GetProperty("players")[1].GetProperty("tag").GetString());

		List<long[]> pages = new();
		string? query = "?per_page=2";
		while (query != null && pages.Count < 10)
		{
			(_, JsonElement page) = await Get(probe, query);
			pages.Add(IdsOf(page));
			query = page.TryGetProperty("next_cursor", out JsonElement next) ? $"?per_page=2&cursor={next.GetString()}" : null;
		}
		Assert.Equal([[5, 4], [3, 2], [1]], pages);

		Assert.Equal(new long[] { 6, 5, 4, 3, 2, 1 }, IdsOf((await Get(probe, "", Other)).Body));
		Assert.Empty(IdsOf((await Get(probe, "", 99)).Body));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task NoParameterOpensTheMatchesOfAnotherPlayer(string provider)
	{
		await using ProbeDatabase? probe = await Seeded(provider);
		if (probe == null) return;
		string foreign = (await Get(probe, "?per_page=1", Other)).Body.GetProperty("next_cursor").GetString()!;
		string global = MatchFeedArgs.Encode(new MatchFeedQuery(new MatchFeedFilter(), MatchFeedSort.FinishedAt, true, 20), new MatchFeedKey(MatchSeed.Origin.AddHours(1), 99), false);
		string second = MatchFeedArgs.Encode(new MatchFeedQuery(new MatchFeedFilter { Players = [Other, Me] }, MatchFeedSort.Id, true, 20), new MatchFeedKey(default, 99), false);

		// cursors of the caller that this route never gives out: the partner routes share the format, and anyone can write one
		MatchFeedQuery own = new MatchFeedQuery(new MatchFeedFilter { Players = [Me] }, MatchFeedSort.FinishedAt, true, 20);
		MatchFeedKey key = new MatchFeedKey(MatchSeed.Origin.AddHours(1), 99);
		string Own(MatchFeedQuery query, bool backward = false) => "?cursor=" + MatchFeedArgs.Encode(query, key, backward);
		Assert.Equal(200, (await Get(probe, Own(own))).Status);

		foreach ((string query, string code, string? parameter) in new (string, string, string?)[]
		{
			(Own(own with { Filter = new MatchFeedFilter { Players = [Me, Other] } }), "invalid_cursor", null),
			(Own(own with { Filter = new MatchFeedFilter { Players = [Me], Result = MatchResults.Win } }), "invalid_cursor", null),
			(Own(own with { Sort = MatchFeedSort.Id }), "invalid_cursor", null),
			(Own(own with { Descending = false }), "invalid_cursor", null),
			(Own(own, backward: true), "invalid_cursor", null),
			("?cursor=" + foreign, "invalid_cursor", null),
			("?cursor=" + global, "invalid_cursor", null),
			("?cursor=" + second, "invalid_cursor", null),
			("?player=6", "unknown_parameter", "player"),
			("?user_id=6", "unknown_parameter", "user_id"),
			("?sort=id", "unknown_parameter", "sort"),
			("?result=win", "unknown_parameter", "result"),
			("?per_page=0", "invalid_argument", null),
			("?per_page=51", "invalid_argument", null)
		})
		{
			(int status, JsonElement body) = await Get(probe, query);
			Assert.True(status == 400 && body.GetProperty("error").GetString() == code, $"{query}: {status} {body}");
			if (parameter != null)
			{
				Assert.Equal(parameter, body.GetProperty("params").GetProperty("parameter").GetString());
			}
		}
		Assert.Equal(200, (await Get(probe, "?per_page=50")).Status);
	}

	[Fact]
	public void TheRouteTakesTheSignInOfThePlayerOnly()
	{
		MethodInfo list = typeof(MeMatchesController).GetMethod(nameof(MeMatchesController.List))!;
		Assert.Equal("GET ~/api/v1/me/matches", list.GetCustomAttributes<HttpMethodAttribute>().Select(a => a.HttpMethods.Single() + " " + a.Template).Single());
		AuthorizeAttribute authorize = typeof(MeMatchesController).GetCustomAttributes<AuthorizeAttribute>().Concat(list.GetCustomAttributes<AuthorizeAttribute>()).Single();
		Assert.Equal((SessionTokenHandler.SchemeName, RealtimeAdmission.Roles, null), (authorize.AuthenticationSchemes, authorize.Roles, authorize.Policy));

		Assert.Equal(["cursor", "per_page"], list.GetCustomAttributes<ApiQueryParameterAttribute>().Select(parameter => parameter.Name).Order());
		string callers = ApiCallers.Of(new ControllerActionDescriptor
		{
			ControllerTypeInfo = typeof(MeMatchesController).GetTypeInfo(), MethodInfo = list,
			EndpointMetadata = typeof(MeMatchesController).GetCustomAttributes(true).Concat(list.GetCustomAttributes(true)).ToList()
		}).Describe("GET");
		Assert.Equal("Callers: an access token of a game client, chat client or launcher session.", callers);
	}
}

// Real tokens through the real sign-in schemes
[Collection(AdminAreaCollection.Name)]
public class MeMatchesSignInTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAPlayerSignInReadsTheListAndNoIntegrationToken(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser game, User user) = await AccountSupportTests.GamePlayerAsync(probe, "Historian");
		await using (AppDbContext db = probe.Open())
		{
			MeMatchesHttpTests.Seed(db, user.ID, user.ID + 100);
			await db.SaveChangesAsync();
		}
		(string access, _) = await AccountSupportTests.GameSignIn(game);

		PageResponse mine = await game.Get("/api/v1/me/matches?per_page=2", new() { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" });
		Assert.Equal(200, mine.Status);
		Assert.Equal(new long[] { 5, 4 }, IdsOf(JsonDocument.Parse(mine.Body).RootElement));

		// an app never holds the game scope: its sign-in names the player and opens no matches
		(string app, _) = await AccountSupportTests.GameSignIn(game, "community_site", "openid%20offline_access");
		Dictionary<string, string> appToken = new() { ["Authorization"] = "Bearer " + app, ["Cookie"] = "" };
		Assert.Equal(200, (await game.Get("/api/v1/me/reports", appToken)).Status);
		Assert.Equal(403, (await game.Get("/api/v1/me/matches", appToken)).Status);

		// the token is good: it reads the partner route, and still not this one, with the player's own sign-in cookie or without
		Dictionary<string, string> token = await AccountSupportTests.ServiceToken(probe, Permissions.MatchHistoryRead);
		AdminBrowser partner = new AdminBrowser(probe);
		Assert.Equal(200, (await partner.Get("/api/v1/matches", token)).Status);
		Assert.Equal(401, (await partner.Get("/api/v1/me/matches", token)).Status);
		Assert.Equal(401, (await game.Get("/api/v1/me/matches", token)).Status);

		Assert.Equal(401, (await game.Get("/api/v1/me/matches")).Status);
		Assert.Equal(401, (await partner.Get("/api/v1/me/matches")).Status);
		// the player's sign-in opens none of the partner routes
		Assert.Equal(403, (await game.Get($"/api/v1/players/{user.ID}/matches", new() { ["Authorization"] = "Bearer " + access, ["Cookie"] = "" })).Status);
	}
}
