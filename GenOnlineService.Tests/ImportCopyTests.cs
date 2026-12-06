using Database;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The bulk tables reach the database with every column intact, whichever way the writer sends them
public class ImportCopyTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task FastVerificationChecksCountsAndExactLegacyUserIds(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		IReadOnlySet<string> written = Import.TablesOf(db, [typeof(User)]);
		Dictionary<string, TableHash> baseline = await Import.CheckTarget(db, written, new ImportReport(), countsOnly: true);
		var writer = new TargetWriter(db) { CountsOnly = true };
		DateTime now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
		writer.Add(new User { ID = 5007, Username = "Second", UsernameNormalized = NameNormalizer.Normalize("Second"), NameTag = 1234, CreatedAt = now, UpdatedAt = now });
		writer.Add(new User { ID = 7, Username = "Copier", UsernameNormalized = NameNormalizer.Normalize("Copier"), NameTag = 1234, CreatedAt = now, UpdatedAt = now });
		await writer.FlushAll();

		Assert.True(await Import.VerifyFast(db, writer, new ImportReport(), baseline, [5007L, 7L]));
		Assert.False(await Import.VerifyFast(db, writer, new ImportReport(), baseline, [7L, 5008L]));

		db.Users.Add(new User { ID = 5010, Username = "Unplanned", UsernameNormalized = NameNormalizer.Normalize("Unplanned"), NameTag = 1234, CreatedAt = now, UpdatedAt = now });
		await db.SaveChangesAsync();
		Assert.False(await Import.VerifyFast(db, writer, new ImportReport(), baseline, [7L, 5007L, 5010L]));
	}


	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheBulkTablesReadBackWithTheChecksumsTheWriterExpects(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		IReadOnlySet<string> written = Import.TablesOf(db, [typeof(User), typeof(UserIdentity), typeof(Match), typeof(MatchPlayer), typeof(MatchPublication), typeof(LeaderboardEntry), typeof(PlayerRating), typeof(PlayerGeneralStat), typeof(PlayerGameStat)]);
		Dictionary<string, TableHash> baseline = await Import.CheckTarget(db, written, new ImportReport());

		DateTime now = new(2026, 12, 5, 1, 2, 3, DateTimeKind.Utc);
		var writer = new TargetWriter(db);
		writer.Add(new User { ID = 7, Username = "Copier", UsernameNormalized = NameNormalizer.Normalize("Copier"), NameTag = 1234, CreatedAt = now, UpdatedAt = now });
		var first = new UserIdentity { UserID = 7, Provider = IdentityProviders.Steam, ExternUid = "legacy-one", CreatedAt = now };
		writer.Add(first);
		writer.Add(new User { ID = 5007, Username = "Second", UsernameNormalized = NameNormalizer.Normalize("Second"), NameTag = 1234, CreatedAt = now, UpdatedAt = now });
		var second = new UserIdentity { UserID = 5007, Provider = IdentityProviders.Steam, ExternUid = "legacy-two", CreatedAt = now };
		writer.Add(second);
		writer.Add(new Match
		{
			Id = 11,
			OwnerUserId = 7,
			Name = "Copied match",
			LobbyType = ELobbyType.QuickMatch,
			RosterType = "1v1",
			MapName = "Tournament Desert",
			MapPath = "maps/tournament desert/tournament desert.map",
			IsOfficialMap = true,
			StartingCash = 10000,
			MaxCamHeight = 310,
			ExeCrc = 0xFFFFFFFF,
			IniCrc = 0x80000000,
			StartedAt = now.AddMinutes(-20),
			FinishedAt = now,
			Players =
			[
				new MatchPlayer { MatchId = 11, Slot = 0, UserId = 7, Team = 0, Side = 2, Color = 3, Result = "win", Details = "{\"army\":\"USA\",\"apm\":61}", FinishedAt = now },
				new MatchPlayer { MatchId = 11, Slot = 1, Team = 1, Side = -1, Result = "loss" }
			]
		});
		writer.Add(new Match { Id = 12, Name = "Unfinished", RosterType = "", MapName = "Lone Eagle", StartedAt = now });
		writer.Add(new MatchPublication { MatchId = 11, PublishedAt = now, Attempts = 1, LastError = "none" });
		writer.Add(new LeaderboardEntry { UserId = 7, PeriodStart = new DateOnly(2026, 12, 1), Points = 1500, Wins = 3, Losses = 1 });
		writer.Add(new PlayerRating { UserID = 7, Kind = RatingKinds.AllTime, Rating = 1600, MatchesPlayed = 8, UpdatedAt = now });
		writer.Add(new PlayerGeneralStat { UserId = 7, General = 3, Games = 8, Wins = 5 });
		writer.Add(new PlayerGameStat { UserId = 7, GamesAsRandom = 2, BuiltNuke = 1 });
		await writer.FlushAll();

		Assert.Equal(new long[] { 7, 5007 }, await db.Users.OrderBy(u => u.ID).Select(u => u.ID).ToArrayAsync());
		Assert.True(first.ID > 0);
		Assert.True(second.ID > first.ID);
		Assert.True(await Import.Verify(db, writer, new ImportReport(), baseline));
	}
}
