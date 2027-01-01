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

using GenOnlineService.Rest;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class StaffLookupTests
{
	private static readonly string[] s_names = ["Tank", "Tanker", "TankBuster", "BigTank", "SuperTank", "Other"];

	private static async Task<Dictionary<string, User>> Seed(AppDbContext db)
	{
		DateTime now = DateTime.UtcNow;
		var users = new Dictionary<string, User>();
		int tag = 4001;
		foreach (string name in s_names)
		{
			users[name] = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag++, CreatedAt = now, UpdatedAt = now };
		}
		db.Users.AddRange(users.Values);
		await db.SaveChangesAsync();
		return users;
	}

	private static string[] Names(Database.StaffPlayerLookup found) => found.Named.Select(r => r.Name).ToArray();

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task NamesThatStartWithTheTermComeBeforeNamesThatHoldIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db);
		DateTime now = DateTime.UtcNow;

		// ignoring case, each part in name order
		Database.StaffPlayerLookup found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "tAnK", antiCheat: false, now, 8);
		Assert.Equal(["Tank", "TankBuster", "Tanker", "BigTank", "SuperTank"], Names(found));
		Assert.False(found.MoreNamed);
		Assert.Null(found.ByID);

		found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "ank", antiCheat: false, now, 8);
		Assert.Equal(["BigTank", "SuperTank", "Tank", "TankBuster", "Tanker"], Names(found));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheCapCountsBothPartsAndSaysWhenMoreMatch(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db);
		DateTime now = DateTime.UtcNow;

		Database.StaffPlayerLookup found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "tank", antiCheat: false, now, 4);
		Assert.Equal(["Tank", "TankBuster", "Tanker", "BigTank"], Names(found));
		Assert.True(found.MoreNamed);

		// a full list of prefix hits skips the second part
		found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "tank", antiCheat: false, now, 2);
		Assert.Equal(["Tank", "TankBuster"], Names(found));
		Assert.True(found.MoreNamed);

		found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "tank", antiCheat: false, now, 5);
		Assert.Equal(5, found.Named.Count);
		Assert.False(found.MoreNamed);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AShortTermOnlyMatchesTheStartOfAName(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db);
		DateTime now = DateTime.UtcNow;

		Assert.Equal(["Tank", "TankBuster", "Tanker"], Names(await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "ta", antiCheat: false, now, 8)));
		Assert.Empty(Names(await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "an", antiCheat: false, now, 8)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATagNarrowsBothPartsAndANumberIsAnIdAndAPartOfAName(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Dictionary<string, User> users = await Seed(db);
		DateTime now = DateTime.UtcNow;

		User super = users["SuperTank"];
		Assert.Equal(["SuperTank"], Names(await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, $"tank#{super.NameTag}", antiCheat: false, now, 8)));
		Assert.Empty(Names(await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, $"tanker#{super.NameTag}", antiCheat: false, now, 8)));

		// a number is a part of a name too, next to the account id lookup; the account with the typed id shows once, as the id
		// hit, even when its own name holds the number
		var numbered = new User { ID = 900123, Username = "Player900123", UsernameNormalized = NameNormalizer.Normalize("Player900123"), NameTag = 4999, CreatedAt = now, UpdatedAt = now };
		var other = new User { ID = 900124, Username = "Fan900123", UsernameNormalized = NameNormalizer.Normalize("Fan900123"), NameTag = 4998, CreatedAt = now, UpdatedAt = now };
		db.Users.AddRange(numbered, other);
		await db.SaveChangesAsync();
		Database.StaffPlayerLookup found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "0012", antiCheat: false, now, 8);
		Assert.Null(found.ByID);
		Assert.Equal(["Fan900123", "Player900123"], Names(found));

		found = await new StaffPlayerRepository(ProbeServices.StaffRoleMap).LookupAsync(db, "900123", antiCheat: false, now, 8);
		Assert.Equal(numbered.ID, found.ByID?.ID);
		Assert.Equal(["Fan900123"], Names(found));
		Assert.True(found.Facts.ContainsKey(numbered.ID));
	}

	// The suggestions end in a row that opens the player list's search, so a name the list rejects gets no suggestions
	[Fact]
	public void ATermIsAsLongAsTheListsSearchTakesAndOnlyATagComesOnTop()
	{
		string longest = new string('a', StaffPlayerActions.MaxSearchLength);
		Assert.Equal(longest, StaffLookupActions.ReadTerm(longest).Term);
		Assert.Equal(longest, StaffPlayerActions.ReadSearch(longest).Search);
		Assert.Equal(longest, StaffLookupActions.ReadTerm("  " + longest + " ").Term);

		Assert.Equal(ErrorCodes.InvalidArgument, StaffLookupActions.ReadTerm(longest + "a").Failure?.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffPlayerActions.ReadSearch(longest + "a").Failure?.Code);

		Assert.Equal(longest + "#1", StaffLookupActions.ReadTerm(longest + "#1").Term);
		Assert.Equal(longest + "#1234", StaffLookupActions.ReadTerm(longest + "#1234").Term);
		// the list takes the same terms, so the row that opens it from the suggestions never leads to a refusal
		Assert.Equal(longest + "#1234", StaffPlayerActions.ReadSearch(longest + "#1234").Search);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffPlayerActions.ReadSearch(longest + "a#1234").Failure?.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffPlayerActions.ReadSearch(longest + "#12345").Failure?.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffLookupActions.ReadTerm(longest + "a#1234").Failure?.Code);
		// not a tag, so all of it is the name
		Assert.Equal(ErrorCodes.InvalidArgument, StaffLookupActions.ReadTerm(longest + "#12345").Failure?.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffLookupActions.ReadTerm(longest + "#").Failure?.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, StaffLookupActions.ReadTerm(longest + "#tag").Failure?.Code);
	}

	[Fact]
	public void ATermNeedsTwoCharactersUnlessItIsAnId()
	{
		Assert.Equal("ab", StaffLookupActions.ReadTerm(" ab ").Term);
		Assert.Equal("7", StaffLookupActions.ReadTerm("7").Term);
		foreach (string? term in new string?[] { null, "", "  ", "a", " a ", "0", "#" })
		{
			(string? read, Failure? failure) = StaffLookupActions.ReadTerm(term);
			Assert.Null(read);
			Assert.Equal(ErrorCodes.InvalidArgument, failure?.Code);
		}
	}
}

