using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class ConnectionReportProbeTests
{
	private static ConnectionReport Report(long reporter, long target, int attempt, string outcome) =>
		new() { ReporterID = reporter, LobbyID = 7, TargetUserID = target, Attempt = attempt, Outcome = outcome, Transport = "direct", IpVersion = 4 };

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARepeatedReportReplacesTheFirstAndOldOnesExpire(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		await new ConnectionReportRepository(ProbeServices.Audit).Upsert(db, Report(10, 20, 1, ConnectionReportOutcomes.Failed));
		ConnectionReport first = Assert.Single(await new ConnectionReportRepository(ProbeServices.Audit).GetByLobby(db, 7));
		await new ConnectionReportRepository(ProbeServices.Audit).Upsert(db, Report(10, 20, 1, ConnectionReportOutcomes.ConnectedRelay));
		await new ConnectionReportRepository(ProbeServices.Audit).Upsert(db, Report(20, 10, 1, ConnectionReportOutcomes.ConnectedDirect));
		await new ConnectionReportRepository(ProbeServices.Audit).Upsert(db, Report(10, 20, 2, ConnectionReportOutcomes.Disconnected));
		await new ConnectionReportRepository(ProbeServices.Audit).Upsert(db, Report(30, 40, 1, ConnectionReportOutcomes.Failed));

		List<ConnectionReport> rows = await new ConnectionReportRepository(ProbeServices.Audit).GetByLobby(db, 7);
		Assert.Equal([(10L, 1, "connected_relay"), (20L, 1, "connected_direct"), (10L, 2, "disconnected"), (30L, 1, "failed")], rows.Select(r => (r.ReporterID, r.Attempt, r.Outcome)));
		Assert.Equal((first.ID, first.CreatedAt), (rows[0].ID, rows[0].CreatedAt));
		Assert.Equal(3, (await new ConnectionReportRepository(ProbeServices.Audit).GetByPlayer(db, 20)).Count);
		Assert.Equal(2, (await new ConnectionReportRepository(ProbeServices.Audit).GetByLobby(db, 7, 2)).Count);

		Assert.Equal(0, await new ConnectionReportRepository(ProbeServices.Audit).PurgeExpired(db, DateTime.UtcNow.AddDays(29)));
		Assert.Equal(1, await new ConnectionReportRepository(ProbeServices.Audit).DeleteUserData(db, 40));
		Assert.Equal(3, await new ConnectionReportRepository(ProbeServices.Audit).PurgeExpired(db, DateTime.UtcNow.AddDays(31)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALookupIsLoggedOncePerWindow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		ModerationActor console = new() { Name = "console", Source = "cli" };
		DateTime now = DateTime.UtcNow;
		Task<bool> Look(long lobby, DateTime at) => new ConnectionReportRepository(ProbeServices.Audit).LogLookup(db, console, AuditTargetKinds.Lobby, lobby, "lobby", at, TimeSpan.FromMinutes(10));

		Assert.True(await Look(7, now));
		Assert.False(await Look(7, now));
		Assert.True(await Look(8, now));
		Assert.True(await Look(7, now.AddMinutes(11)));
		Assert.Equal(3, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.ConnectionLookup));
	}
}
