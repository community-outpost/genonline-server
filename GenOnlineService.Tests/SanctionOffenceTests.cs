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
using GenOnlineService.OpenApi;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class OffenceSuggestionRuleTests
{
	private static readonly DateTime Now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
	private const long Offence = 7;
	private const int Lookback = 180;

	private static (Sanction, string?) Earlier(double daysAgo, long offence = Offence, DateTime? lifted = null, string? liftReason = null, string? appeal = null) =>
		(new Sanction { OffenceID = offence, CreatedAt = Now.AddDays(-daysAgo), LiftedAt = lifted, LiftReason = liftReason }, appeal);

	private static OffenceSuggestion Suggest(int steps, params (Sanction, string?)[] history) =>
		Database.Offences.Suggest(steps, Lookback, Offence, history, Now);

	[Fact]
	public void AFirstOffenceGetsTheFirstStep()
	{
		Assert.Equal(new OffenceSuggestion(0, 0), Suggest(4));
	}

	[Fact]
	public void EachEarlierOffenceOfThePlayerMovesOneStepUp()
	{
		Assert.Equal(new OffenceSuggestion(2, 2), Suggest(4, Earlier(10), Earlier(100)));
	}

	[Fact]
	public void TheLookbackCountsItsFirstMomentAndNothingBefore()
	{
		Assert.Equal(1, Suggest(4, Earlier(Lookback)).Count);
		Assert.Equal(0, Suggest(4, Earlier(Lookback + 1.0 / 86400)).Count);
	}

	[Fact]
	public void AnotherOffenceDoesNotCount()
	{
		Assert.Equal(0, Suggest(4, Earlier(1, offence: 8)).Count);
	}

	[Fact]
	public void ALiftedSanctionDoesNotCountButAnEscalatedOneDoes()
	{
		Assert.Equal(0, Suggest(4, Earlier(5, lifted: Now.AddDays(-4), liftReason: "mistake")).Count);
		Assert.Equal(1, Suggest(4, Earlier(5, lifted: Now.AddDays(-4), liftReason: Database.SanctionRules.EscalatedLiftReason)).Count);
	}

	[Fact]
	public void AnAppealThatLiftedOrShortenedDoesNotCountButAnUpheldOneDoes()
	{
		Assert.Equal(0, Suggest(4, Earlier(5, appeal: AppealStatuses.Shortened), Earlier(6, appeal: AppealStatuses.Lifted)).Count);
		Assert.Equal(2, Suggest(4, Earlier(5, appeal: AppealStatuses.Upheld), Earlier(6, appeal: AppealStatuses.Open)).Count);
	}

	// An escalation lifts the mute and adds a ban in the same moment, which is one offence however many rows carry it
	[Fact]
	public void AnEscalatedMuteAndTheBanThatReplacesItCountOnce()
	{
		(Sanction mute, string?) escalated = (new Sanction { ID = 1, OffenceID = Offence, CreatedAt = Now.AddDays(-5), LiftedAt = Now.AddDays(-4), LiftReason = Database.SanctionRules.EscalatedLiftReason }, null);
		(Sanction ban, string?) replacing = (new Sanction { ID = 2, OffenceID = Offence, CreatedAt = Now.AddDays(-4), ReplacesID = 1 }, null);
		(Sanction ban, string?) overturned = (replacing.ban, AppealStatuses.Lifted);

		Assert.Equal(1, Suggest(4, escalated, replacing).Count);
		Assert.Equal(1, Suggest(4, (escalated.mute, AppealStatuses.Shortened), replacing).Count);
		Assert.Equal(1, Suggest(4, escalated, overturned).Count);
	}

	[Fact]
	public void PastTheLastStepTheLastStepRepeats()
	{
		Assert.Equal(new OffenceSuggestion(1, 4), Suggest(2, Earlier(1), Earlier(2), Earlier(3), Earlier(4)));
	}

	[Fact]
	public void AStepMatchesTheSameTypeAndDurationAndAPermanentBanMatchesABanWithoutOne()
	{
		OffenceStep mute = new() { Type = SanctionType.Mute, DurationS = 86400 };
		OffenceStep forever = new() { Type = SanctionType.Ban, Permanent = true };

		Assert.True(mute.Matches(SanctionType.Mute, 86400));
		Assert.False(mute.Matches(SanctionType.Mute, 3600));
		Assert.False(mute.Matches(SanctionType.Ban, 86400));
		Assert.True(forever.Matches(SanctionType.Ban, null));
		Assert.False(forever.Matches(SanctionType.Ban, 86400));
		Assert.True(new OffenceStep { Type = SanctionType.Kick }.Matches(SanctionType.Kick, null));
	}

	private static OffenceRequest Valid() => new()
	{
		Code = "chat_abuse",
		Title = "Chat abuse",
		PlayerText = "Abusive chat",
		LookbackDays = 180,
		Ladder = [new OffenceStep { Type = SanctionType.Kick }, new OffenceStep { Type = SanctionType.Mute, DurationS = 86400 }, new OffenceStep { Type = SanctionType.Ban, Permanent = true }]
	};

	[Fact]
	public void AnOffenceNeedsACodeATextALookbackAndAValidLadder()
	{
		Assert.Null(OffenceService.Validate(Valid()));
		Assert.NotNull(OffenceService.Validate(Valid() with { Code = "Chat Abuse" }));
		Assert.NotNull(OffenceService.Validate(Valid() with { PlayerText = " " }));
		Assert.NotNull(OffenceService.Validate(Valid() with { LookbackDays = 0 }));
		Assert.NotNull(OffenceService.Validate(Valid() with { LookbackDays = Database.Offences.MaxLookbackDays + 1 }));
		Assert.NotNull(OffenceService.Validate(Valid() with { Ladder = [] }));
		Assert.NotNull(OffenceService.Validate(Valid() with { Ladder = [new OffenceStep { Type = SanctionType.Mute, Permanent = true }] }));
		Assert.NotNull(OffenceService.Validate(Valid() with { Ladder = [new OffenceStep { Type = SanctionType.Mute, DurationS = 90 }] }));
		Assert.NotNull(OffenceService.Validate(Valid() with { Ladder = [new OffenceStep { Type = SanctionType.Ban, DurationS = 3600, Permanent = true }] }));
		Assert.NotNull(OffenceService.Validate(Valid() with { Ladder = [new OffenceStep { Type = SanctionType.Kick, DurationS = 60 }] }));
	}

	[Fact]
	public void ChangingTheListNeedsTheManagePermissionAndReadingItAnySanctionPermission()
	{
		static IReadOnlyList<string> AnyOf(string method) => typeof(OffencesController).GetMethod(method)!.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf;

		Assert.Equal([Permissions.ModerationOffencesManage], AnyOf(nameof(OffencesController.Create)));
		Assert.Equal([Permissions.ModerationOffencesManage], AnyOf(nameof(OffencesController.Update)));
		Assert.Equal([Permissions.ModerationOffencesManage], AnyOf(nameof(OffencesController.Reorder)));
		Assert.Equal([Permissions.ModerationOffencesManage], AnyOf(nameof(OffencesController.Delete)));
		Assert.Contains(Permissions.ModerationKick, AnyOf(nameof(OffencesController.List)));
		Assert.Contains(Permissions.ModerationKick, AnyOf(nameof(OffencesController.Suggest)));
	}

	[Fact]
	public void AdminsHoldTheManagePermissionAndModeratorsDoNot()
	{
		Assert.Contains(Permissions.ModerationOffencesManage, RoleCatalog.Defaults.Roles[RoleCatalog.Admin].Permissions);
		Assert.DoesNotContain(Permissions.ModerationOffencesManage, RoleCatalog.Defaults.Roles[RoleCatalog.Moderator].Permissions);
	}
}

