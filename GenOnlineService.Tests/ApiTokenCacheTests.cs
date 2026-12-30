using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class ApiTokenCacheTests
{
	private readonly ApiTokenCache m_cache = new(ProbeServices.StaffRoleMap, new Rest.TokenRepository(), new Rest.IntegrationRepository());

	private static async Task<long> AddUser(AppDbContext db, string name, string state = UserStates.Active)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, State = state, CreatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	private static async Task<long> AddAccount(AppDbContext db, string name, DateTime? disabledAt = null)
	{
		var account = new ServiceAccount { Name = name, CreatedBy = "test", CreatedAt = DateTime.UtcNow, DisabledAt = disabledAt };
		db.ServiceAccounts.Add(account);
		await db.SaveChangesAsync();
		db.ServiceAccountPermissions.Add(new ServiceAccountPermission { ServiceAccountID = account.ID, Permission = Permissions.LobbiesRead, GrantedBy = "test", GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		return account.ID;
	}

	private static async Task<(string Secret, long ID)> AddToken(AppDbContext db, long? service = null, long? user = null, DateTime? expiresAt = null, DateTime? revokedAt = null, string? allowedIPs = null)
	{
		string secret = ApiTokenFormat.Generate();
		var token = new ApiToken
		{
			OwnerServiceID = service, OwnerUserID = user, Name = "t", TokenHash = ApiTokenFormat.Hash(secret), TokenLast4 = ApiTokenFormat.Last4(secret),
			Scopes = Permissions.LobbiesRead + " " + Permissions.PlayersRead, AllowedIPs = allowedIPs, CreatedBy = "test", CreatedAt = DateTime.UtcNow,
			ExpiresAt = expiresAt ?? DateTime.UtcNow.AddDays(1), RevokedAt = revokedAt
		};
		db.ApiTokens.Add(token);
		await db.SaveChangesAsync();
		return (secret, token.ID);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AReloadKeepsTheTokensThatMayWorkAndTheirOwners(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		long active = await AddAccount(db, "active");
		long disabled = await AddAccount(db, "disabled", now);
		long player = await AddUser(db, "Player");
		long blocked = await AddUser(db, "Blocked", UserStates.Blocked);
		long banned = await AddUser(db, "Banned");
		long unbanned = await AddUser(db, "Unbanned");
		db.Sanctions.Add(new Sanction { UserID = banned, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = now.AddDays(-1) });
		db.Sanctions.Add(new Sanction { UserID = unbanned, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = now.AddDays(-2), ExpiresAt = now.AddDays(-1) });
		await db.SaveChangesAsync();

		(string works, long worksID) = await AddToken(db, active, allowedIPs: "10.0.0.0/8");
		string expired = (await AddToken(db, active, expiresAt: now.AddMinutes(-1))).Secret;
		string revoked = (await AddToken(db, active, revokedAt: now.AddMinutes(-1))).Secret;
		string rotating = (await AddToken(db, active, revokedAt: now.AddHours(1))).Secret;
		string unreadable = (await AddToken(db, active, allowedIPs: "10.1")).Secret;
		string ofDisabled = (await AddToken(db, disabled)).Secret;
		string ofPlayer = (await AddToken(db, user: player)).Secret;
		string ofBlocked = (await AddToken(db, user: blocked)).Secret;
		string ofBanned = (await AddToken(db, user: banned)).Secret;
		string ofUnbanned = (await AddToken(db, user: unbanned)).Secret;
		await m_cache.Reload(db);

		ApiTokenCache.Entry entry = m_cache.Find(works)!;
		Assert.Equal((worksID, "service:active", ApiTokenOwnerKinds.ServiceAccount, active), (entry.ID, entry.OwnerLabel, entry.OwnerKind, entry.OwnerID));
		Assert.Single(entry.AllowedIPs);
		// the token names players.read too, which its account does not hold
		Assert.Equal([Permissions.LobbiesRead], m_cache.EffectivePermissions(entry));
		Assert.All(new[] { expired, revoked, unreadable, ApiTokenFormat.Generate() }, secret => Assert.Null(m_cache.Find(secret)));
		Assert.NotNull(m_cache.Find(rotating));
		Assert.Equal(7, m_cache.ActiveTokens.Count());
		Assert.Equal([true, false, true, false, false, true], new[] { works, ofDisabled, ofPlayer, ofBlocked, ofBanned, ofUnbanned }.Select(secret => m_cache.IsOwnerActive(m_cache.Find(secret)!)));
		Assert.Equal("user:" + player, m_cache.Find(ofPlayer)!.OwnerLabel);
		// machine permissions never act for a player
		Assert.Empty(m_cache.EffectivePermissions(m_cache.Find(ofPlayer)!));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLatestUseIsWrittenOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long account = await AddAccount(db, "active");
		long used = (await AddToken(db, account)).ID;
		long unused = (await AddToken(db, account)).ID;

		m_cache.RecordUse(used, "10.0.0.1");
		m_cache.RecordUse(used, new string('a', 60));
		await m_cache.FlushLastUsed(db);
		ApiToken row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.ID == used);
		Assert.Equal(new string('a', 45), row.LastUsedIP);
		Assert.InRange(row.LastUsedAt!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddSeconds(1));
		Assert.Null((await db.ApiTokens.AsNoTracking().SingleAsync(t => t.ID == unused)).LastUsedAt);

		await db.ApiTokens.ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedIP, (string?)null));
		await m_cache.FlushLastUsed(db);
		Assert.False(await db.ApiTokens.AnyAsync(t => t.LastUsedIP != null));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task HousekeepingDeletesWhatIsPastItsRetentionOnceADay(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		var settings = new ApiTokenSettings { RetentionDays = 90 };
		long account = await AddAccount(db, "active");
		await AddToken(db, account, expiresAt: now.AddDays(-91));
		await AddToken(db, account, revokedAt: now.AddDays(-91));
		long[] kept = [(await AddToken(db, account)).ID, (await AddToken(db, account, expiresAt: now.AddDays(-89))).ID, (await AddToken(db, account, revokedAt: now.AddDays(-89))).ID];

		await m_cache.Housekeeping(db, settings);
		Assert.Equal(kept, await db.ApiTokens.OrderBy(t => t.ID).Select(t => t.ID).ToArrayAsync());

		await AddToken(db, account, expiresAt: now.AddDays(-91));
		await m_cache.Housekeeping(db, settings);
		Assert.Equal(4, await db.ApiTokens.CountAsync());
	}
}
