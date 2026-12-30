/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class SanctionWarningRuleTests
{
	[Fact]
	public void AWarningNeedsItsOwnPermissionWhichEveryModeratorHolds()
	{
		Assert.Equal(Permissions.ModerationWarn, SanctionActions.PermissionFor(SanctionType.Warn));
		Assert.Contains(Permissions.ModerationWarn, Permissions.Human);
		Assert.Contains(Permissions.ModerationWarn, RoleCatalog.BuiltInDefinitions.Single(r => r.Name == RoleCatalog.Moderator).Permissions);
	}

	[Fact]
	public void TheNoticeCarriesTheSanctionIdTheClientAcknowledges()
	{
		string json = JsonSerializer.Serialize(new ModerationNoticeEvent { Action = ModerationAction.Warn, Reason = "spam", SanctionId = 5 }, RealtimeJson.Create());
		Assert.Equal("{\"action\":\"warn\",\"reason\":\"spam\",\"sanction_id\":5}", json);
		Assert.Equal("{\"sanction_id\":5}", JsonSerializer.Serialize(new AcknowledgeWarningRequest { SanctionId = 5 }, RealtimeJson.Create()));
	}

	[Fact]
	public void AWarningIsNeverActiveAndNeverAppealable()
	{
		DateTime now = DateTime.UtcNow;
		Sanction warning = new Sanction { Type = SanctionTypes.Warn, Source = AuthoritySources.Local, CreatedAt = now, ExpiresAt = now };

		Assert.False(Database.SanctionRules.IsActive(warning, now));
		Assert.False(Database.Appeals.CanAppeal(warning, now));
		Assert.False(Database.SanctionRules.TrySetExpiry(warning, now.AddDays(1), now));
	}

	[Fact]
	public void AWarningIsALadderStepWithoutADuration()
	{
		OffenceRequest request = new()
		{
			Code = "chat_abuse",
			Title = "Chat abuse",
			PlayerText = "Abusive chat",
			LookbackDays = 180,
			Ladder = [new OffenceStep { Type = SanctionType.Warn }, new OffenceStep { Type = SanctionType.Mute, DurationS = 86400 }]
		};

		Assert.Null(OffenceService.Validate(request));
		Assert.NotNull(OffenceService.Validate(request with { Ladder = [new OffenceStep { Type = SanctionType.Warn, DurationS = 3600 }] }));
		Assert.NotNull(OffenceService.Validate(request with { Ladder = [new OffenceStep { Type = SanctionType.Warn, Permanent = true }] }));
		Assert.True(new OffenceStep { Type = SanctionType.Warn }.Matches(SanctionType.Warn, null));
		Assert.False(new OffenceStep { Type = SanctionType.Warn }.Matches(SanctionType.Kick, null));
		Assert.Contains(Permissions.ModerationWarn, typeof(OffencesController).GetMethod(nameof(OffencesController.Suggest))!.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);
	}

	[Fact]
	public void TheClientAcknowledgesThroughAHubMethod()
	{
		MethodInfo method = typeof(RealtimeHub).GetMethod(nameof(RealtimeHub.AcknowledgeWarning))!;
		Assert.Equal(typeof(Task<Result<Empty>>), method.ReturnType);
		Assert.Equal(typeof(AcknowledgeWarningRequest), method.GetParameters().Single().ParameterType);
	}
}

