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
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class PasskeyStoreTests
{
	private static UserPasskeyInfo Passkey(byte id, string name, uint signCount = 0) => new([id, 2, 3], [9, 9], new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), signCount,
		["internal", "hybrid"], true, true, false, [1], [2]) { Name = name };

	private static async Task<User> AddUser(ProbeDatabase probe, string name)
	{
		await using AppDbContext db = probe.Open();
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, NameKey = name, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task PasskeysRoundTripPerUser(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var store = new GoUserStore(new ProbeFactory(probe), new EphemeralDataProtectionProvider(), ProbeServices.AccountSupport(probe), ProbeServices.UserRows, new GenOnlineService.Names.DisplayNameRepository());
		User first = await AddUser(probe, "First");
		User second = await AddUser(probe, "Second");

		await store.AddOrUpdatePasskeyAsync(first, Passkey(1, "Laptop"), CancellationToken.None);
		await store.AddOrUpdatePasskeyAsync(second, Passkey(2, "Phone"), CancellationToken.None);

		IList<UserPasskeyInfo> mine = await store.GetPasskeysAsync(first, CancellationToken.None);
		UserPasskeyInfo stored = Assert.Single(mine);
		Assert.Equal("Laptop", stored.Name);
		Assert.Equal(new byte[] { 1, 2, 3 }, stored.CredentialId);
		Assert.Equal(new byte[] { 9, 9 }, stored.PublicKey);
		Assert.Equal(new[] { "internal", "hybrid" }, stored.Transports);
		Assert.True(stored.IsUserVerified);
		Assert.True(stored.IsBackupEligible);
		Assert.False(stored.IsBackedUp);
		Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), stored.CreatedAt);

		Assert.Equal(first.ID, (await store.FindByPasskeyIdAsync([1, 2, 3], CancellationToken.None))!.ID);
		Assert.Null(await store.FindPasskeyAsync(first, [2, 2, 3], CancellationToken.None));
		Assert.Null(await store.FindByPasskeyIdAsync([7, 7], CancellationToken.None));

		await store.AddOrUpdatePasskeyAsync(first, Passkey(1, "Laptop", signCount: 5), CancellationToken.None);
		Assert.Equal(5u, Assert.Single(await store.GetPasskeysAsync(first, CancellationToken.None)).SignCount);

		await store.RemovePasskeyAsync(first, [2, 2, 3], CancellationToken.None);
		Assert.Single(await store.GetPasskeysAsync(second, CancellationToken.None));
		await store.RemovePasskeyAsync(first, [1, 2, 3], CancellationToken.None);
		Assert.Empty(await store.GetPasskeysAsync(first, CancellationToken.None));
		Assert.Single(await store.GetPasskeysAsync(second, CancellationToken.None));
	}
}
