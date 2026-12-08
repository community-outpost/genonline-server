using GenOnlineService.Names;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class EvasionScoringTests
{
	private static readonly EvasionSettings s_defaults = new();

	[Theory]
	[InlineData(0.4, 60)]
	[InlineData(60.0, 60)]
	[InlineData(864000.0, 864000)]
	[InlineData(864017.2, 864060)]
	public void TheBanLengthRoundsUpToAWholeMinute(double seconds, long expected)
	{
		Assert.Equal(expected, EvasionCheck.WholeMinutes(seconds));
	}

	[Theory]
	[InlineData(EvasionSignalKinds.MachineGuid, 40)]
	[InlineData(EvasionSignalKinds.VolumeSerial, 25)]
	[InlineData(EvasionSignalKinds.Mac, 15)]
	[InlineData(EvasionSignalKinds.BrowserFingerprint, 15)]
	[InlineData(EvasionSignalKinds.Email, 20)]
	[InlineData(EvasionSignalKinds.Ip, 10)]
	public void EachSignalKindScoresItsWeight(string kind, int weight)
	{
		Assert.Equal(weight, EvasionCheck.Score([kind], s_defaults));
	}

	[Fact]
	public void ADistinctKindCountsOnce()
	{
		Assert.Equal(65, EvasionCheck.Score([EvasionSignalKinds.MachineGuid, EvasionSignalKinds.MachineGuid, EvasionSignalKinds.VolumeSerial], s_defaults));
	}

	[Theory]
	[InlineData("Some.One+tag@Gmail.com", "someone@gmail.com")]
	[InlineData("s.o.m.e.o.n.e@googlemail.com", "someone@gmail.com")]
	[InlineData("Some.One+tag@example.org", "some.one@example.org")]
	[InlineData("plain@example.org", "plain@example.org")]
	public void EmailsNormalizeToTheSameMailbox(string input, string expected)
	{
		Assert.Equal(expected, EvasionCheck.NormalizeEmail(input));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("no-at-sign")]
	[InlineData("+tag@example.org")]
	public void UnusableEmailsHaveNoKey(string? input)
	{
		Assert.Null(EvasionCheck.NormalizeEmail(input));
	}

	[Fact]
	public void AHardwareSignalWithEnoughScoreBans()
	{
		Assert.Equal(EvasionCheck.Verdict.Ban, EvasionCheck.Decide([EvasionSignalKinds.MachineGuid, EvasionSignalKinds.Email], s_defaults));
	}

	[Fact]
	public void BrowserEmailAndIpAloneNeverBanEvenAtSeventyPoints()
	{
		var heavy = new EvasionSettings { BrowserFingerprintWeight = 30, EmailWeight = 25, IpWeight = 15 };
		string[] kinds = [EvasionSignalKinds.BrowserFingerprint, EvasionSignalKinds.Email, EvasionSignalKinds.Ip];

		Assert.Equal(70, EvasionCheck.Score(kinds, heavy));
		Assert.Equal(EvasionCheck.Verdict.Review, EvasionCheck.Decide(kinds, heavy));
	}

	[Theory]
	[InlineData(29, EvasionCheck.Verdict.Logged)]
	[InlineData(30, EvasionCheck.Verdict.Review)]
	[InlineData(59, EvasionCheck.Verdict.Review)]
	public void TheReviewBandStartsAtThirty(int email, EvasionCheck.Verdict expected)
	{
		Assert.Equal(expected, EvasionCheck.Decide([EvasionSignalKinds.Email], new EvasionSettings { EmailWeight = email }));
	}

	[Fact]
	public void TurningAutoBanOffLeavesTheReviewCase()
	{
		Assert.Equal(EvasionCheck.Verdict.Review, EvasionCheck.Decide([EvasionSignalKinds.MachineGuid, EvasionSignalKinds.VolumeSerial], new EvasionSettings { AutoBan = false }));
	}

	[Fact]
	public void RefusalIsTheBannedResponseOfTheAccessCheck()
	{
		DateTime until = new(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc);

		ObjectResult refusal = Assert.IsType<ObjectResult>(EvasionCheck.Refusal(new Identity.PlayBan("ban evasion of #7", until)));

		Assert.Equal(403, refusal.StatusCode);
		var parameters = (Dictionary<string, string>)refusal.Value.GetType().GetProperty("params")!.GetValue(refusal.Value)!;
		Assert.Equal("ban evasion of #7", parameters["reason"]);
		Assert.Equal("2027-01-02T03:04:05Z", parameters["expires_at"]);
	}
}

