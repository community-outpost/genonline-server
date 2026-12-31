using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What the match queries store for files, events and the external publication
public class MatchRowsTests
{
	private static readonly DateTime Now = new(2026, 12, 3, 22, 0, 0, DateTimeKind.Utc);

	private static async Task SeedMatch(ProbeDatabase probe, long id, DateTime startedAt)
	{
		await using AppDbContext db = probe.Open();
		db.Matches.Add(new Match
		{
			Id = id,
			Name = "rows",
			MapName = "map",
			StartedAt = startedAt,
			Players = [new MatchPlayer { Slot = 0, UserId = 5, Details = MatchHistory.WriteDetails(new MatchPlayerDetails { display_name = "Five", units_built = 7 }) }]
		});
		await db.SaveChangesAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFileChangesAloneAndAnUnknownFileChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SeedMatch(probe, 10, Now);
		await SeedMatch(probe, 11, Now.AddDays(-2));
		await using AppDbContext db = probe.Open();

		foreach (ulong match in new ulong[] { 10, 11 })
		{
			await new MatchFileRepository().AttachMatchHistoryMetadata(db, match, 0, "a_loadscreen_1.jpg", "old", EMetadataFileType.FILE_TYPE_SCREENSHOT, Now);
			await new MatchFileRepository().AttachMatchHistoryMetadata(db, match, 0, "a_loadscreen_1.jpg", "screen", EMetadataFileType.FILE_TYPE_SCREENSHOT, Now);
			await new MatchFileRepository().AttachMatchHistoryMetadata(db, match, 0, "a.rep", "replay", EMetadataFileType.FILE_TYPE_REPLAY, Now);
		}
		await new MatchFileRepository().AttachMatchHistoryMetadata(db, 10, 3, "b.rep", "nobody", EMetadataFileType.FILE_TYPE_REPLAY, Now);

		Assert.Null(await new MatchFileRepository().GetFile(db, 10, 0, "old"));
		Assert.Null(await new MatchFileRepository().GetFile(db, 10, 3, "nobody"));
		Assert.False(await new MatchFileRepository().IsLoadScreenUploaded(db, 10, 0));
		Assert.Equal(["screen"], (await new MatchFileRepository().GetLoadScreensToCheck(db, 10, 0)).Select(f => f.file_key));

		MemberMetadataModel screen = (await new MatchFileRepository().GetFile(db, 10, 0, "screen"))!.Value;
		screen.file_status = EMetadataFileStatus.FILE_STATUS_UPLOADED;
		await new MatchFileRepository().SetFile(db, 10, 0, screen);
		await new MatchFileRepository().SetFile(db, 10, 0, new MemberMetadataModel { file_key = "unknown", file_name = "x" });

		Assert.True(await new MatchFileRepository().IsLoadScreenUploaded(db, 10, 0));
		Assert.Empty(await new MatchFileRepository().GetLoadScreensToCheck(db, 10, 0));
		// the match that started two days ago is outside the window
		Assert.Equal([(10L, 0, "replay")], (await new MatchFileRepository().ListFilesToCheck(db, Now.AddDays(-1))).Select(f => (f.MatchId, f.Slot, f.File.file_key!)));

		MatchPlayerDetails stored = MatchHistory.ReadDetails(await db.MatchPlayers.Where(p => p.MatchId == 10).Select(p => p.Details).SingleAsync());
		Assert.Equal(("Five", 7), (stored.display_name, stored.units_built));
		Assert.Equal(["screen", "replay"], stored.metadata.Select(f => f.file_key));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARepeatedEventIsStoredOnceAndTooManyStoreNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		static List<MatchEvent> Events(int first, int count) =>
			Enumerable.Range(first, count).Select(seq => new MatchEvent { Seq = seq, Type = MatchEventTypes.Desync, Frame = seq }).ToList();

		Assert.True(await new MatchEventRepository().Append(db, 10, 5, Events(1, 2)));
		Assert.True(await new MatchEventRepository().Append(db, 10, 5, Events(1, 3)));
		Assert.False(await new MatchEventRepository().Append(db, 10, 5, Events(4, MatchEvents.MaximumEvents)));
		Assert.True(await new MatchEventRepository().Append(db, 10, 6, Events(1, 1)));
		Assert.Equal([(5L, 1), (5L, 2), (5L, 3), (6L, 1)], (await new MatchEventRepository().GetByMatch(db, 10)).Select(e => (e.ReporterID, e.Seq)));

		await db.MatchEvents.Where(e => e.ReporterID == 5).ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, Now.AddDays(-91)));
		await db.MatchEvents.Where(e => e.ReporterID == 6).ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, Now.AddDays(-89)));
		Assert.Equal(3, await new MatchEventRepository().PurgeExpired(db, Now));
		Assert.Equal([6L], (await new MatchEventRepository().GetByMatch(db, 10)).Select(e => e.ReporterID));
	}

	// An instance that dies after its claim leaves the match to the next attempt once the lease ends
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APublicationComesBackAfterACrashOrAFailureAndIsSentOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		foreach (long id in new long[] { 20, 21 })
		{
			await SeedMatch(probe, id, Now);
		}
		await using AppDbContext db = probe.Open();
		db.MatchPublications.Add(new MatchPublication { MatchId = 20, NextAttemptAt = Now });
		db.MatchPublications.Add(new MatchPublication { MatchId = 21, NextAttemptAt = Now.AddSeconds(-1) });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		TimeSpan lease = TimeSpan.FromMinutes(5);
		async Task<(long, int)[]> Pending(DateTime at) => (await new MatchPublicationRepository().GetPendingExternalPublications(db, at, 10, default)).Select(p => (p.MatchId, p.Attempt)).ToArray();

		Assert.Equal([(21L, 1), (20L, 1)], await Pending(Now));
		Assert.True(await new MatchPublicationRepository().ClaimExternalPublication(db, new ExternalPublicationWorkItem(20, 1), Now, lease, default));
		Assert.Equal([(21L, 1)], await Pending(Now));
		Assert.Equal([(21L, 1), (20L, 2)], await Pending(Now + lease));

		await new MatchPublicationRepository().MarkExternalPublicationSucceeded(db, 20, 2, default);
		await Assert.ThrowsAsync<InvalidOperationException>(() => new MatchPublicationRepository().MarkExternalPublicationSucceeded(db, 20, 3, default));
		await Assert.ThrowsAsync<InvalidOperationException>(() => new MatchPublicationRepository().MarkExternalPublicationFailed(db, 20, 3, Now, "late", default));

		await new MatchPublicationRepository().MarkExternalPublicationFailed(db, 21, 1, Now.AddMinutes(1), new string('x', 600), default);
		Assert.Empty(await Pending(Now));
		Assert.Equal([(21L, 2)], await Pending(Now + lease));
		await new MatchPublicationRepository().MarkExternalPublicationFailed(db, 21, 2, null, "gone", default);
		Assert.Empty(await Pending(Now.AddDays(1)));

		db.ChangeTracker.Clear();
		List<MatchPublication> rows = await db.MatchPublications.AsNoTracking().OrderBy(p => p.MatchId).ToListAsync();
		Assert.Equal((2, true, null, null), (rows[0].Attempts, rows[0].PublishedAt != null, rows[0].NextAttemptAt, rows[0].LastError));
		Assert.Equal((2, false, null, "gone"), (rows[1].Attempts, rows[1].PublishedAt != null, rows[1].NextAttemptAt, rows[1].LastError));
	}
}
