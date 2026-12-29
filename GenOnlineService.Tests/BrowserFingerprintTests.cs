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

using Database;
using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Xunit;

namespace GenOnlineService.Tests;

// A browser fingerprint recorded at a provider sign-in, and found again on the investigate page
public class BrowserFingerprintTests
{
	private const string VisitorId = "0123456789abcdef0123456789abcdef";

	private sealed class ProbeFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static readonly UpstreamProviderSettings s_discord = new() { Name = "discord", Kind = ProviderKind.Discord };

	private static ClaimsPrincipal Discord(string subject)
		=> new(new ClaimsIdentity([new Claim(OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject, subject), new Claim("global_name", "Player" + subject)], "test"));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AProviderSignInRecordsTheVisitorIdItCarried(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var upstream = new UpstreamAccounts(new ProbeFactory(probe), ProbeServices.UserRows, new GenOnlineService.Names.DisplayNameRepository(), ProbeServices.Evasion(new ProbeFactory(probe)), ProbeServices.DeviceRows);

		UpstreamSignInResult first = await upstream.SignIn(s_discord, Discord("1001"), VisitorId.ToUpperInvariant());
		Assert.NotNull(first.User);
		UpstreamSignInResult none = await upstream.SignIn(s_discord, Discord("1002"), null);
		UpstreamSignInResult junk = await upstream.SignIn(s_discord, Discord("1003"), "not a visitor id");

		await using AppDbContext db = probe.Open();
		Device recorded = Assert.Single(await db.Devices.AsNoTracking().Where(d => d.UserID == first.User!.ID && d.Kind == DeviceKinds.BrowserFingerprint).ToListAsync());
		Assert.Equal(DeviceHasher.HashRaw(VisitorId), recorded.ValueHmac);
		Assert.False(await db.Devices.AnyAsync(d => d.UserID == none.User!.ID || d.UserID == junk.User!.ID));

		// the same browser on a second sign-in of the account keeps one row
		await upstream.SignIn(s_discord, Discord("1001"), VisitorId);
		Assert.Equal(1, await db.Devices.CountAsync(d => d.UserID == first.User!.ID));
	}

	[Fact]
	public void AVisitorIdIsSearchedByItsValueAndByKey()
	{
		(IdentifierQuery? query, Failure? failure) = IdentifierSearch.Read(IdentifierKinds.BrowserFingerprint, " " + VisitorId.ToUpperInvariant() + " ", null);
		Assert.Null(failure);
		Assert.Equal(VisitorId, query!.Value);
		Assert.Equal(DeviceHasher.HashRaw(VisitorId), Assert.Single(query.Hashes));
		Assert.NotNull(IdentifierSearch.Read(IdentifierKinds.BrowserFingerprint, "not a visitor id", null).Failure);

		string key = Convert.ToHexString(DeviceHasher.HashRaw(VisitorId)).ToLowerInvariant();
		(IdentifierQuery? byKey, Failure? keyFailure) = IdentifierSearch.Read(IdentifierKinds.BrowserFingerprint, null, key);
		Assert.Null(keyFailure);
		Assert.Equal(DeviceHasher.HashRaw(VisitorId), Assert.Single(byKey!.Hashes));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheInvestigatePageFindsEveryAccountOfABrowser(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		User One(string name) => new() { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, CreatedAt = now, UpdatedAt = now };
		User first = One("First"), second = One("Second"), other = One("Other");
		db.Users.AddRange(first, second, other);
		await db.SaveChangesAsync();
		await ProbeServices.DeviceRows.RegisterBrowserFingerprint(db, first.ID, VisitorId);
		await ProbeServices.DeviceRows.RegisterBrowserFingerprint(db, second.ID, VisitorId);
		await ProbeServices.DeviceRows.RegisterBrowserFingerprint(db, other.ID, "fedcba9876543210fedcba9876543210");

		IdentifierQuery query = IdentifierSearch.Read(IdentifierKinds.BrowserFingerprint, VisitorId, null).Query!;
		var found = await new IdentifierRepository().Find(db, query, 0, 10);
		Assert.Equal([first.ID, second.ID], found!.Value.Accounts.Select(a => a.UserID).Order().ToArray());
		Assert.Empty(await new IdentifierRepository().MatchesOf(db, query));

		// the fingerprint the player page shows finds the browser too
		string prefix = Convert.ToHexString(DeviceHasher.HashRaw(VisitorId)[..4]);
		var device = Assert.Single(await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString(prefix)));
		Assert.Equal(DeviceKinds.BrowserFingerprint, device.Kind);
	}
}
