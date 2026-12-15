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
		Database.StaffPlayerLookup found = await Database.StaffPlayerLists.LookupAsync(db, "tAnK", antiCheat: false, now, 8);
		Assert.Equal(["Tank", "TankBuster", "Tanker", "BigTank", "SuperTank"], Names(found));
		Assert.False(found.MoreNamed);
		Assert.Null(found.ByID);

		found = await Database.StaffPlayerLists.LookupAsync(db, "ank", antiCheat: false, now, 8);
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

		Database.StaffPlayerLookup found = await Database.StaffPlayerLists.LookupAsync(db, "tank", antiCheat: false, now, 4);
		Assert.Equal(["Tank", "TankBuster", "Tanker", "BigTank"], Names(found));
		Assert.True(found.MoreNamed);

		// a full list of prefix hits skips the second part
		found = await Database.StaffPlayerLists.LookupAsync(db, "tank", antiCheat: false, now, 2);
		Assert.Equal(["Tank", "TankBuster"], Names(found));
		Assert.True(found.MoreNamed);

		found = await Database.StaffPlayerLists.LookupAsync(db, "tank", antiCheat: false, now, 5);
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

		Assert.Equal(["Tank", "TankBuster", "Tanker"], Names(await Database.StaffPlayerLists.LookupAsync(db, "ta", antiCheat: false, now, 8)));
		Assert.Empty(Names(await Database.StaffPlayerLists.LookupAsync(db, "an", antiCheat: false, now, 8)));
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
		Assert.Equal(["SuperTank"], Names(await Database.StaffPlayerLists.LookupAsync(db, $"tank#{super.NameTag}", antiCheat: false, now, 8)));
		Assert.Empty(Names(await Database.StaffPlayerLists.LookupAsync(db, $"tanker#{super.NameTag}", antiCheat: false, now, 8)));

		// a number is a part of a name too, next to the account id lookup; the account with the typed id shows once, as the id
		// hit, even when its own name holds the number
		var numbered = new User { ID = 900123, Username = "Player900123", UsernameNormalized = NameNormalizer.Normalize("Player900123"), NameTag = 4999, CreatedAt = now, UpdatedAt = now };
		var other = new User { ID = 900124, Username = "Fan900123", UsernameNormalized = NameNormalizer.Normalize("Fan900123"), NameTag = 4998, CreatedAt = now, UpdatedAt = now };
		db.Users.AddRange(numbered, other);
		await db.SaveChangesAsync();
		Database.StaffPlayerLookup found = await Database.StaffPlayerLists.LookupAsync(db, "0012", antiCheat: false, now, 8);
		Assert.Null(found.ByID);
		Assert.Equal(["Fan900123", "Player900123"], Names(found));

		found = await Database.StaffPlayerLists.LookupAsync(db, "900123", antiCheat: false, now, 8);
		Assert.Equal(numbered.ID, found.ByID?.ID);
		Assert.Equal(["Fan900123"], Names(found));
		Assert.True(found.Facts.ContainsKey(numbered.ID));
	}
}
