using System.Reflection;
using GenOnlineService.Api;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GenOnlineService.Tests;

public class ModeratorStatsRuleTests
{
	private static readonly DateTime Now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void ThePeriodIsTheLastThirtyDaysByDefaultAndAtMostAYear()
	{
		(DateTime from, DateTime to, Failure? failure) = ModeratorStatsController.ReadPeriod(null, null, Now);
		Assert.Null(failure);
		Assert.Equal((Now.AddDays(-30), Now), (from, to));

		(from, to, failure) = ModeratorStatsController.ReadPeriod("2026-11-01", "2026-11-30", Now);
		Assert.Null(failure);
		Assert.Equal((new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)), (from, to));

		Assert.NotNull(ModeratorStatsController.ReadPeriod("2025-01-01", "2026-11-30", Now).Failure);
		Assert.NotNull(ModeratorStatsController.ReadPeriod("2026-12-01", "2026-11-01", Now).Failure);
		Assert.NotNull(ModeratorStatsController.ReadPeriod("yesterday", null, Now).Failure);
		Assert.NotNull(ModeratorStatsController.ReadPeriod(null, "soon", Now).Failure);
	}

	[Fact]
	public void TheMedianTakesTheMiddleOrTheMeanOfTheTwoMiddles()
	{
		Assert.Null(Database.ModeratorStatsQueries.Median([]));
		Assert.Equal(5, Database.ModeratorStatsQueries.Median([9, 1, 5]));
		Assert.Equal(4, Database.ModeratorStatsQueries.Median([1, 3, 5, 100]));
	}

	[Fact]
	public void OnlyItsOwnPermissionOpensTheStatsAndAdminsHoldItByDefault()
	{
		Assert.Equal([Permissions.ModerationStats], typeof(ModeratorStatsController).GetMethod(nameof(ModeratorStatsController.Get))!.GetCustomAttribute<ApiPermissionAttribute>()!.AnyOf);
		Assert.Contains(Permissions.ModerationStats, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.DoesNotContain(Permissions.ModerationStats, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
		Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.ModerationStats);
		Assert.Equal(Permissions.ModerationStats, Portal.Client.PortalPermissions.Stats);
	}
}

[Collection(AdminAreaCollection.Name)]
public class ModeratorStatsProbeTests
{
	private const long Player = 701, Other = 702, Third = 703;