// The route itself, through the pipeline with a sign-in cookie
[Collection(AdminAreaCollection.Name)]
public class StaffLookupRouteTests
{
	private const string Route = "/api/v1/admin/lookup";

	private static string Lookup(string term) => Route + "?query=" + Uri.EscapeDataString(term);

	private static string Search(string term) => "/api/v1/players/search?query=" + Uri.EscapeDataString(term);

	private static async Task<(AdminBrowser Browser, User User)> Staff(ProbeDatabase probe, string name, string role)
	{
		string email = name.ToLowerInvariant() + "@example.org";
		var browser = new AdminBrowser(probe);
		await browser.SignUp(name, email);
		return (browser, await AdminArea.Grant(probe, email, role));
	}

	private static string[] Names(PageResponse response) =>
		JsonDocument.Parse(response.Body).RootElement.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray();

	private static void AssertInvalidQuery(PageResponse response)
	{
		Assert.Equal(400, response.Status);
		Assert.Equal(ErrorCodes.InvalidArgument, AdminArea.ErrorOf(response));
		Assert.Equal("query", JsonDocument.Parse(response.Body).RootElement.GetProperty("params").GetProperty("field").GetString());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATermThatIsTooShortOrTooLongIsInvalid(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser moderator, User warden) = await Staff(probe, "Warden", StaffRoles.Moderator);

		AssertInvalidQuery(await moderator.Get(Route));
		AssertInvalidQuery(await moderator.Get(Lookup("")));
		AssertInvalidQuery(await moderator.Get(Lookup("w")));
		AssertInvalidQuery(await moderator.Get(Lookup(" w ")));
		AssertInvalidQuery(await moderator.Get(Lookup(new string('w', StaffPlayerActions.MaxSearchLength + 1))));
		AssertInvalidQuery(await moderator.Get(Lookup(new string('w', 200))));

		// two characters are a name, one digit is an id
		PageResponse named = await moderator.Get(Lookup("wa"));
		Assert.Equal(200, named.Status);
		Assert.Equal(["Warden"], Names(named));
		PageResponse byID = await moderator.Get(Lookup(warden.ID.ToString(CultureInfo.InvariantCulture)));
		Assert.Equal(200, byID.Status);
		Assert.Equal("Warden", JsonDocument.Parse(byID.Body).RootElement.GetProperty("id_player").GetProperty("name").GetString());
	}

