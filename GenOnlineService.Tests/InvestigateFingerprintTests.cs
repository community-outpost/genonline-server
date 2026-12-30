using Database;
using GenOnlineService.Investigation;
using GenOnlineService.Names;
using Xunit;

namespace GenOnlineService.Tests;

public class InvestigateFingerprintTests
{
	[Theory]
	[InlineData("32FE2EEE", "32fe2eee")]
	[InlineData(" 32fe2eee ", "32fe2eee")]
	[InlineData("32fe2eee01", "32fe2eee01")]
	public void AFingerprintOfEightOrMoreHexCharactersIsAPrefix(string typed, string value)
	{
		(IdentifierQuery? query, Failure? failure) = IdentifierSearch.Read(IdentifierKinds.Fingerprint, typed, null);
		Assert.Null(failure);
		Assert.Equal(value, query!.Value);
		Assert.Equal(Convert.FromHexString(value), query.HashPrefix);
	}

	[Theory]
	[InlineData("32fe2ee")]
	[InlineData("32fe2eee0")]
	[InlineData("32fe2eeg")]
	public void AShortOddOrNonHexFingerprintIsRefused(string typed)
	{
		Assert.NotNull(IdentifierSearch.Read(IdentifierKinds.Fingerprint, typed, null).Failure);
	}

	[Fact]
	public void AFingerprintIsNotADeviceKeyKind()
	{
		Assert.NotNull(IdentifierSearch.Read(IdentifierKinds.Fingerprint, null, new string('a', IdentifierSearch.KeyLength)).Failure);
	}

	private static byte[] Hash(string start)
	{
		byte[] hash = new byte[Device.ValueHmacLength];
		Convert.FromHexString(start).CopyTo(hash, 0);
		hash[^1] = 0x5A;
		return hash;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFingerprintFindsTheDeviceOfEveryKindByItsLeadingBytes(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var user = new User { Username = "Probe", UsernameNormalized = NameNormalizer.Normalize("Probe"), NameTag = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		DateTime now = DateTime.UtcNow;
		db.Devices.Add(new Device { UserID = user.ID, Kind = DeviceKinds.VolumeSerial, ValueHmac = Hash("32fe2eee"), FirstSeenAt = now, LastSeenAt = now });
		db.Devices.Add(new Device { UserID = user.ID, Kind = DeviceKinds.Mac, ValueHmac = Hash("c8753459aa"), FirstSeenAt = now, LastSeenAt = now });
		db.Devices.Add(new Device { UserID = user.ID, Kind = DeviceKinds.Mac, ValueHmac = Hash("c8753459bb"), FirstSeenAt = now, LastSeenAt = now });
		db.Devices.Add(new Device { UserID = user.ID, Kind = DeviceKinds.MachineGuid, ValueHmac = Hash("ffffffff"), FirstSeenAt = now, LastSeenAt = now });
		await db.SaveChangesAsync();

		var found = Assert.Single(await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString("32fe2eee")));
		Assert.Equal(DeviceKinds.VolumeSerial, found.Kind);
		Assert.Equal(Hash("32fe2eee"), found.Hash);
		Assert.Equal(DeviceKinds.MachineGuid, Assert.Single(await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString("ffffffff"))).Kind);
		Assert.Equal(2, (await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString("c8753459"))).Count);
		Assert.Single(await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString("c8753459aa")));
		Assert.Empty(await new IdentifierRepository().ByHashPrefix(db, Convert.FromHexString("32fe2eef")));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheAccountsOfASearchShowBansMutesAndPresenceWithTheBannedFirst(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		var clean = new User { Username = "Clean", UsernameNormalized = NameNormalizer.Normalize("Clean"), NameTag = 1, CreatedAt = now, UpdatedAt = now };
		var muted = new User { Username = "Muted", UsernameNormalized = NameNormalizer.Normalize("Muted"), NameTag = 2, CreatedAt = now, UpdatedAt = now };
		var banned = new User { Username = "Banned", UsernameNormalized = NameNormalizer.Normalize("Banned"), NameTag = 3, CreatedAt = now, UpdatedAt = now };
		var lifted = new User { Username = "Lifted", UsernameNormalized = NameNormalizer.Normalize("Lifted"), NameTag = 4, CreatedAt = now, UpdatedAt = now };
		db.Users.AddRange(clean, muted, banned, lifted);
		await db.SaveChangesAsync();
		db.Sanctions.Add(new Sanction { UserID = muted.ID, Type = SanctionTypes.Mute, Reason = "spam", CreatedAt = now });
		db.Sanctions.Add(new Sanction { UserID = banned.ID, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = now });
		db.Sanctions.Add(new Sanction { UserID = lifted.ID, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = now.AddDays(-2), LiftedAt = now.AddDays(-1) });
		await db.SaveChangesAsync();

		IdentifierAccount Seen(User u) => new(u.ID, u.Username, u.NameTag, "active", now, now, null);
		List<GenOnlineService.Portal.Client.PortalInvestigationAccount> rows = await ProbeServices.Investigation(new ProbeFactory(probe)).AccountsOf(db, [Seen(clean), Seen(muted), Seen(banned), Seen(lifted)], id => id == clean.ID, now);

		Assert.Equal(new[] { banned.ID, clean.ID, muted.ID, lifted.ID }, rows.Select(r => r.Id));
		Assert.Equal(new[] { true, false, false, false }, rows.Select(r => r.Banned));
		Assert.Equal(new[] { false, false, true, false }, rows.Select(r => r.Muted));
		Assert.Equal(new[] { false, true, false, false }, rows.Select(r => r.Online));
	}
}
