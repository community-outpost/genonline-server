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

public class SanctionExpiryRuleTests
{
	private static readonly DateTime Now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

	private static Sanction Of(string type) => new Sanction { Type = type, ExpiresAt = Now.AddDays(3) };

	[Theory]
	[InlineData(SanctionTypes.Mute)]
	[InlineData(SanctionTypes.Ban)]
	public void ALaterOrEarlierEndInTheFutureIsWritten(string type)
	{
		Sanction sanction = Of(type);

		Assert.True(Database.SanctionRules.TrySetExpiry(sanction, Now.AddDays(30), Now));
		Assert.Equal(Now.AddDays(30), sanction.ExpiresAt);
		Assert.True(Database.SanctionRules.TrySetExpiry(sanction, Now.AddMinutes(1), Now));
		Assert.Equal(Now.AddMinutes(1), sanction.ExpiresAt);
	}

	[Theory]
	[InlineData(SanctionTypes.Mute)]
	[InlineData(SanctionTypes.Ban)]
	public void AnEndThatHasPassedOrLiesPastTenYearsIsRefusedAndNothingChanges(string type)
	{
		Sanction sanction = Of(type);

		Assert.False(Database.SanctionRules.TrySetExpiry(sanction, Now, Now));
		Assert.False(Database.SanctionRules.TrySetExpiry(sanction, Now.AddDays(-1), Now));
		Assert.False(Database.SanctionRules.TrySetExpiry(sanction, Now.AddSeconds(SanctionActions.MaximumDurationS + 1), Now));
		Assert.Equal(Now.AddDays(3), sanction.ExpiresAt);
	}

	[Fact]
	public void OnlyABanMayBecomePermanent()
	{
		Sanction mute = Of(SanctionTypes.Mute);
		Sanction ban = Of(SanctionTypes.Ban);

		Assert.False(Database.SanctionRules.TrySetExpiry(mute, null, Now));
		Assert.Equal(Now.AddDays(3), mute.ExpiresAt);
		Assert.True(Database.SanctionRules.TrySetExpiry(ban, null, Now));
		Assert.Null(ban.ExpiresAt);
	}

	[Fact]
	public void AKickHasNoEndToChange()
	{
		Sanction kick = new Sanction { Type = SanctionTypes.Kick, ExpiresAt = Now };

		Assert.False(Database.SanctionRules.TrySetExpiry(kick, Now.AddDays(1), Now));
		Assert.Equal(Now, kick.ExpiresAt);
	}

	[Fact]
	public void TheEditRouteIsAPatchOnTheSanctionForMuteOrBanHolders()
	{
		MethodInfo edit = typeof(ModerationController).GetMethod(nameof(ModerationController.EditSanction))!;
		Assert.Equal("~/api/v1/sanctions/{sanctionID:long}", edit.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpPatchAttribute>()!.Template);
		Assert.Equal([Permissions.ModerationMute, Permissions.ModerationBan], edit.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);
	}
}