public class EvasionCheckProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static byte[] Hash(byte seed) => Enumerable.Repeat(seed, Device.ValueHmacLength).ToArray();

	private static async Task<long> AddUser(AppDbContext db, string name, int tag, string? email = null)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, Email = email, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return user.ID;
	}

	// the machine guid and volume serial most tests give a player
	private static readonly (string Kind, byte Seed)[] s_machine = [(DeviceKinds.MachineGuid, 1), (DeviceKinds.VolumeSerial, 2)];

	// only a device the ban targets bans a new account on its own
	private static async Task<Sanction> AddBan(AppDbContext db, long user, DateTime? expires, DateTime? lifted = null, (string Kind, byte Seed)[]? targets = null)
	{
		var ban = new Sanction { UserID = user, Type = SanctionTypes.Ban, Reason = "cheating", CreatedByKind = AuditActorKinds.Cli, CreatedAt = DateTime.UtcNow.AddDays(-3), ExpiresAt = expires, LiftedAt = lifted };
		db.Sanctions.Add(ban);
		await db.SaveChangesAsync();
		foreach ((string kind, byte seed) in targets ?? [])
		{
			db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = kind, ValueHmac = Hash(seed), CreatedAt = ban.CreatedAt });
		}
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return ban;
	}

	private static Task<List<SanctionTarget>> TargetsOf(AppDbContext db, long sanctionID) => db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == sanctionID).ToListAsync();

	private static async Task AddDevice(AppDbContext db, long user, string kind, byte seed, string? raw = null)
	{
		db.Devices.Add(new Device { UserID = user, Kind = kind, ValueHmac = Hash(seed), ValueRaw = raw, FirstSeenAt = DateTime.UtcNow, LastSeenAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
	}

	private static async Task AddAddress(AppDbContext db, long user, string ip, DateTime lastSeen)
	{
		var machine = new Machine { UserID = user, IdentifiersKey = $"..{user}.{ip}", FirstSeenAt = lastSeen, LastSeenAt = lastSeen };
		db.Machines.Add(machine);
		await db.SaveChangesAsync();
		db.MachineAddresses.Add(new MachineAddress { MachineID = machine.ID, Ip = ip, FirstSeenAt = lastSeen, LastSeenAt = lastSeen, SignIns = 1 });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
	}

	private static Task<Identity.PlayBan?> Run(ProbeDatabase probe, long user, string? ip = null, EvasionSettings? settings = null) =>
		EvasionCheck.RunAsync(new OneContextFactory(probe), settings ?? new EvasionSettings(), user, ip, DateTime.UtcNow);

	private static Task<List<ModerationCase>> Cases(AppDbContext db, long user) => db.ModerationCases.Where(c => c.UserID == user).ToListAsync();

	private static Task<List<GenOnlineService.Rules.AutomatedRuleMatch>> Reviews(AppDbContext db, long user) => db.AutomatedRuleMatches.Where(m => m.UserID == user).ToListAsync();

	private static Task<List<Sanction>> Bans(AppDbContext db, long user) => db.Sanctions.Where(s => s.UserID == user && s.Type == SanctionTypes.Ban).ToListAsync();

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATargetedMachineBansTheNewAccountWithTheExpiryOfTheOriginalBan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		DateTime until = DateTime.UtcNow.AddDays(10).AddSeconds(17);
		await AddBan(db, original, until, targets: s_machine);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Identity.PlayBan? placed = await Run(probe, alt);

		Assert.NotNull(placed);
		Assert.Equal($"ban evasion of #{original}", placed!.Reason);
		Sanction ban = Assert.Single(await Bans(db, alt));
		Assert.Equal(placed.Reason, ban.Reason);
		// carried forward, so the next account on that machine is banned as well
		Assert.Equal([DeviceKinds.MachineGuid, DeviceKinds.VolumeSerial], (await TargetsOf(db, ban.ID)).Select(t => t.Kind).Order(StringComparer.Ordinal));
		Assert.InRange((ban.ExpiresAt!.Value - until).TotalSeconds, -5, 65);
		ModerationCase linked = Assert.Single(await Cases(db, alt));
		Assert.Equal(ban.ID, linked.SanctionID);
		Assert.Contains("hardware ban: machine_guid, volume_serial", linked.Note);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APermanentBanStaysPermanentAndAnEvasionBanIsNotRepeated(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		await AddBan(db, original, null, targets: s_machine);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Assert.NotNull(await Run(probe, alt));
		Assert.Null(await Run(probe, alt));

		Assert.Null(Assert.Single(await Bans(db, alt)).ExpiresAt);
		Assert.Single(await Cases(db, alt));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AVirtualMacScoresNothingAndASharedHardwareMacCounts(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long virtualAlt = await AddUser(db, "Virtual", 2002);
		long realAlt = await AddUser(db, "Real", 2003);
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.Mac, 5, "02:11:22:33:44:55");
		await AddDevice(db, original, DeviceKinds.Mac, 6, "00:11:22:33:44:55");
		await AddDevice(db, virtualAlt, DeviceKinds.Mac, 5, "02:11:22:33:44:55");
		await AddDevice(db, realAlt, DeviceKinds.Mac, 6, "00:11:22:33:44:55");
		// 15 points from the MAC alone stay under review, and the settings put a hardware MAC over the review line
		var settings = new EvasionSettings { ReviewThreshold = 15 };

		Assert.Null(await Run(probe, virtualAlt, null, settings));
		Assert.Empty(await Reviews(db, virtualAlt));

		Assert.Null(await Run(probe, realAlt, null, settings));
		Assert.Contains("score 15: mac", Assert.Single(await Reviews(db, realAlt)).Facts);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AHypervisorMacScoresNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "HyperV", 2002);
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.Mac, 7, "00:15:5D:01:02:03");
		await AddDevice(db, alt, DeviceKinds.Mac, 7, "00:15:5D:01:02:03");

		Assert.Null(await Run(probe, alt, null, new EvasionSettings { ReviewThreshold = 15 }));
		Assert.Empty(await Reviews(db, alt));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AMachineAndVolumeManyAccountsShareAreGenericAndDoNotBan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		// the same cloned Windows image on the machines of four players in good standing, one more than max_shared_owners
		for (int i = 0; i < 4; i++)
		{
			long other = await AddUser(db, $"Shop{i}", 2010 + i);
			await AddDevice(db, other, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, other, DeviceKinds.VolumeSerial, 2);
		}
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Assert.Null(await Run(probe, alt));
		Assert.Empty(await Bans(db, alt));
		Assert.Empty(await Reviews(db, alt));
	}

	// the banned accounts are the evader's own: however many there are, the machine stays one machine
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARepeatEvaderStaysBannedAfterManyBannedAlts(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		await AddBan(db, original, null, targets: s_machine);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		for (int i = 0; i < 4; i++)
		{
			long earlier = await AddUser(db, $"Alt{i}", 2010 + i);
			await AddBan(db, earlier, null);
			await AddDevice(db, earlier, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, earlier, DeviceKinds.VolumeSerial, 2);
		}
		long alt = await AddUser(db, "Fresh", 2002);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Assert.NotNull(await Run(probe, alt));
		Assert.Single(await Bans(db, alt));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABanWithoutTargetsOnlyQueuesANewAccountOnItsMachineForReview(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Toxic", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Assert.Null(await Run(probe, alt));

		Assert.Empty(await Bans(db, alt));
		Assert.Contains($"possible alt of #{original}, score 65", Assert.Single(await Reviews(db, alt)).Facts);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATargetedDeviceWinsOverACloserMatchToABanWithoutTargets(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long cheater = await AddUser(db, "Cheater", 2001);
		long sibling = await AddUser(db, "Sibling", 2003, "same@example.com");
		long alt = await AddUser(db, "Fresh", 2002, "same@example.com");
		await AddBan(db, cheater, null, targets: s_machine);
		await AddBan(db, sibling, null);
		foreach (long user in new[] { cheater, sibling, alt })
		{
			await AddDevice(db, user, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, user, DeviceKinds.VolumeSerial, 2);
		}

		Identity.PlayBan? placed = await Run(probe, alt);

		Assert.Equal($"ban evasion of #{cheater}", placed?.Reason);
	}

	// staff left the machine guid out, say a shared family PC, so it only scores
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADeviceLeftOutOfTheTargetsDoesNotBan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Sibling", 2002);
		await AddBan(db, original, null, targets: [(DeviceKinds.VolumeSerial, 2)]);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);

		Assert.Null(await Run(probe, alt));

		Assert.Empty(await Bans(db, alt));
		Assert.Contains("score 40: machine_guid", Assert.Single(await Reviews(db, alt)).Facts);
	}

	// a value of a cloned Windows image would ban everyone on it once carried
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnEvasionBanDoesNotCarryAGenericValue(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		await AddBan(db, original, null, targets: [(DeviceKinds.MachineGuid, 1)]);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 3);
		for (int i = 0; i < 4; i++)
		{
			await AddDevice(db, await AddUser(db, $"Shop{i}", 2010 + i), DeviceKinds.VolumeSerial, 3);
		}

		Assert.NotNull(await Run(probe, alt));

		Sanction ban = Assert.Single(await Bans(db, alt));
		Assert.Equal(DeviceKinds.MachineGuid, Assert.Single(await TargetsOf(db, ban.ID)).Kind);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAddressBlockHoldsBackOnlyAccountsMadeSinceItBegan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long older = await AddUser(db, "Neighbour", 2002);
		await db.Users.Where(u => u.ID == older).ExecuteUpdateAsync(set => set.SetProperty(u => u.CreatedAt, DateTime.UtcNow.AddDays(-30)));
		Sanction ban = await AddBan(db, original, null);
		DateTime until = DateTime.UtcNow.AddDays(1);
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = SanctionTargetKinds.Ip, Ip = "203.0.113.9", ExpiresAt = until, CreatedAt = DateTime.UtcNow.AddMinutes(-1) });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		long fresh = await AddUser(db, "Fresh", 2003);

		Assert.Null(await Run(probe, older, "203.0.113.9"));
		Assert.Null(await Run(probe, fresh, "198.51.100.1"));
		Identity.PlayBan? refused = await Run(probe, fresh, "203.0.113.9");

		Assert.Equal(EvasionCheck.AddressBlockReason, refused?.Reason);
		Assert.InRange((refused!.ExpiresAt!.Value - until).TotalSeconds, -1, 1);
		// a block, not a ban: the account is free once it ends or elsewhere
		Assert.Empty(await Bans(db, fresh));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePurgeKeepsOnlyTargetsOfActiveBansAndRunningAddressBlocks(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Sanction active = await AddBan(db, await AddUser(db, "Active", 2001), null, targets: s_machine);
		Sanction lifted = await AddBan(db, await AddUser(db, "Lifted", 2002), null, DateTime.UtcNow.AddDays(-1), s_machine);
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = active.ID, Kind = SanctionTargetKinds.Ip, Ip = "203.0.113.9", ExpiresAt = DateTime.UtcNow.AddHours(-1), CreatedAt = DateTime.UtcNow.AddDays(-2) });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		Assert.Equal(3, await Database.Moderation.PurgeEndedTargets(db, DateTime.UtcNow));

		Assert.Equal(2, (await TargetsOf(db, active.ID)).Count);
		Assert.Empty(await TargetsOf(db, lifted.ID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task BrowserEmailAndIpTogetherOnlyOpenAReviewCase(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001, "some.one+a@gmail.com");
		long alt = await AddUser(db, "Fresh", 2002, "someone+b@googlemail.com");
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.BrowserFingerprint, 9);
		await AddDevice(db, alt, DeviceKinds.BrowserFingerprint, 9);
		await AddAddress(db, original, "203.0.113.7", DateTime.UtcNow.AddHours(-2));
		var heavy = new EvasionSettings { BrowserFingerprintWeight = 30, EmailWeight = 25, IpWeight = 15 };

		Assert.Null(await Run(probe, alt, "203.0.113.7", heavy));

		Assert.Empty(await Bans(db, alt));
		var review = Assert.Single(await Reviews(db, alt));
		Assert.Equal(Rules.RuleReviewStates.Pending, review.ReviewState);
		Assert.Contains($"possible alt of #{original},", review.Facts);
		Assert.Contains("browser_fp, email, ip", review.Facts);
		Assert.Contains(alt, (await Database.Cases.Queue(db, [CaseSignalKinds.RuleMatch])).Keys);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheIpSignalNeedsAUseWithinTwentyFourHours(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long recent = await AddUser(db, "Recent", 2002);
		await AddBan(db, original, null);
		await AddAddress(db, original, "203.0.113.7", DateTime.UtcNow.AddHours(-30));
		var settings = new EvasionSettings { ReviewThreshold = 10 };

		await Run(probe, recent, "203.0.113.7", settings);
		Assert.Empty(await Reviews(db, recent));

		await AddAddress(db, original, "203.0.113.8", DateTime.UtcNow.AddHours(-23));
		await Run(probe, recent, "203.0.113.8", settings);
		Assert.Contains("score 10: ip", Assert.Single(await Reviews(db, recent)).Facts);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThirtyToFiftyNineOpensOneCaseAndBelowThirtyNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001, "a@example.org");
		long volume = await AddUser(db, "Volume", 2002);
		long mail = await AddUser(db, "Mail", 2003, "A+x@example.org");
		await AddBan(db, original, null);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, volume, DeviceKinds.VolumeSerial, 2);

		// 25 points are only logged
		Assert.Null(await Run(probe, volume));
		Assert.Empty(await Reviews(db, volume));

		// 45 points with a hardware signal stay under the automatic line
		await AddDevice(db, mail, DeviceKinds.VolumeSerial, 2);
		Assert.Null(await Run(probe, mail));
		Assert.Null(await Run(probe, mail));
		Assert.Empty(await Bans(db, mail));
		var review = Assert.Single(await Reviews(db, mail));

		await db.AutomatedRuleMatches.Where(m => m.ID == review.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.ReviewState, Rules.RuleReviewStates.Dismissed));
		db.ChangeTracker.Clear();
		Assert.Null(await Run(probe, mail));
		Assert.Equal(Rules.RuleReviewStates.Dismissed, Assert.Single(await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.UserID == mail).ToListAsync()).ReviewState);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALiftedOrExpiredBanMatchesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long lifted = await AddUser(db, "Lifted", 2001);
		long expired = await AddUser(db, "Expired", 2002);
		long alt = await AddUser(db, "Fresh", 2003);
		await AddBan(db, lifted, null, DateTime.UtcNow.AddDays(-1), s_machine);
		await AddBan(db, expired, DateTime.UtcNow.AddDays(-1), targets: s_machine);
		foreach (long user in new[] { lifted, expired, alt })
		{
			await AddDevice(db, user, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, user, DeviceKinds.VolumeSerial, 2);
		}

		Assert.Null(await Run(probe, alt));

		Assert.Empty(await Bans(db, alt));
		Assert.Empty(await Reviews(db, alt));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task NothingHappensWhenDisabledOrWhenTheAccountIsAlreadyBanned(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long original = await AddUser(db, "Cheater", 2001);
		long alt = await AddUser(db, "Fresh", 2002);
		await AddBan(db, original, null, targets: s_machine);
		await AddDevice(db, original, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, original, DeviceKinds.VolumeSerial, 2);
		await AddDevice(db, alt, DeviceKinds.MachineGuid, 1);
		await AddDevice(db, alt, DeviceKinds.VolumeSerial, 2);

		Assert.Null(await Run(probe, alt, null, new EvasionSettings { Enabled = false }));
		Assert.Empty(await Bans(db, alt));

		await AddBan(db, alt, null);
		Assert.Null(await Run(probe, alt));
		Assert.Single(await Bans(db, alt));
		Assert.Empty(await Reviews(db, alt));
	}
}