	// A longer name gets no suggestions, as their last row opens the player list's search, which rejects it
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ANameIsAsLongAsThePlayerListTakesAndATagComesOnTop(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser moderator, _) = await Staff(probe, "Warden", StaffRoles.Moderator);
		string longest = "Longest" + new string('x', StaffPlayerActions.MaxSearchLength - 7);
		Assert.Equal(User.UsernameMaxLength, longest.Length);
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext db = probe.Open())
		{
			db.Users.Add(new User { Username = longest, UsernameNormalized = NameNormalizer.Normalize(longest), NameTag = 4001, CreatedAt = now, UpdatedAt = now });
			await db.SaveChangesAsync();
		}

		PageResponse found = await moderator.Get(Lookup(longest));
		Assert.Equal(200, found.Status);
		Assert.Equal([longest], Names(found));
		Assert.Equal(200, (await moderator.Get(Search(longest))).Status);

		AssertInvalidQuery(await moderator.Get(Lookup(longest + "x")));
		AssertInvalidQuery(await moderator.Get(Search(longest + "x")));

		PageResponse tagged = await moderator.Get(Lookup(longest + "#4001"));
		Assert.Equal(200, tagged.Status);
		Assert.Equal([longest], Names(tagged));
		Assert.Empty(Names(await moderator.Get(Lookup(longest + "#4002"))));
		Assert.Equal(200, (await moderator.Get(Search(longest + "#4001"))).Status);
		AssertInvalidQuery(await moderator.Get(Search(longest + "x#4001")));
		AssertInvalidQuery(await moderator.Get(Lookup(longest + "x#4001")));
		AssertInvalidQuery(await moderator.Get(Lookup(longest + "#40011")));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ACallerWhoUsedUpTheMinuteIsToldWhenToRetry(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser moderator, User warden) = await Staff(probe, "Warden", StaffRoles.Moderator);
		(AdminBrowser admin, _) = await Staff(probe, "Chief", StaffRoles.Admin);

		// The limiter is one for the process and every probe database numbers its accounts from the start, so this account's
		// window is emptied before and after: no other test meets a caller that is used up, or one that is partly used here
		KeyedRateLimiter limiter = StaffLookupActions.Limiter;
		string key = KeyedRateLimiter.KeyOf(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, warden.ID.ToString(CultureInfo.InvariantCulture))], "probe")));
		Forget(key);
		try
		{
			// all but one unit of the minute, so the route's own count is what reaches the limit
			Assert.True(limiter.TryConsume(key, limiter.Units - 1, DateTime.UtcNow, out _));
			Assert.Equal(200, (await moderator.Get(Lookup("wa"))).Status);

			PageResponse refused = await moderator.Get(Lookup("wa"));
			Assert.Equal(429, refused.Status);
			Assert.Equal(ErrorCodes.RateLimited, AdminArea.ErrorOf(refused));
			long retryAfterMs = JsonDocument.Parse(refused.Body).RootElement.GetProperty("params").GetProperty("retry_after_ms").GetInt64();
			Assert.InRange(retryAfterMs, 1, 60_000);

			// the limit is per caller
			Assert.Equal(200, (await admin.Get(Lookup("wa"))).Status);
			Assert.Equal(429, (await moderator.Get(Lookup("wa"))).Status);
		}
		finally
		{
			Forget(key);
		}
		Assert.Equal(200, (await moderator.Get(Lookup("wa"))).Status);
	}

	// a call for no units at the end of time drops every call the limiter remembers for the key
	private static void Forget(string key) => StaffLookupActions.Limiter.TryConsume(key, 0, DateTime.MaxValue, out _);
}
