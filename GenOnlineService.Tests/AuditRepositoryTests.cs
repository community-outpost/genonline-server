using Database;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;
using Xunit;

namespace GenOnlineService.Tests;

public class AuditRepositoryTests
{
	private static readonly ModerationActor s_staff = ModerationActor.Api(7);

	// The source is longer than its column, so the database refuses the row
	private static readonly ModerationActor s_refused = new ModerationActor { Kind = AuditActorKinds.User, UserID = 7, Name = "user:7", Source = new string('x', 40) };

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedWriteThrowsOrIsOnlyReportedAndLeavesNothingToSave(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		await Assert.ThrowsAsync<DbUpdateException>(() => ProbeServices.Audit.AddAuditEntry(db, s_refused, "first", AuditTargetKinds.Setting, null, null));
		Assert.Empty(db.ChangeTracker.Entries());

		await ProbeServices.Audit.LogAction(db, s_refused, "second", AuditTargetKinds.Lobby, 1, null);
		Assert.Empty(db.ChangeTracker.Entries());

		await ProbeServices.Audit.LogAction(db, s_staff, "third", AuditTargetKinds.Lobby, 1, "", new { members = 2 });
		Assert.Empty(db.ChangeTracker.Entries());
		AuditLogEntry row = await db.AuditLog.AsNoTracking().SingleAsync();
		Assert.Equal(("third", AuditActorKinds.User, (long?)7, "user:7", ModerationSources.Api), (row.Action, row.ActorKind, row.ActorID, row.Actor, row.Source));
		Assert.Equal((AuditTargetKinds.Lobby, (long?)1, (string?)null, "{\"members\": 2}"), (row.TargetKind, row.TargetID, row.Reason, row.Details));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AddedRowsWaitForTheCallersSave(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;

		ProbeServices.Audit.AddEntry(db, s_staff, "one", AuditTargetKinds.User, 1, "why", null, now);
		ProbeServices.Audit.AddAuditRow(db, Database.AuditEntries.Of(s_staff, "two", AuditTargetKinds.User, 1, null, null, now));
		Assert.False(await db.AuditLog.AnyAsync());

		await db.SaveChangesAsync();
		Assert.Equal(["one", "two"], await db.AuditLog.OrderBy(e => e.Action).Select(e => e.Action).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnInspectionIsLoggedOncePerActorPlayerAndWindow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		TimeSpan window = TimeSpan.FromMinutes(10);

		Assert.True(await ProbeServices.Audit.LogInspection(db, s_staff, 1, now, window));
		Assert.False(await ProbeServices.Audit.LogInspection(db, s_staff, 1, now.AddMinutes(9), window));
		Assert.True(await ProbeServices.Audit.LogInspection(db, s_staff, 2, now, window));
		Assert.True(await ProbeServices.Audit.LogInspection(db, ModerationActor.Api(8), 1, now, window));
		Assert.True(await ProbeServices.Audit.LogInspection(db, s_staff, 1, now.AddMinutes(11), window));
		Assert.Equal(4, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.PlayerInspect));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EveryFilterOfTheStaffLogNarrowsIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var token = new ModerationActor { Kind = AuditActorKinds.ServiceAccount, UserID = 7, Name = "service_account:7", Source = ModerationSources.Api };
		void Row(ModerationActor actor, string action, string kind, long target, int day) =>
			ProbeServices.Audit.AddEntry(db, actor, action, kind, target, null, null, start.AddDays(day));
		Row(s_staff, "a", AuditTargetKinds.User, 1, 0);
		await db.SaveChangesAsync();
		Row(token, "b", AuditTargetKinds.User, 1, 1);
		await db.SaveChangesAsync();
		Row(ModerationActor.Api(8), "c", AuditTargetKinds.Lobby, 1, 2);
		await db.SaveChangesAsync();
		Row(s_staff, "d", AuditTargetKinds.User, 2, 3);
		await db.SaveChangesAsync();

		async Task<string> Page(long? actor = null, long? target = null, string? action = null, long? after = null, int limit = 10, string? kind = null, AuditFilter? filter = null) =>
			String.Concat((await ProbeServices.Audit.GetAuditEvents(db, actor, target, action, after, limit, kind, filter)).Select(e => e.Action));

		long third = await db.AuditLog.Where(e => e.Action == "c").Select(e => e.ID).SingleAsync();
		Assert.Equal("dcba", await Page());
		Assert.Equal("dc", await Page(limit: 2));
		Assert.Equal("ba", await Page(after: third));
		Assert.Equal("da", await Page(actor: 7)); // the service account keeps its own id in the same column
		Assert.Equal("cba", await Page(target: 1));
		Assert.Equal("ba", await Page(target: 1, kind: AuditTargetKinds.User));
		Assert.Equal("b", await Page(action: "b"));
		Assert.Equal("dca", await Page(filter: new([7, 8], null, null, null)));
		Assert.Equal("ba", await Page(filter: new(null, [1], null, null)));
		Assert.Equal("cb", await Page(filter: new(null, null, start.AddDays(1), start.AddDays(3))));
		Assert.Equal("", await Page(filter: new([], null, null, null)));
	}

	[Fact]
	public void TheActorsContextAndGroupJoinTheDetails()
	{
		var group = Guid.NewGuid();
		var actor = new ModerationActor { Kind = AuditActorKinds.Discord, Name = "discord", Source = ModerationSources.Discord, Context = "channel:3", Group = new SanctionGroup(group, 2) };

		JsonNode details = JsonNode.Parse(Database.AuditEntries.Of(actor, "ban", AuditTargetKinds.User, 1, null, new { days = 3 }, DateTime.UtcNow).Details!)!;
		Assert.Equal((3, "channel:3", group.ToString(), 2), ((int)details["days"]!, (string)details["context"]!, (string)details["group"]!["id"]!, (int)details["group"]!["size"]!));
		Assert.Null(Database.AuditEntries.Of(s_staff, "ban", AuditTargetKinds.User, 1, null, null, DateTime.UtcNow).Details);
	}
}