[Collection(AdminAreaCollection.Name)]
public class SanctionWarningProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	// Records every event sent through RealtimeOut with the group it went to
	public class Recorder : DispatchProxy
	{
		public string Group = "";
		public List<(string Group, string Method, object? Event)> Sent = null!;

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			lock (Sent)
			{
				Sent.Add((Group, targetMethod!.Name, args?.FirstOrDefault()));
			}
			return Task.CompletedTask;
		}
	}

	private sealed class RecordingClients(List<(string, string, object?)> sent) : IHubClients<IRealtimeClient>
	{
		private IRealtimeClient To(string group)
		{
			IRealtimeClient client = DispatchProxy.Create<IRealtimeClient, Recorder>();
			((Recorder)(object)client).Group = group;
			((Recorder)(object)client).Sent = sent;
			return client;
		}

		public IRealtimeClient All => To("all");
		public IRealtimeClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => To("all");
		public IRealtimeClient Client(string connectionId) => To(connectionId);
		public IRealtimeClient Clients(IReadOnlyList<string> connectionIds) => To(String.Join(",", connectionIds));
		public IRealtimeClient Group(string groupName) => To(groupName);
		public IRealtimeClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => To(groupName);
		public IRealtimeClient Groups(IReadOnlyList<string> groupNames) => To(String.Join(",", groupNames));
		public IRealtimeClient User(string userId) => To(userId);
		public IRealtimeClient Users(IReadOnlyList<string> userIds) => To(String.Join(",", userIds));
	}

	private sealed class RecordingHub(List<(string, string, object?)> sent) : IHubContext<RealtimeHub, IRealtimeClient>
	{
		public IHubClients<IRealtimeClient> Clients { get; } = new RecordingClients(sent);
		public IGroupManager Groups => throw new NotSupportedException();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	private static async Task<(long Moderator, long Player, long Other)> Seed(AppDbContext db)
	{
		long moderator = await AddUser(db, "Warden", 1002);
		long player = await AddUser(db, "Player", 1003);
		long other = await AddUser(db, "Other", 1004);
		db.UserRoles.Add(new UserRole { UserID = moderator, Role = StaffRoles.Moderator, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		return (moderator, player, other);
	}

	private static Task<Result<CreateSanctionResponse>> Warn(ProbeDatabase probe, long by, long target, string? reason, long? durationS = null, params string[] permissions) =>
		ProbeServices.Sanctions(new OneContextFactory(probe)).CreateAsync(by, target, new CreateSanctionRequest { Type = SanctionType.Warn, Reason = reason, DurationS = durationS },
			Granting(permissions.Length == 0 ? [Permissions.ModerationWarn] : permissions));

	// The process-wide rank cache and RealtimeOut are shared, so these run one at a time
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AWarningIsStoredAuditedAndSentToThePlayerAtOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _) = await Seed(db);
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new RecordingHub(sent));
		try
		{
			Result<CreateSanctionResponse> created = await Warn(probe, moderator, player, "mind your language");

			Assert.True(created.Ok, created.Code);
			Sanction warning = await db.Sanctions.AsNoTracking().SingleAsync(s => s.UserID == player);
			Assert.Equal(created.Data!.SanctionId, warning.ID);
			Assert.Equal(SanctionTypes.Warn, warning.Type);
			Assert.Equal(warning.CreatedAt, warning.ExpiresAt);
			Assert.Null(warning.AcknowledgedAt);
			Assert.Equal("mind your language", warning.Reason);

			AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.TargetID == player);
			Assert.Equal(ModerationActions.Warn, entry.Action);
			Assert.Equal(moderator, entry.ActorID);
			Assert.Equal("mind your language", entry.Reason);

			(string group, string method, object? notice) = Assert.Single(sent);
			Assert.Equal(RealtimeGroups.User(player), group);
			Assert.Equal(nameof(IRealtimeClient.ModerationNotice), method);
			Assert.Equal(new ModerationNoticeEvent { Action = ModerationAction.Warn, Reason = "mind your language", SanctionId = warning.ID }, notice);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AWarningWithoutThePermissionAReasonOrWithADurationIsRefused(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _) = await Seed(db);

		Assert.Equal(ErrorCodes.Forbidden, (await Warn(probe, moderator, player, "spam", null, Permissions.ModerationKick, Permissions.ModerationMute)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await Warn(probe, moderator, player, " ")).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await Warn(probe, moderator, player, "spam", 3600)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await Warn(probe, moderator, moderator, "spam")).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Warn(probe, moderator, player + 1000, "spam")).Code);

		Assert.Equal(0, await db.Sanctions.CountAsync());
		Assert.Equal(0, await db.AuditLog.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAutomatedSanctionReachesAPlayerAndSparesStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long staff, long player, _) = await Seed(db);
		db.UserRoles.Add(new UserRole { UserID = staff, Role = "admin" });
		await db.SaveChangesAsync();
		SanctionService sanctions = ProbeServices.Sanctions(new OneContextFactory(probe));
		var rule = new Database.ModerationActor { Kind = AuditActorKinds.Automation, Name = "rule", Source = ModerationSources.AutomatedRules };

		Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await sanctions.ApplyAsync(rule, staff, SanctionType.Warn, null, "spam")).Code);
		Assert.Equal(0, await db.Sanctions.CountAsync());
		Assert.Equal(0, await db.AuditLog.CountAsync());

		Assert.True((await sanctions.ApplyAsync(rule, player, SanctionType.Warn, null, "spam")).Ok);
		Assert.Equal(player, (await db.Sanctions.AsNoTracking().SingleAsync()).UserID);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AWarningNeverRestrictsThePlayerButCountsInTheHistory(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _) = await Seed(db);
		Assert.True((await Warn(probe, moderator, player, "spam")).Ok);
		DateTime now = DateTime.UtcNow;

		foreach (string type in new[] { SanctionTypes.Ban, SanctionTypes.Mute, SanctionTypes.Warn, SanctionTypes.Kick })
		{
			Assert.False(await SanctionRepository.ActiveSanctions(db, type, now).AnyAsync(s => s.UserID == player));
		}
		Assert.Null(await ProbeServices.SanctionRows.GetActivePlayBan(db, player));
		Assert.Null(await ProbeServices.SanctionRows.GetActiveMute(db, player));
		Assert.Empty(await ProbeServices.SanctionRows.GetSanctions(db, player, activeOnly: true));
		await ProbeServices.Access.Reload(db);
		Assert.Null(ProbeServices.Access.GetMute(player));
		Assert.Null(ProbeServices.Access.GetPlayBan(player));

		// a later mute is not refused as already active
		Result<CreateSanctionResponse> mute = await ProbeServices.Sanctions(new OneContextFactory(probe)).ApplyAsync(SanctionActions.ApiActorOf(moderator), player, SanctionType.Mute, 3600, "spam");
		Assert.True(mute.Ok, mute.Code);

		Result<SanctionsResponse> history = await ProbeServices.Sanctions(new OneContextFactory(probe)).ListAsync(player, activeOnly: false);
		SanctionInfo listed = history.Data!.Sanctions.Single(s => s.Type == SanctionType.Warn);
		Assert.Null(listed.ExpiresAt);
		Assert.Null(listed.AcknowledgedAt);
		Assert.Equal(2, history.Data.Sanctions.Count);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EverySignInFindsTheWarningUntilThePlayerAcknowledgesIt(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, long other) = await Seed(db);
		var factory = new OneContextFactory(probe);
		long first = (await Warn(probe, moderator, player, "first")).Data!.SanctionId;
		long second = (await Warn(probe, moderator, player, "second")).Data!.SanctionId;
		Assert.True((await Warn(probe, moderator, other, "not yours")).Ok);

		for (int signIn = 0; signIn < 2; signIn++)
		{
			Assert.Equal([first, second], (await ProbeServices.SanctionRows.UnacknowledgedWarnings(db, player)).Select(s => s.ID));
		}

		Assert.True((await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, first)).Ok);
		List<Sanction> pending = await ProbeServices.SanctionRows.UnacknowledgedWarnings(db, player);
		Assert.Equal(new ModerationNoticeEvent { Action = ModerationAction.Warn, Reason = "second", SanctionId = second }, SanctionActions.WarningNotice(Assert.Single(pending)));

		Assert.True((await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, second)).Ok);
		Assert.Empty(await ProbeServices.SanctionRows.UnacknowledgedWarnings(db, player));
		Assert.Single(await ProbeServices.SanctionRows.UnacknowledgedWarnings(db, other));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyThePlayersOwnWarningIsAcknowledgedAndARepeatChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, long other) = await Seed(db);
		var factory = new OneContextFactory(probe);
		long mine = (await Warn(probe, moderator, player, "spam")).Data!.SanctionId;
		long theirs = (await Warn(probe, moderator, other, "spam")).Data!.SanctionId;
		long mute = (await ProbeServices.Sanctions(factory).ApplyAsync(SanctionActions.ApiActorOf(moderator), player, SanctionType.Mute, 3600, "spam")).Data!.SanctionId;

		Assert.Equal(ErrorCodes.InvalidArgument, (await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, 0)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, -1)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, theirs + 1000)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, theirs)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, mute)).Code);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == theirs)).AcknowledgedAt);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute)).AcknowledgedAt);

		Assert.True((await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, mine)).Ok);
		DateTime acknowledged = (await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mine)).AcknowledgedAt!.Value;
		Assert.Equal(DateTime.UtcNow, acknowledged, TimeSpan.FromMinutes(1));

		Assert.True((await ProbeServices.Sanctions(factory).AcknowledgeWarningAsync(player, mine)).Ok);
		Assert.Equal(acknowledged, (await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mine)).AcknowledgedAt);
		Assert.Equal(acknowledged, (await ProbeServices.Sanctions(factory).ListAsync(player, activeOnly: false)).Data!.Sanctions.Single(s => s.Id == mine).AcknowledgedAt);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AWarningCannotBeEditedLiftedOrEscalatedByAnyPermission(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _) = await Seed(db);
		var factory = new OneContextFactory(probe);
		long warning = (await Warn(probe, moderator, player, "spam")).Data!.SanctionId;
		Func<string, Task<Failure?>> everything = Granting(Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan);

		Result<Empty> edited = await ProbeServices.Sanctions(factory).EditAsync(SanctionActions.ApiActorOf(moderator), warning,
			new EditSanctionRequest { ExpiresAt = DateTime.UtcNow.AddDays(1), Reason = "other", ChangeReason = "why" }, everything);
		Result<Empty> lifted = await ProbeServices.Sanctions(factory).LiftAsync(moderator, warning, "why", everything);
		Result<CreateSanctionResponse> escalated = await ProbeServices.Sanctions(factory).EscalateAsync(SanctionActions.ApiActorOf(moderator), warning,
			new EscalateSanctionRequest { Permanent = true, Reason = "cheating", ChangeReason = "why" }, everything);

		Assert.Equal(ErrorCodes.NotFound, edited.Code);
		Assert.Equal(ErrorCodes.NotFound, lifted.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, escalated.Code);
		Assert.Equal(1, await db.Sanctions.CountAsync());
		Sanction saved = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == warning);
		Assert.Equal("spam", saved.Reason);
		Assert.Equal(saved.CreatedAt, saved.ExpiresAt);
		Assert.Null(saved.LiftedAt);
		Assert.Equal(1, await db.AuditLog.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMigrationGivesTheWarnPermissionToEveryRoleThatMayKick(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider, migrate: false);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		IMigrator migrator = db.GetService<IMigrator>();
		string[] migrations = db.Database.GetMigrations().ToArray();
		string warning = migrations.Single(m => m.EndsWith("_SanctionWarning", StringComparison.Ordinal));
		await migrator.MigrateAsync(migrations[Array.IndexOf(migrations, warning) - 1]);

		DateTime now = DateTime.UtcNow;
		await OldSchemaRoles.AddAsync(db, "kicker", "Kicker", 100, now);
		await OldSchemaRoles.AddAsync(db, "muter", "Muter", 101, now);
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "kicker", Permission = Permissions.ModerationKick });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "muter", Permission = Permissions.ModerationMute });
		await db.SaveChangesAsync();

		await migrator.MigrateAsync();

		Assert.Equal(["kicker"], await db.StoredRolePermissions.Where(p => p.Permission == Permissions.ModerationWarn).Select(p => p.Role).ToListAsync());
	}
}