[Collection(AdminAreaCollection.Name)]
public class SanctionOffenceProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static readonly OffenceRequest ChatAbuse = new()
	{
		Code = "chat_abuse",
		Title = "Chat abuse",
		PlayerText = "Abusive chat is not allowed",
		LookbackDays = 180,
		Ladder = [new OffenceStep { Type = SanctionType.Mute, DurationS = 86400 }, new OffenceStep { Type = SanctionType.Mute, DurationS = 7 * 86400 }, new OffenceStep { Type = SanctionType.Ban, Permanent = true }]
	};

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	private static async Task<(long Admin, long Player)> Seed(AppDbContext db)
	{
		long admin = await AddUser(db, "Chief", 1001);
		long player = await AddUser(db, "Player", 1003);
		db.UserRoles.Add(new UserRole { UserID = admin, Role = StaffRoles.Admin, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		return (admin, player);
	}

	private static async Task<Sanction> AddEarlier(AppDbContext db, long player, long admin, long offence, double daysAgo)
	{
		var sanction = new Sanction { UserID = player, Type = SanctionTypes.Mute, Reason = "earlier", CreatedByKind = AuditActorKinds.User, CreatedByID = admin, CreatedAt = DateTime.UtcNow.AddDays(-daysAgo), ExpiresAt = DateTime.UtcNow.AddDays(-daysAgo + 1), OffenceID = offence };
		db.Sanctions.Add(sanction);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return sanction;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyTheManagePermissionChangesTheListAndEveryChangeIsAudited(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, _) = await Seed(db);
		var factory = new OneContextFactory(probe);
		Database.ModerationActor actor = SanctionActions.ApiActorOf(admin);
		Func<string, Task<Failure?>> moderator = Granting(Permissions.ModerationKick, Permissions.ModerationMute);
		Func<string, Task<Failure?>> manager = Granting(Permissions.ModerationOffencesManage);

		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Offences(factory).CreateAsync(actor, ChatAbuse, moderator)).Code);
		Result<OffencesResponse> created = await ProbeServices.Offences(factory).CreateAsync(actor, ChatAbuse, manager);
		Assert.True(created.Ok, created.Code);
		long first = created.Data!.Offences.Single().Id;
		long second = (await ProbeServices.Offences(factory).CreateAsync(actor, ChatAbuse with { Code = "griefing", Title = "Griefing" }, manager)).Data!.Offences[1].Id;
		Assert.Equal(GenOnlineService.Rest.RestCodes.Conflict, (await ProbeServices.Offences(factory).CreateAsync(actor, ChatAbuse, manager)).Code);

		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Offences(factory).UpdateAsync(actor, first, ChatAbuse with { Enabled = false }, moderator)).Code);
		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Offences(factory).ReorderAsync(actor, new OffenceReorderRequest { Ids = [second, first] }, moderator)).Code);
		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Offences(factory).DeleteAsync(actor, second, moderator)).Code);

		Assert.False((await ProbeServices.Offences(factory).UpdateAsync(actor, first, ChatAbuse with { Enabled = false }, manager)).Data!.Offences.Single(o => o.Id == first).Enabled);
		Assert.Equal(ErrorCodes.InvalidArgument, (await ProbeServices.Offences(factory).ReorderAsync(actor, new OffenceReorderRequest { Ids = [second] }, manager)).Code);
		Assert.Equal([second, first], (await ProbeServices.Offences(factory).ReorderAsync(actor, new OffenceReorderRequest { Ids = [second, first] }, manager)).Data!.Offences.Select(o => o.Id));
		Assert.True((await ProbeServices.Offences(factory).DeleteAsync(actor, second, manager)).Ok);

		Result<OffencesResponse> listed = await ProbeServices.Offences(factory).ListAsync(moderator);
		Assert.True(listed.Ok, listed.Code);
		Assert.Equal(ChatAbuse.Ladder, listed.Data!.Offences.Single().Ladder);
		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Offences(factory).ListAsync(Granting(Permissions.ChatLogs))).Code);

		string[] actions = await db.AuditLog.AsNoTracking().Where(e => e.TargetKind == AuditTargetKinds.Offence).OrderBy(e => e.ID).Select(e => e.Action).ToArrayAsync();
		Assert.Equal([ModerationActions.OffenceCreate, ModerationActions.OffenceCreate, ModerationActions.OffenceUpdate, ModerationActions.OffenceReorder, ModerationActions.OffenceDelete], actions);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AMuteBelowTheSuggestionKeepsTheOffenceAndTheAuditKeepsBothOutcomes(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long player) = await Seed(db);
		var factory = new OneContextFactory(probe);
		long offence = (await ProbeServices.Offences(factory).CreateAsync(SanctionActions.ApiActorOf(admin), ChatAbuse, Granting(Permissions.ModerationOffencesManage))).Data!.Offences.Single().Id;
		await AddEarlier(db, player, admin, offence, 30);

		Result<OffenceSuggestionResponse> suggested = await ProbeServices.Offences(factory).SuggestAsync(player, offence, Granting(Permissions.ModerationMute));
		Assert.True(suggested.Ok, suggested.Code);
		Assert.Equal(1, suggested.Data!.Step);
		Assert.Equal(1, suggested.Data.Count);
		Assert.Equal(7 * 86400, suggested.Data.Suggested.DurationS);

		Result<CreateSanctionResponse> created = await ProbeServices.Sanctions(factory).CreateAsync(SanctionActions.ApiActorOf(admin), player,
			new CreateSanctionRequest { Type = SanctionType.Mute, DurationS = 86400, OffenceId = offence, Suggested = 1 }, Granting(Permissions.ModerationMute));

		Assert.True(created.Ok, created.Code);
		Sanction saved = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == created.Data!.SanctionId);
		Assert.Equal(offence, saved.OffenceID);
		Assert.Equal(ChatAbuse.PlayerText, saved.Reason);
		AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.Mute && e.TargetID == player);
		JsonElement details = JsonDocument.Parse(entry.Details!).RootElement.GetProperty("offence");
		Assert.Equal(offence, details.GetProperty("id").GetInt64());
		Assert.Equal(1, details.GetProperty("step").GetInt32());
		Assert.Equal(1, details.GetProperty("shown_step").GetInt32());
		Assert.Equal("mute", details.GetProperty("suggested").GetProperty("type").GetString());
		Assert.Equal(7 * 86400, details.GetProperty("suggested").GetProperty("duration_s").GetInt64());
		Assert.Equal(86400, details.GetProperty("chosen").GetProperty("duration_s").GetInt64());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task FollowingTheSuggestionStoresNoDepartureAndADisabledOffenceCannotBePickedButStillCounts(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long player) = await Seed(db);
		var factory = new OneContextFactory(probe);
		Func<string, Task<Failure?>> manager = Granting(Permissions.ModerationOffencesManage);
		long offence = (await ProbeServices.Offences(factory).CreateAsync(SanctionActions.ApiActorOf(admin), ChatAbuse, manager)).Data!.Offences.Single().Id;
		Sanction deleted = await AddEarlier(db, player, admin, offence, 10);
		Assert.True(await ProbeServices.SanctionRows.DeleteSanctionRecord(db, null, deleted.ID, "entered by mistake", SanctionActions.ApiActorOf(admin)));

		Result<CreateSanctionResponse> created = await ProbeServices.Sanctions(factory).CreateAsync(SanctionActions.ApiActorOf(admin), player,
			new CreateSanctionRequest { Type = SanctionType.Mute, DurationS = 86400, Reason = "said X", OffenceId = offence, Suggested = 0 }, Granting(Permissions.ModerationMute));
		Assert.True(created.Ok, created.Code);
		Assert.Equal("said X", (await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == created.Data!.SanctionId)).Reason);
		JsonElement details = JsonDocument.Parse((await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.Mute)).Details!).RootElement.GetProperty("offence");
		Assert.Equal(0, details.GetProperty("step").GetInt32());
		Assert.Equal(JsonValueKind.Null, details.GetProperty("suggested").ValueKind);

		await ProbeServices.Offences(factory).UpdateAsync(SanctionActions.ApiActorOf(admin), offence, ChatAbuse with { Enabled = false }, manager);
		Result<CreateSanctionResponse> refused = await ProbeServices.Sanctions(factory).CreateAsync(SanctionActions.ApiActorOf(admin), player,
			new CreateSanctionRequest { Type = SanctionType.Ban, Reason = "again", OffenceId = offence }, Granting(Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, refused.Code);
		SanctionOffence disabled = await db.SanctionOffences.AsNoTracking().SingleAsync(o => o.ID == offence);
		Assert.Equal(new OffenceSuggestion(1, 1), await new OffenceRepository().SuggestAsync(db, disabled, player, DateTime.UtcNow));
		Assert.Equal(GenOnlineService.Rest.RestCodes.Conflict, (await ProbeServices.Offences(factory).DeleteAsync(SanctionActions.ApiActorOf(admin), offence, manager)).Code);
	}
}
