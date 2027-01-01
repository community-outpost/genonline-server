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
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class SanctionEscalateRouteTests
{
	[Fact]
	public void TheEscalateRouteIsAPostOnTheSanctionForBanHoldersOnly()
	{
		MethodInfo escalate = typeof(ModerationController).GetMethod(nameof(ModerationController.EscalateSanction))!;
		Assert.Equal("~/api/v1/sanctions/{sanctionID:long}/escalate", escalate.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpPostAttribute>()!.Template);
		Assert.Equal([Permissions.ModerationBan], escalate.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);
	}
}

[Collection(AdminAreaCollection.Name)]
public class SanctionEscalateProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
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

	private static async Task<(long Admin, long Moderator, long Player)> Seed(AppDbContext db)
	{
		long admin = await AddUser(db, "Chief", 1101);
		long moderator = await AddUser(db, "Warden", 1102);
		long player = await AddUser(db, "Player", 1103);
		db.UserRoles.Add(new UserRole { UserID = admin, Role = StaffRoles.Admin, GrantedAt = DateTime.UtcNow });
		db.UserRoles.Add(new UserRole { UserID = moderator, Role = StaffRoles.Moderator, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		return (admin, moderator, player);
	}

	private static async Task<Sanction> AddSanction(AppDbContext db, long user, long by, string type, DateTime? expires, string source = AuthoritySources.Local, DateTime? lifted = null)
	{
		var sanction = new Sanction { UserID = user, Type = type, Source = source, Reason = "toxic chat", CreatedByKind = AuditActorKinds.User, CreatedByID = by, CreatedAt = DateTime.UtcNow.AddDays(-1), ExpiresAt = expires, LiftedAt = lifted };
		db.Sanctions.Add(sanction);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return sanction;
	}

	private static readonly EscalateSanctionRequest Week = new EscalateSanctionRequest { DurationS = 7 * 86400, Reason = "repeated abuse", ChangeReason = "kept going after the mute" };

	// The process-wide rank cache (StaffRoles) is shared, so these run one at a time
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnActiveMuteIsLiftedAsEscalatedAndTheBanThatReplacesItIsAuditedOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long moderator, long player) = await Seed(db);
		Sanction mute = await AddSanction(db, player, moderator, SanctionTypes.Mute, DateTime.UtcNow.AddDays(1));
		var factory = new OneContextFactory(probe);

		Result<CreateSanctionResponse> escalated = await ProbeServices.Sanctions(factory).EscalateAsync(SanctionActions.ApiActorOf(admin), mute.ID, Week, Granting(Permissions.ModerationBan));

		Assert.True(escalated.Ok, escalated.Code);
		long banID = escalated.Data!.SanctionId;
		Sanction lifted = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute.ID);
		Assert.NotNull(lifted.LiftedAt);
		Assert.Equal(admin, lifted.LiftedByID);
		Assert.Equal(Database.SanctionRules.EscalatedLiftReason, lifted.LiftReason);
		Sanction ban = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == banID);
		Assert.Equal(SanctionTypes.Ban, ban.Type);
		Assert.Equal(AuthoritySources.Local, ban.Source);
		Assert.Equal("repeated abuse", ban.Reason);
		Assert.Equal(admin, ban.CreatedByID);
		Assert.Equal(mute.ID, ban.ReplacesID);
		Assert.Equal(DateTime.UtcNow.AddDays(7), ban.ExpiresAt!.Value, TimeSpan.FromMinutes(1));

		AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync();
		Assert.Equal(ModerationActions.SanctionEscalate, entry.Action);
		Assert.Equal(player, entry.TargetID);
		Assert.Equal(admin, entry.ActorID);
		Assert.Equal("kept going after the mute", entry.Reason);
		JsonElement details = JsonDocument.Parse(entry.Details!).RootElement;
		Assert.Equal(mute.ID, details.GetProperty("mute_id").GetInt64());
		Assert.Equal(banID, details.GetProperty("ban_id").GetInt64());
		Assert.Equal(ban.ExpiresAt!.Value, details.GetProperty("expires_at").GetDateTime(), TimeSpan.FromSeconds(1));

		Result<SanctionsResponse> listed = await ProbeServices.Sanctions(factory).ListAsync(player, activeOnly: false);
		Assert.Equal(mute.ID, listed.Data!.Sanctions.Single(s => s.Id == banID).ReplacesId);
		Assert.Null(listed.Data.Sanctions.Single(s => s.Id == mute.ID).ReplacesId);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APermanentEscalationGivesTheBanNoEndWhileAnotherBanIsActive(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, _, long player) = await Seed(db);
		Sanction mute = await AddSanction(db, player, admin, SanctionTypes.Mute, DateTime.UtcNow.AddDays(1));
		await AddSanction(db, player, admin, SanctionTypes.Ban, DateTime.UtcNow.AddDays(1));

		Result<CreateSanctionResponse> escalated = await ProbeServices.Sanctions(new OneContextFactory(probe)).EscalateAsync(SanctionActions.ApiActorOf(admin), mute.ID,
			Week with { DurationS = null, Permanent = true }, Granting(Permissions.ModerationBan));

		Assert.True(escalated.Ok, escalated.Code);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == escalated.Data!.SanctionId)).ExpiresAt);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedEscalationChangesNothingAndWritesNoAuditRow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long moderator, long player) = await Seed(db);
		var factory = new OneContextFactory(probe);
		DateTime end = DateTime.UtcNow.AddDays(1);
		Sanction mute = await AddSanction(db, player, moderator, SanctionTypes.Mute, end);
		Sanction ban = await AddSanction(db, player, admin, SanctionTypes.Ban, end);
		Sanction kick = await AddSanction(db, player, admin, SanctionTypes.Kick, DateTime.UtcNow.AddDays(-1));
		Sanction lifted = await AddSanction(db, player, admin, SanctionTypes.Mute, end, lifted: DateTime.UtcNow.AddHours(-1));
		Sanction expired = await AddSanction(db, player, admin, SanctionTypes.Mute, DateTime.UtcNow.AddHours(-1));
		Sanction epic = await AddSanction(db, player, admin, SanctionTypes.Mute, end, source: AuthoritySources.Upstream("epic"));
		Sanction eac = await AddSanction(db, player, admin, SanctionTypes.Mute, end, source: AuthoritySources.Upstream("eac"));
		Sanction staffMute = await AddSanction(db, admin, admin, SanctionTypes.Mute, end);
		int sanctions = await db.Sanctions.CountAsync();

		async Task<string?> Refusal(long sanctionID, EscalateSanctionRequest request, long by, params string[] permissions)
		{
			Result<CreateSanctionResponse> result = await ProbeServices.Sanctions(factory).EscalateAsync(SanctionActions.ApiActorOf(by), sanctionID, request, Granting(permissions));
			Assert.False(result.Ok);
			return result.Code;
		}

		Assert.Equal(ErrorCodes.Forbidden, await Refusal(mute.ID, Week, moderator, Permissions.ModerationKick, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(kick.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(lifted.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(expired.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(epic.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(eac.ID, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(Int64.MaxValue, Week, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, await Refusal(staffMute.ID, Week, moderator, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, Week with { ChangeReason = " " }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, Week with { Reason = "" }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, Week with { DurationS = null }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, Week with { DurationS = 90 }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, Week with { Permanent = true }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.ModerationReasonTooLong, await Refusal(mute.ID, Week with { ChangeReason = new string('x', ModerationManager.MaximumReasonLength + 1) }, admin, Permissions.ModerationBan));

		Assert.Equal(sanctions, await db.Sanctions.CountAsync());
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute.ID)).LiftedAt);
		Assert.Equal(0, await db.AuditLog.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnEscalatedMuteStaysUpheldInTheReporterScoreEvenWhenAnAppealAgainstItIsLiftedLater(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, _, long player) = await Seed(db);
		long reporter = await AddUser(db, "Reporter", 1104);
		Sanction mute = await AddSanction(db, player, admin, SanctionTypes.Mute, DateTime.UtcNow.AddDays(1));
		var decided = new ModerationCase { UserID = player, Status = ModerationCaseStatuses.Closed, OpenedAt = DateTime.UtcNow, ClosedAt = DateTime.UtcNow, Outcome = ModerationCaseOutcomes.Sanctioned, SanctionID = mute.ID };
		db.ModerationCases.Add(decided);
		await db.SaveChangesAsync();
		db.PlayerReports.Add(new PlayerReport
		{
			ReporterID = reporter, ReportedUserID = player, Status = PlayerReportStatuses.Actioned, CaseID = decided.ID, MatchID = 1, Category = PlayerReportCategories.Cheating,
			CreatedAt = DateTime.UtcNow, ResolvedAt = DateTime.UtcNow
		});
		await db.SaveChangesAsync();
		(_, Appeal? appeal) = await ProbeServices.AppealRows.Open(db, player, mute.ID, "please", DateTime.UtcNow);

		Assert.True((await ProbeServices.Sanctions(new OneContextFactory(probe)).EscalateAsync(SanctionActions.ApiActorOf(admin), mute.ID, Week, Granting(Permissions.ModerationBan))).Ok);
		Assert.Equal(AppealOutcome.Done, await ProbeServices.AppealRows.Decide(db, appeal!.ID, AppealStatuses.Lifted, "fine", null, SanctionActions.ApiActorOf(admin), DateTime.UtcNow));

		Assert.Equal(new Database.ReporterScore(1, 1), (await ProbeServices.ReporterRows.For(db, [reporter]))[reporter]);
	}
}