[Collection(AdminAreaCollection.Name)]
public class SanctionEditProbeTests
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
		long admin = await AddUser(db, "Chief", 1001);
		long moderator = await AddUser(db, "Warden", 1002);
		long player = await AddUser(db, "Player", 1003);
		db.UserRoles.Add(new UserRole { UserID = admin, Role = StaffRoles.Admin, GrantedAt = DateTime.UtcNow });
		db.UserRoles.Add(new UserRole { UserID = moderator, Role = StaffRoles.Moderator, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		return (admin, moderator, player);
	}

	private static async Task<Sanction> AddSanction(AppDbContext db, long user, long by, string type, DateTime? expires, string source = AuthoritySources.Local, DateTime? lifted = null)
	{
		var sanction = new Sanction { UserID = user, Type = type, Source = source, Reason = "toxic chat", CreatedByKind = AuditActorKinds.User, CreatedByID = by, CreatedAt = DateTime.UtcNow.AddDays(-3), ExpiresAt = expires, LiftedAt = lifted };
		db.Sanctions.Add(sanction);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return sanction;
	}

	// The process-wide rank cache (StaffRoles) is shared, so these run one at a time
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AModeratorExtendsAnotherStaffMembersMuteAndOneAuditRowKeepsBothValues(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long moderator, long player) = await Seed(db);
		DateTime oldEnd = DateTime.UtcNow.AddDays(1);
		Sanction mute = await AddSanction(db, player, admin, SanctionTypes.Mute, oldEnd);
		DateTime newEnd = DateTime.UtcNow.AddDays(7);

		Result<Empty> edited = await ProbeServices.Sanctions(new OneContextFactory(probe)).EditAsync(SanctionActions.ApiActorOf(moderator), mute.ID,
			new EditSanctionRequest { ExpiresAt = newEnd, Reason = "spam", ChangeReason = "repeat offence" }, Granting(Permissions.ModerationMute));

		Assert.True(edited.Ok, edited.Code);
		Sanction saved = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute.ID);
		Assert.Equal(newEnd, saved.ExpiresAt!.Value, TimeSpan.FromSeconds(1));
		Assert.Equal("spam", saved.Reason);
		Assert.Equal(1, await db.Sanctions.CountAsync(s => s.UserID == player));

		AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.SanctionEdit);
		Assert.Equal(player, entry.TargetID);
		Assert.Equal(moderator, entry.ActorID);
		Assert.Equal("repeat offence", entry.Reason);
		JsonElement details = JsonDocument.Parse(entry.Details!).RootElement;
		Assert.Equal(mute.ID, details.GetProperty("sanction_id").GetInt64());
		Assert.Equal("toxic chat", details.GetProperty("from").GetProperty("reason").GetString());
		Assert.Equal(oldEnd, details.GetProperty("from").GetProperty("expires_at").GetDateTime(), TimeSpan.FromSeconds(1));
		Assert.Equal("spam", details.GetProperty("to").GetProperty("reason").GetString());
		Assert.Equal(newEnd, details.GetProperty("to").GetProperty("expires_at").GetDateTime(), TimeSpan.FromSeconds(1));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABanBecomesPermanentAndKeepsItsReason(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, _, long player) = await Seed(db);
		Sanction ban = await AddSanction(db, player, admin, SanctionTypes.Ban, DateTime.UtcNow.AddDays(1));

		Result<Empty> edited = await ProbeServices.Sanctions(new OneContextFactory(probe)).EditAsync(SanctionActions.ApiActorOf(admin), ban.ID,
			new EditSanctionRequest { Permanent = true, ChangeReason = "cheating confirmed" }, Granting(Permissions.ModerationBan));

		Assert.True(edited.Ok, edited.Code);
		Sanction saved = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID);
		Assert.Null(saved.ExpiresAt);
		Assert.Equal("toxic chat", saved.Reason);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedEditChangesNothingAndWritesNoAuditRow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long moderator, long player) = await Seed(db);
		var factory = new OneContextFactory(probe);
		DateTime end = DateTime.UtcNow.AddDays(1);
		Sanction mute = await AddSanction(db, player, admin, SanctionTypes.Mute, end);
		Sanction ban = await AddSanction(db, player, admin, SanctionTypes.Ban, end);
		Sanction lifted = await AddSanction(db, player, admin, SanctionTypes.Mute, end, lifted: DateTime.UtcNow.AddHours(-1));
		Sanction expired = await AddSanction(db, player, admin, SanctionTypes.Ban, DateTime.UtcNow.AddHours(-1));
		Sanction upstream = await AddSanction(db, player, admin, SanctionTypes.Ban, end, source: AuthoritySources.Upstream("epic"));
		Sanction kick = await AddSanction(db, player, admin, SanctionTypes.Kick, DateTime.UtcNow.AddDays(-3));
		Sanction staffMute = await AddSanction(db, admin, admin, SanctionTypes.Mute, end);
		DateTime later = DateTime.UtcNow.AddDays(7);

		async Task<string?> Refusal(long sanctionID, EditSanctionRequest request, long by, params string[] permissions)
		{
			Result<Empty> result = await ProbeServices.Sanctions(factory).EditAsync(SanctionActions.ApiActorOf(by), sanctionID, request, Granting(permissions));
			Assert.False(result.Ok);
			return result.Code;
		}

		EditSanctionRequest extend = new EditSanctionRequest { ExpiresAt = later, ChangeReason = "why" };
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, extend with { ChangeReason = " " }, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, extend with { ExpiresAt = DateTime.UtcNow.AddMinutes(-1) }, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, new EditSanctionRequest { Permanent = true, ChangeReason = "why" }, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, new EditSanctionRequest { ChangeReason = "why" }, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, extend with { Reason = "" }, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.Forbidden, await Refusal(ban.ID, extend, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(lifted.ID, extend, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(expired.ID, extend, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(upstream.ID, extend, admin, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(kick.ID, extend, admin, Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, await Refusal(staffMute.ID, extend, moderator, Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.ModerationReasonTooLong, await Refusal(mute.ID, extend with { Reason = new string('x', ModerationManager.MaximumReasonLength + 1) }, moderator, Permissions.ModerationMute));

		Assert.Equal(end, (await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute.ID)).ExpiresAt!.Value, TimeSpan.FromSeconds(1));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionEdit));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppealShortensABanOnlyToAnEndTheSharedRuleAllows(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, _, long player) = await Seed(db);
		Sanction ban = await AddSanction(db, player, admin, SanctionTypes.Ban, null);
		(_, Appeal? appeal) = await ProbeServices.AppealRows.Open(db, player, ban.ID, "please", DateTime.UtcNow);
		DateTime now = DateTime.UtcNow;

		Assert.Equal(AppealOutcome.InvalidExpiry, await ProbeServices.AppealRows.Decide(db, appeal!.ID, AppealStatuses.Shortened, "no", now.AddSeconds(SanctionActions.MaximumDurationS + 60), SanctionActions.ApiActorOf(admin), now));
		Assert.Equal(AppealOutcome.InvalidExpiry, await ProbeServices.AppealRows.Decide(db, appeal.ID, AppealStatuses.Shortened, "no", now.AddMinutes(-1), SanctionActions.ApiActorOf(admin), now));
		Assert.Equal(AppealOutcome.Done, await ProbeServices.AppealRows.Decide(db, appeal.ID, AppealStatuses.Shortened, "ok", now.AddDays(7), SanctionActions.ApiActorOf(admin), now));

		Sanction saved = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID);
		Assert.Equal(now.AddDays(7), saved.ExpiresAt!.Value, TimeSpan.FromSeconds(1));
	}
}
