using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class AntiCheatQueueTests
{
	private static readonly AntiCheatRepository Queue = new(ProbeServices.RuleEvents);
	private const string HwidReason = "Logged in with potentially spoofed HWID 0";

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ASignInFindingWaitsOncePerPlayerAndReason(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 0, HwidReason);
		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 0, HwidReason);
		Assert.Equal(1, await db.AnticheatProbeReports.CountAsync());

		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 0, "another reason");
		await Queue.FlagAccountForReview_SuspectProbes(db, 8, 0, HwidReason);
		Assert.Equal(3, await db.AnticheatProbeReports.CountAsync());

		// a finding staff decided is raised again by the next sign-in
		await db.AnticheatProbeReports.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, DateTime.UtcNow));
		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 0, HwidReason);
		Assert.Equal(4, await db.AnticheatProbeReports.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TwoSignInsAtOnceLeaveOneFinding(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext holder = probe.Open();
		var player = new User { Username = "Player", UsernameNormalized = "player", NameTag = 1 };
		holder.Users.Add(player);
		await holder.SaveChangesAsync();

		// both sign-ins wait for the player, so neither has stored its finding when the other starts
		await using var held = await holder.Database.BeginTransactionAsync();
		await CaseRepository.LockPlayer(holder, player.ID, default);
		await using AppDbContext first = probe.Open();
		await using AppDbContext second = probe.Open();
		Task signIns = Task.WhenAll(
			Queue.FlagAccountForReview_SuspectProbes(first, player.ID, 0, HwidReason),
			Queue.FlagAccountForReview_SuspectProbes(second, player.ID, 0, HwidReason));
		await using AppDbContext watcher = probe.Open();
		await UntilWaitingOnALock(watcher, 2);
		await held.CommitAsync();
		await signIns;

		Assert.Equal(1, await watcher.AnticheatProbeReports.CountAsync());
	}

	private static async Task UntilWaitingOnALock(AppDbContext db, int connections)
	{
		DateTime end = DateTime.UtcNow.AddSeconds(30);
		while (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync() < connections)
		{
			Assert.True(DateTime.UtcNow < end, "the connections did not wait on a lock in time");
			await Task.Delay(50);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AMatchFindingIsKeptEveryTime(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 5, "Malformed probe response (Type 2)");
		await Queue.FlagAccountForReview_SuspectProbes(db, 7, 5, "Malformed probe response (Type 2)");
		Assert.Equal(2, await db.AnticheatProbeReports.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSweepClosesOnlyWaitingRowsTheAllowListCovers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime decided = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
		DateTime now = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);

		AnticheatModuleReport Module(string name, string path) => new() { UserId = 7, MatchId = 1, ModuleName = name, ModulePath = path };
		AnticheatModuleReport staff = Module("ntdll.dll", "c:/windows/system32");
		(staff.ReviewedAt, staff.ReviewedBy, staff.CaseID) = (decided, 99, 5);
		db.AnticheatModuleReports.AddRange(Module("kernel32.dll", "c:/windows/system32"), Module("cheat.dll", "c:/users/player/desktop"), Module("steamclient.dll", "c:/users/player/desktop"), staff);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		Assert.Equal(1, await Queue.CloseAllowedModules(db, now));
		Assert.Equal(0, await Queue.CloseAllowedModules(db, now));

		Dictionary<string, AnticheatModuleReport> rows = await db.AnticheatModuleReports.ToDictionaryAsync(r => r.ModuleName);
		Assert.Equal((now, null, null), (rows["kernel32.dll"].ReviewedAt, rows["kernel32.dll"].ReviewedBy, rows["kernel32.dll"].CaseID));
		Assert.Null(rows["cheat.dll"].ReviewedAt);
		Assert.Null(rows["steamclient.dll"].ReviewedAt);
		Assert.Equal((decided, 99L, 5L), (rows["ntdll.dll"].ReviewedAt, rows["ntdll.dll"].ReviewedBy, rows["ntdll.dll"].CaseID));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSweepLeavesThePlayersOfOpenCasesAlone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
		foreach (long user in new long[] { 7, 8, 9 })
		{
			db.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = user, MatchId = 1, ModuleName = "kernel32.dll", ModulePath = "c:/windows/system32" });
		}
		db.ModerationCases.AddRange(
			new ModerationCase { UserID = 7, Status = ModerationCaseStatuses.Open, OpenedAt = now, EscalatedAt = now },
			new ModerationCase { UserID = 8, Status = ModerationCaseStatuses.Closed, OpenedAt = now, ClosedAt = now });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		Assert.Equal(2, await Queue.CloseAllowedModules(db, now));
		Assert.Equal(7, Assert.Single(await db.AnticheatModuleReports.Where(r => r.ReviewedAt == null).ToListAsync()).UserId);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSweepWaitsForACaseThatIsBeingOpened(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext staff = probe.Open();
		DateTime now = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
		var player = new User { Username = "Player", UsernameNormalized = "player", NameTag = 1 };
		staff.Users.Add(player);
		await staff.SaveChangesAsync();
		staff.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = player.ID, MatchId = 1, ModuleName = "kernel32.dll", ModulePath = "c:/windows/system32" });
		await staff.SaveChangesAsync();

		// a claim locks the player, reads the waiting findings and only then commits its case
		await using var claim = await staff.Database.BeginTransactionAsync();
		await CaseRepository.LockPlayer(staff, player.ID, default);
		staff.ModerationCases.Add(new ModerationCase { UserID = player.ID, Status = ModerationCaseStatuses.Open, OpenedAt = now });
		await staff.SaveChangesAsync();

		await using AppDbContext sweeper = probe.Open();
		Task<int> sweep = Queue.CloseAllowedModules(sweeper, now);
		await using AppDbContext watcher = probe.Open();
		await UntilWaitingOnALock(watcher, 1);
		await claim.CommitAsync();

		Assert.Equal(0, await sweep);
		Assert.Equal(1, await watcher.AnticheatModuleReports.CountAsync(r => r.ReviewedAt == null));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSweepKeepsTheOldestOfRepeatedSignInFindings(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);

		AnticheatProbeReport Finding(long user, long match, string reason, DateTime? reviewed = null) => new() { UserId = user, MatchId = match, Reason = reason, ReviewedAt = reviewed };
		AnticheatProbeReport[] kept =
		[
			Finding(7, 0, HwidReason, now.AddDays(-1)), Finding(7, 0, HwidReason), Finding(7, 0, "another reason"), Finding(8, 0, HwidReason), Finding(7, 5, HwidReason), Finding(7, 5, HwidReason)
		];
		foreach (AnticheatProbeReport row in kept)
		{
			db.AnticheatProbeReports.Add(row);
			await db.SaveChangesAsync();
		}
		db.AnticheatProbeReports.AddRange(Finding(7, 0, HwidReason), Finding(7, 0, HwidReason));
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		Assert.Equal(2, await Queue.CloseRepeatedDeviceFindings(db, now));

		long[] waiting = await db.AnticheatProbeReports.Where(r => r.ReviewedAt == null).OrderBy(r => r.ReportId).Select(r => r.ReportId).ToArrayAsync();
		Assert.Equal(kept.Skip(1).Select(r => r.ReportId), waiting);
	}
}