	private static async Task<Sanction> Give(AppDbContext db, long by, long player, string type, DateTime at, long? replaces = null, string kind = AuditActorKinds.User)
	{
		var sanction = new Sanction { UserID = player, Type = type, CreatedByKind = kind, CreatedByID = by, CreatedAt = at, ExpiresAt = type == SanctionTypes.Ban ? null : at.AddDays(1), ReplacesID = replaces };
		db.Sanctions.Add(sanction);
		await db.SaveChangesAsync();
		return sanction;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EachStaffMemberGetsTheirDecisionsAndWhatHappenedToThemLater(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long warden = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 5001, StaffRoles.Moderator);
		long chief = await LiveControlsRoomProbeTests.AddUser(db, "Chief", 5002, StaffRoles.Admin);
		DateTime now = DateTime.UtcNow;

		// the warden: a mute the chief escalated, a ban lifted on appeal, a ban the chief and the warden edited, a kick, one sanction before the period
		Sanction mute = await Give(db, warden, Player, SanctionTypes.Mute, now.AddDays(-5));
		await Give(db, chief, Player, SanctionTypes.Ban, now.AddDays(-4), replaces: mute.ID);
		Sanction lifted = await Give(db, warden, Other, SanctionTypes.Ban, now.AddDays(-3));
		db.Appeals.Add(new Appeal { SanctionID = lifted.ID, UserID = Other, Text = "please", CreatedAt = now, Status = AppealStatuses.Lifted, DecidedAt = now, DecidedByID = chief });
		Sanction edited = await Give(db, warden, Third, SanctionTypes.Ban, now.AddDays(-2));
		await Give(db, warden, Third, SanctionTypes.Kick, now.AddDays(-2));
		await Give(db, warden, Third, SanctionTypes.Kick, now.AddDays(-60));
		await Give(db, warden, Third, SanctionTypes.Kick, now.AddDays(-1), kind: AuditActorKinds.Cli);
		foreach (long editor in new[] { chief, warden })
		{
			db.AuditLog.Add(Database.Moderation.Entry(SanctionActions.ApiActorOf(editor), ModerationActions.SanctionEdit, AuditTargetKinds.User, Third, "longer",
				new { sanction_id = edited.ID, type = SanctionTypes.Ban, from = new { expires_at = (DateTime?)null, reason = "x" }, to = new { expires_at = (DateTime?)null, reason = "y" } }, now));
		}

		// two cases closed by the warden, one of them with two reports that waited one and three hours
		db.ModerationCases.Add(new ModerationCase { UserID = Player, Status = ModerationCaseStatuses.Closed, OpenedAt = now, ClosedAt = now.AddDays(-5), ClosedByID = warden, Outcome = ModerationCaseOutcomes.Sanctioned, SanctionID = mute.ID });
		db.ModerationCases.Add(new ModerationCase { UserID = Other, Status = ModerationCaseStatuses.Closed, OpenedAt = now, ClosedAt = now.AddDays(-1), ClosedByID = warden, Outcome = ModerationCaseOutcomes.NoAction });
		await db.SaveChangesAsync();
		long caseID = (await db.ModerationCases.AsNoTracking().SingleAsync(c => c.UserID == Player)).ID;
		foreach (int hours in new[] { 1, 3 })
		{
			db.PlayerReports.Add(new PlayerReport
			{
				ReporterID = Other, ReportedUserID = Player, Category = PlayerReportCategories.Chat, Evidence = "{}", Status = PlayerReportStatuses.Actioned,
				CreatedAt = now.AddDays(-5).AddHours(-hours), ResolvedAt = now.AddDays(-5), CaseID = caseID
			});
		}
		await db.SaveChangesAsync();

		List<Database.ModeratorStats> stats = await Database.ModeratorStatsQueries.For(db, now.AddDays(-30), now);

		Database.ModeratorStats mine = stats.Single(s => s.StaffID == warden);
		Assert.Equal((2, 1), (mine.CasesDecided, mine.CasesNoAction));
		Assert.Equal(new Dictionary<string, int> { [SanctionTypes.Ban] = 2, [SanctionTypes.Kick] = 1, [SanctionTypes.Mute] = 1 }, mine.SanctionsByType);
		Assert.Equal((1, 1, 1), (mine.Overturned, mine.EditedLater, mine.EscalatedLater));
		Assert.Equal(2, mine.ReportsDecided);
		Assert.Equal(TimeSpan.FromHours(2).TotalSeconds, mine.MedianReportToDecisionSeconds!.Value, 3);

		Database.ModeratorStats theirs = stats.Single(s => s.StaffID == chief);
		Assert.Equal(new Dictionary<string, int> { [SanctionTypes.Ban] = 1 }, theirs.SanctionsByType);
		Assert.Equal((0, 0, 0, 0), (theirs.CasesDecided, theirs.Overturned, theirs.EditedLater, theirs.EscalatedLater));
		Assert.Null(theirs.MedianReportToDecisionSeconds);
		Assert.Equal([warden, chief], stats.Select(s => s.StaffID).ToArray());

		Database.ModeratorStats earlier = Assert.Single(await Database.ModeratorStatsQueries.For(db, now.AddDays(-90), now.AddDays(-30)));
		Assert.Equal((warden, 1), (earlier.StaffID, earlier.SanctionsByType[SanctionTypes.Kick]));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationGrantsTheStatsToEveryRoleThatReadsTheAuditLog(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider, migrate: false);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IMigrator migrator = db.GetService<IMigrator>();
		string[] migrations = db.Database.GetMigrations().ToArray();
		string stats = migrations.Single(m => m.EndsWith("_ModeratorStats", StringComparison.Ordinal));
		await migrator.MigrateAsync(migrations[Array.IndexOf(migrations, stats) - 1]);

		DateTime now = DateTime.UtcNow;
		db.StoredRoles.Add(new StoredRole { Name = "auditor", DisplayName = "Auditor", Position = 100, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRoles.Add(new StoredRole { Name = "banner", DisplayName = "Banner", Position = 101, CreatedAt = now, UpdatedAt = now, UpdatedBy = "test" });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "auditor", Permission = Permissions.AuditRead });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "banner", Permission = Permissions.ModerationBan });
		await db.SaveChangesAsync();

		await migrator.MigrateAsync();

		Assert.Equal(["auditor"], await db.StoredRolePermissions.Where(p => p.Permission == Permissions.ModerationStats).Select(p => p.Role).ToListAsync());
	}
}