// The check reads process-wide settings, so the sign-up test runs alone and puts them back.
[CollectionDefinition(nameof(EvasionSignUpTests), DisableParallelization = true)]
public class EvasionSignUpCollection
{
}

[Collection(nameof(EvasionSignUpTests))]
public class EvasionSignUpTests
{
	private const string VisitorId = "0123456789abcdef0123456789abcdef";

	private sealed class ProbeFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static async Task SignUp(ProbeDatabase probe, string name, string email)
	{
		var browser = new AccountsBrowser(probe, PasswordPagesTests.Enabled());
		PageResponse page = await browser.Get("/users/sign_up");
		Dictionary<string, string> form = new()
		{
			["__go_consent_token"] = AccountsBrowser.Token(page),
			["display_name"] = name,
			["email"] = email,
			["password"] = "a long enough password",
			["fp_visitor_id"] = VisitorId
		};
		if (page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal))
		{
			form["agree_terms"] = "1";
		}
		Assert.Equal(302, (await browser.Post("/users/sign_up", form)).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheBrowserOfASignUpCountsInItsOwnCheck(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		EvasionCheck.Configure(new EvasionSettings(), new ProbeFactory(probe));
		try
		{
			await SignUp(probe, "Cheater", "some.one@gmail.com");
			long original = (await PasswordPagesTests.UserByEmail(probe, "some.one@gmail.com"))!.ID;
			await using (AppDbContext db = probe.Open())
			{
				db.Sanctions.Add(new Sanction { UserID = original, Type = SanctionTypes.Ban, Reason = "cheating", CreatedByKind = AuditActorKinds.Cli, CreatedAt = DateTime.UtcNow.AddDays(-1) });
				await db.SaveChangesAsync();
			}

			// email 20 and browser 15 reach the review line only when this browser is scored too
			await SignUp(probe, "Fresh", "someone@gmail.com");
			long alt = (await PasswordPagesTests.UserByEmail(probe, "someone@gmail.com"))!.ID;
			await using (AppDbContext db = probe.Open())
			{
				var review = Assert.Single(await db.AutomatedRuleMatches.Where(m => m.UserID == alt).ToListAsync());
				Assert.Contains("browser_fp, email", review.Facts);
			}
		}
		finally
		{
			EvasionCheck.Configure(new EvasionSettings(), null!);
		}
	}
}
