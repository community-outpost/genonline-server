using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Contracts;
using GenOnlineService.Service;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// What a player reports about a match (result, events, files) and what the page of one match shows, against stored rows
public class MatchReportsProbeTests
{
	private const long MatchID = 77, Stranger = 999999;
	private const string Key = "screenshots/a_loadscreen_77_1.jpg";

	private sealed class Storage : IMatchDataStore
	{
		public Dictionary<string, long> Objects { get; } = [];
		public List<string> Public { get; } = [];
		public bool Down { get; set; }

		public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
		public Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken = default) => Down
			? throw new InvalidOperationException("down")
			: Task.FromResult(Objects.TryGetValue(key, out long size) ? new StoredObjectInfo(size, "image/jpeg", "etag") : null);
		public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<StoredObject?>(null);
		public Task PutAsync(string key, StoredObject value, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task MakePublicAsync(string key, CancellationToken cancellationToken = default)
		{
			Public.Add(key);
			return Task.CompletedTask;
		}
	}

	private static MatchFileService Files(ProbeDatabase probe) => new(new ProbeFactory(probe), new MatchRepository(), new MatchFileRepository());

	private static MatchReportService Reports(ProbeDatabase probe) => new(new ProbeFactory(probe),
		new LobbyManager(ProbeServices.NoRecords, null!, null!, null!, NullLogger<LobbyManager>.Instance, ProbeServices.Sessions, ProbeServices.Queue, null!, ProbeServices.Ratings, ProbeServices.LobbyClients, null!),
		ProbeServices.Sessions, new MatchRepository(), new MatchFileRepository(), new MatchEventRepository(), Files(probe), new GenOnlineService.Flags.FlagCatalog(new GenOnlineService.Flags.FlagRepository()), ProbeServices.RuleEvents);

	private static Task<Result<MatchResultResponse>> Submit(ProbeDatabase probe, long me, MatchResultRequest request) =>
		Reports(probe).SubmitResultAsync(me, MatchID, request);

	private static Task<Result<Empty>> Events(ProbeDatabase probe, long me, params MatchEventItem[] events) =>
		Reports(probe).SubmitEventsAsync(me, MatchID, new MatchEventsRequest { Events = events });

	private static Task<Result<MatchFileReportResponse>> Report(ProbeDatabase probe, IMatchDataStore? store, long me, MatchFileReportRequest request) =>
		Files(probe).ReportAsync(store, me, MatchID, request, DateTime.UtcNow);

	private static Task<bool> VerifyLoadScreen(ProbeDatabase probe, IMatchDataStore? store) => Files(probe).VerifyLoadScreenAsync(store, MatchID, 0, DateTime.UtcNow);

	private static async Task<(long First, long Second)> Seed(AppDbContext db, DateTime finished)
	{
		long first = await AddUser(db, "Hunter");
		long second = await AddUser(db, "Friend");
		MatchSeed.Add(db, MatchID, finished, players: [new SeedPlayer(first, Side: 2, Result: null!), new SeedPlayer(second, Side: 3, Result: null!)]);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return (first, second);
	}

	private static MatchResultRequest Won(long money = 500, bool won = true) => new() { Side = 2, Won = won, DurationS = 60, Stats = new MatchStats { UnitsBuilt = 7, TotalMoney = money } };

	private static async Task<string> Rows(AppDbContext db) => JsonSerializer.Serialize(await db.MatchPlayers.AsNoTracking().OrderBy(p => p.Slot).ToListAsync());

	private static async Task<MemberMetadataModel> File(AppDbContext db) => (await new MatchFileRepository().GetFile(db, MatchID, 0, Key))!.Value;

