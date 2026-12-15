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
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using Xunit;

namespace GenOnlineService.Tests;

public class OAuthPruneTests
{
	private static readonly DateTime Now = DateTime.UtcNow;

	private static OpenIddictEntityFrameworkCoreToken Token(string id, int daysOld, string status, DateTime? expires = null, OpenIddictEntityFrameworkCoreAuthorization? authorization = null) => new()
	{
		Id = id,
		Type = OpenIddictConstants.TokenTypeHints.RefreshToken,
		Status = status,
		Subject = "7",
		CreationDate = Now.AddDays(-daysOld),
		ExpirationDate = expires ?? Now.AddDays(30 - daysOld),
		Authorization = authorization
	};

	private static OpenIddictEntityFrameworkCoreAuthorization Authorization(string id, int daysOld, string status, string type = OpenIddictConstants.AuthorizationTypes.Permanent) => new()
	{
		Id = id,
		Status = status,
		Type = type,
		Subject = "7",
		CreationDate = Now.AddDays(-daysOld)
	};

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePruneDeletesOnlyDeadTokensPastTheRetentionAndEmptyAuthorizations(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			var live = Authorization("auth-live", 20, OpenIddictConstants.Statuses.Valid);
			var revoked = Authorization("auth-revoked", 20, OpenIddictConstants.Statuses.Revoked);
			db.AddRange(
				live, revoked,
				Authorization("auth-empty-old", 40, OpenIddictConstants.Statuses.Valid),
				Authorization("auth-empty-young", 2, OpenIddictConstants.Statuses.Valid),
				Token("redeemed-old", 20, OpenIddictConstants.Statuses.Redeemed, authorization: live),
				Token("redeemed-young", 3, OpenIddictConstants.Statuses.Redeemed, authorization: live),
				Token("valid-old", 20, OpenIddictConstants.Statuses.Valid, authorization: live),
				Token("expired-old", 20, OpenIddictConstants.Statuses.Valid, expires: Now.AddDays(-1), authorization: live),
				Token("of-revoked-old", 20, OpenIddictConstants.Statuses.Valid, authorization: revoked));
			await db.SaveChangesAsync();
		}

		await using (AppDbContext db = probe.Open())
		{
			(long tokens, long authorizations) = await OAuthMaintenance.Prune(db, Now);
			Assert.Equal(3, tokens);
			Assert.Equal(["redeemed-young", "valid-old"], await db.Set<OpenIddictEntityFrameworkCoreToken>().Select(t => t.Id!).OrderBy(id => id).ToListAsync());
			// the revoked authorization lost its last token in this run, and an empty one goes only once old
			Assert.Equal(2, authorizations);
			Assert.Equal(["auth-empty-young", "auth-live"], await db.Set<OpenIddictEntityFrameworkCoreAuthorization>().Select(a => a.Id!).OrderBy(id => id).ToListAsync());
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePruneWorksThroughMoreThanOneBatchOldestFirst(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			var authorization = Authorization("auth", 5, OpenIddictConstants.Statuses.Valid);
			db.Add(authorization);
			for (int i = 0; i < 2500; i++)
			{
				db.Add(Token($"old-{i:D5}", 15 + i % 10, OpenIddictConstants.Statuses.Redeemed, authorization: authorization));
			}
			db.Add(Token("young", 1, OpenIddictConstants.Statuses.Redeemed, authorization: authorization));
			await db.SaveChangesAsync();
		}

		await using (AppDbContext db = probe.Open())
		{
			(long tokens, _) = await OAuthMaintenance.Prune(db, Now);
			Assert.Equal(2500, tokens);
			Assert.Equal(["young"], await db.Set<OpenIddictEntityFrameworkCoreToken>().Select(t => t.Id!).ToListAsync());
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationsLeaveAValidIndexOnTheTokensCreationDate(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		List<bool> valid = await db.Database.SqlQuery<bool>($"SELECT i.indisvalid AS \"Value\" FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = 'ix_oauth_tokens_creation_date'").ToListAsync();
		Assert.Equal([true], valid);
	}
}