	private static Task Issue(AppDbContext db) =>
		new MatchFileRepository().AttachMatchHistoryMetadata(db, (ulong)MatchID, 0, "a_loadscreen_77_1.jpg", Key, EMetadataFileType.FILE_TYPE_SCREENSHOT, DateTime.UtcNow.AddMinutes(5));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAPlayerOfTheMatchStoresAResultAndANewBodyReplacesIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long first, _) = await Seed(db, DateTime.UtcNow);
		string before = await Rows(db);

		Assert.Equal(ErrorCodes.NotFound, (await Submit(probe, Stranger, Won())).Code);
		Assert.Equal(before, await Rows(db));

		Assert.True((await Submit(probe, first, Won())).Ok);
		MatchPlayer mine = await db.MatchPlayers.AsNoTracking().SingleAsync(p => p.UserId == first);
		Assert.Equal(MatchResults.Win, mine.Result);
		string stored = await Rows(db);
		Assert.NotEqual(before, stored);

		Assert.True((await Submit(probe, first, Won())).Ok);
		Assert.Equal(stored, await Rows(db));
		Assert.True((await Submit(probe, first, Won(money: 900))).Ok);
		Assert.NotEqual(stored, await Rows(db));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADayAfterTheEndResultsAndEventsAreRefusedAndNothingIsStored(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long first, _) = await Seed(db, DateTime.UtcNow.AddHours(-25));
		string before = await Rows(db);

		Assert.Equal(ErrorCodes.MatchResultClosed, (await Submit(probe, first, Won())).Code);
		Assert.Equal(ErrorCodes.MatchResultClosed, (await Events(probe, first, new MatchEventItem { Seq = 1, Frame = 5, Type = MatchEventTypes.Desync })).Code);
		Assert.Equal(before, await Rows(db));
		Assert.Empty(await db.MatchEvents.ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAPlayerReportsEventsAndOnlyAboutPlayersOfTheMatch(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long first, long second) = await Seed(db, DateTime.UtcNow);
		MatchEventItem Removed(long who) => new() { Seq = 1, Frame = 5, Type = MatchEventTypes.PlayerRemoved, SubjectUserId = who, Reason = MatchRemovalReasons.All.First() };

		Assert.Equal(ErrorCodes.NotFound, (await Events(probe, Stranger, Removed(second))).Code);
		Assert.False((await Events(probe, first, Removed(Stranger))).Ok);
		Assert.Empty(await db.MatchEvents.ToListAsync());

		Assert.True((await Events(probe, first, Removed(second))).Ok);
		Assert.True((await Events(probe, first, Removed(second))).Ok);
		MatchEvent stored = Assert.Single(await db.MatchEvents.AsNoTracking().ToListAsync());
		Assert.Equal((first, (long?)second), (stored.ReporterID, stored.SubjectUserID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFileIsUploadedOnlyWhenTheStorageHoldsIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long first, long second) = await Seed(db, DateTime.UtcNow);
		await Issue(db);
		var store = new Storage { Down = true };
		var uploaded = new MatchFileReportRequest { Key = Key, Result = "uploaded" };

		Assert.Equal(ErrorCodes.NotFound, (await Report(probe, store, Stranger, uploaded)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Report(probe, store, second, uploaded)).Code);
		Assert.Equal(MatchFileStatus.Issued, (await Report(probe, store, first, uploaded)).Data!.Status);
		store.Down = false;
		Assert.Equal(MatchFileStatus.Issued, (await Report(probe, store, first, uploaded)).Data!.Status);
		Assert.False(await VerifyLoadScreen(probe, store));
		Assert.Empty(store.Public);

		store.Objects[Key] = 10;
		Assert.Equal(MatchFileStatus.Uploaded, (await Report(probe, store, first, uploaded)).Data!.Status);
		Assert.Equal((EMetadataFileStatus.FILE_STATUS_UPLOADED, (long?)10), ((await File(db)).file_status, (await File(db)).file_size));
		Assert.Equal([Key], store.Public);
		Assert.Equal(MatchFileStatus.Uploaded, (await Report(probe, store, first, new MatchFileReportRequest { Key = Key, Result = "failed", Reason = "network" })).Data!.Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStoredLoadScreenCountsWithoutAReport(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db, DateTime.UtcNow);
		await Issue(db);
		var store = new Storage();
		store.Objects[Key] = 10;

		Assert.False(await VerifyLoadScreen(probe, null));
		Assert.True(await VerifyLoadScreen(probe, store));
		Assert.Equal(EMetadataFileStatus.FILE_STATUS_UPLOADED, (await File(db)).file_status);
		Assert.Equal([Key], store.Public);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AfterARestartAWaitingFileIsCheckedOnceItsUrlExpired(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db, DateTime.UtcNow);
		await Issue(db);
		var store = new Storage { Down = true };
		MatchFileService restarted = Files(probe);
		await restarted.RecoverAsync(DateTime.UtcNow);

		Assert.Equal(0, await restarted.CheckDueAsync(store, DateTime.UtcNow));
		// the storage is down: the file stays waiting and is tried again a minute later
		DateTime due = DateTime.UtcNow.AddMinutes(7);
		Assert.Equal(0, await restarted.CheckDueAsync(store, due));
		Assert.Equal(EMetadataFileStatus.FILE_STATUS_ISSUED, (await File(db)).file_status);
		store.Down = false;
		Assert.Equal(0, await restarted.CheckDueAsync(store, due));
		Assert.Equal(1, await restarted.CheckDueAsync(store, due.AddMinutes(2)));
		Assert.Equal(EMetadataFileStatus.FILE_STATUS_MISSING, (await File(db)).file_status);
		Assert.Equal(0, await restarted.CheckDueAsync(store, due.AddMinutes(4)));
	}

	private static async Task<(int Status, JsonElement Body)> Page(ProbeDatabase probe, long match, params string[] permissions) =>
		MatchesLegacyHttpTests.Read(await MatchesLegacyHttpTests.Controller(probe, "/api/v1/matches/" + match, "", permissions).Get(match));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePageOfAMatchShowsSessionsAndModulesOnlyToStaffWhoMaySeeThem(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long first, long second) = await Seed(db, DateTime.UtcNow);
		long session = await StartSession(db, first, "auth-1", "192.0.2.7");
		await db.MatchPlayers.Where(p => p.UserId == first).ExecuteUpdateAsync(s => s.SetProperty(p => p.SessionEventId, session));
		db.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = second, MatchId = MatchID, ModuleName = "d3d8.dll", ModulePath = "/d3d8.dll", ModuleSize = 4096 });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		Task<int> Inspections() => db.AuditLog.CountAsync(e => e.Action == ModerationActions.PlayerInspect && e.TargetID == first && e.ActorID == 1);

		Assert.Equal(403, (await Page(probe, MatchID, Permissions.LobbiesRead)).Status);
		Assert.Equal(404, (await Page(probe, MatchID + 1)).Status);

		(int status, JsonElement plain) = await Page(probe, MatchID);
		Assert.Equal(200, status);
		Assert.All(plain.GetProperty("slots").EnumerateArray(), slot => Assert.False(slot.TryGetProperty("session", out _) || slot.TryGetProperty("modules", out _)));
		Assert.Equal(0, await Inspections());

		JsonElement[] staff = (await Page(probe, MatchID, Permissions.MatchHistoryRead, Permissions.PlayersInspect, Permissions.AnticheatReview)).Body.GetProperty("slots").EnumerateArray().ToArray();
		JsonElement mine = staff.Single(s => s.TryGetProperty("user_id", out JsonElement id) && id.GetInt64() == first);
		JsonElement theirs = staff.Single(s => s.TryGetProperty("user_id", out JsonElement id) && id.GetInt64() == second);
		Assert.Equal(("192.0.2.7", "NL"), (mine.GetProperty("session").GetProperty("ip").GetString(), mine.GetProperty("session").GetProperty("country").GetString()));
		Assert.Equal(0, mine.GetProperty("modules").GetArrayLength());
		Assert.False(theirs.TryGetProperty("session", out _));
		Assert.Equal("d3d8.dll", theirs.GetProperty("modules")[0].GetProperty("name").GetString());
		Assert.Equal(1, await Inspections());

		// one audit row per staff member and player within the hour
		await Page(probe, MatchID, Permissions.MatchHistoryRead, Permissions.PlayersInspect);
		Assert.Equal(1, await Inspections());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnIssuedFileIsCheckedOnceAfterItsURLExpired(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Seed(db, DateTime.UtcNow);
		var store = new Storage { Objects = { [Key] = 10 } };
		DateTime expires = DateTime.UtcNow.AddMinutes(5);
		MatchFileService issuer = Files(probe);

		await issuer.RecordAsync(EMetadataFileType.FILE_TYPE_SCREENSHOT, (ulong)MatchID, 0, new SignedUpload(new UploadTarget("https://storage.example/a"), "a_loadscreen_77_1.jpg", Key, expires));
		Assert.Equal(EMetadataFileStatus.FILE_STATUS_ISSUED, (await File(db)).file_status);

		Assert.Equal(0, await issuer.CheckDueAsync(store, expires));
		Assert.Equal(1, await issuer.CheckDueAsync(store, expires + MatchFileUploads.CheckGrace));
		Assert.Equal(EMetadataFileStatus.FILE_STATUS_UPLOADED, (await File(db)).file_status);
		Assert.Equal(0, await issuer.CheckDueAsync(store, expires.AddDays(1)));
	}
}
