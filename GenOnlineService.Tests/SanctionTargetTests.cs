using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.OpenApi;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class SanctionTargetRouteTests
{
	[Theory]
	[InlineData(nameof(ModerationController.GetSanctionTargets))]
	[InlineData(nameof(ModerationController.RemoveSanctionTarget))]
	[InlineData(nameof(ModerationController.GetDeviceBans))]
	public void EveryTargetRouteNeedsThePermissionThatLiftsABan(string action)
	{
		MethodInfo method = typeof(ModerationController).GetMethod(action)!;
		Assert.Equal([Permissions.ModerationBan], method.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);
	}

	// existing callers send only a reason, which keeps the old lift
	[Fact]
	public void TheLiftRouteTakesTheHardwareOptionNextToTheReason()
	{
		MethodInfo lift = typeof(ModerationController).GetMethod(nameof(ModerationController.LiftSanction))!;
		Assert.Equal(typeof(LiftSanctionRequest), lift.GetCustomAttribute<ApiRequestBodyAttribute>()!.Type);
		LiftSanctionRequest body = JsonSerializer.Deserialize<LiftSanctionRequest>("""{"reason":"appeal accepted","remove_hardware":true}""", ApiResults.Json)!;
		Assert.True(body.RemoveHardware);
		Assert.Null(JsonSerializer.Deserialize<LiftSanctionRequest>("""{"reason":"x"}""", ApiResults.Json)!.RemoveHardware);
	}
}

[Collection(AdminAreaCollection.Name)]
public class SanctionTargetProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static byte[] Hash(byte seed) => Enumerable.Repeat(seed, Device.ValueHmacLength).ToArray();

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return user.ID;
	}

	private static async Task AddDevice(AppDbContext db, long user, string kind, byte seed)
	{
		db.Devices.Add(new Device { UserID = user, Kind = kind, ValueHmac = Hash(seed), FirstSeenAt = DateTime.UtcNow, LastSeenAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
	}

	// An admin and a moderator, a banned cheater whose ban targets their machine, and a family member on the same machine
	private static async Task<(long Admin, long Moderator, long Cheater, long Sibling, Sanction Ban)> Seed(AppDbContext db)
	{
		long admin = await AddUser(db, "Chief", 3001);
		long moderator = await AddUser(db, "Warden", 3002);
		long cheater = await AddUser(db, "Cheater", 3003);
		long sibling = await AddUser(db, "Sibling", 3004);
		db.UserRoles.Add(new UserRole { UserID = admin, Role = StaffRoles.Admin, GrantedAt = DateTime.UtcNow });
		db.UserRoles.Add(new UserRole { UserID = moderator, Role = StaffRoles.Moderator, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await StaffRoles.Reload(db);

		var ban = new Sanction { UserID = cheater, Type = SanctionTypes.Ban, Reason = "cheating", CreatedByKind = AuditActorKinds.User, CreatedByID = admin, CreatedAt = DateTime.UtcNow.AddDays(-1), ExpiresAt = DateTime.UtcNow.AddDays(30) };
		db.Sanctions.Add(ban);
		await db.SaveChangesAsync();
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = DeviceKinds.MachineGuid, ValueHmac = Hash(1), CreatedAt = ban.CreatedAt });
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = DeviceKinds.VolumeSerial, ValueHmac = Hash(2), CreatedAt = ban.CreatedAt });
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = SanctionTargetKinds.Ip, Ip = "203.0.113.9", ExpiresAt = DateTime.UtcNow.AddDays(3), CreatedAt = ban.CreatedAt });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		foreach (long user in new[] { cheater, sibling })
		{
			await AddDevice(db, user, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, user, DeviceKinds.VolumeSerial, 2);
		}
		return (admin, moderator, cheater, sibling, ban);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task RemovingTheDevicesOfABanLetsASharedMachineSignInAndEachRemovalIsAudited(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(_, long moderator, long cheater, long sibling, Sanction ban) = await Seed(db);
		var factory = new OneContextFactory(probe);

		Result<SanctionTargetsResponse> listed = await ProbeServices.Sanctions(factory).TargetsAsync(ban.ID, Granting(Permissions.ModerationBan));
		Assert.True(listed.Ok, listed.Code);
		Assert.Equal([DeviceKinds.MachineGuid, DeviceKinds.VolumeSerial, SanctionTargetKinds.Ip], listed.Data!.Targets.Select(t => t.Kind));
		SanctionTargetInfo guid = listed.Data.Targets[0];
		Assert.Equal(Database.StaffInspection.KeyOf(Hash(1)), guid.Key);
		Assert.Equal(Database.StaffInspection.FingerprintOf(Hash(1)), guid.Fingerprint);
		Assert.Equal("203.0.113.9", listed.Data.Targets[2].Ip);
		Assert.NotNull(listed.Data.Targets[2].ExpiresAt);

		// the lookup from the devices tab finds the ban through either device
		Result<SanctionTargetsResponse> found = await ProbeServices.Sanctions(factory).DeviceBansAsync([guid.Key!, Database.StaffInspection.KeyOf(Hash(2))], Granting(Permissions.ModerationBan));
		Assert.True(found.Ok, found.Code);
		Assert.Equal(2, found.Data!.Targets.Count);
		Assert.All(found.Data.Targets, t => Assert.Equal(cheater, t.Player!.Id));

		foreach (SanctionTargetInfo device in found.Data.Targets)
		{
			Result<Empty> removed = await ProbeServices.Sanctions(factory).RemoveTargetAsync(SanctionActions.ApiActorOf(moderator), ban.ID, device.Id, " shared family PC ", Granting(Permissions.ModerationBan));
			Assert.True(removed.Ok, removed.Code);
		}

		Assert.Null(await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), sibling, null, DateTime.UtcNow));
		Assert.False(await db.Sanctions.AnyAsync(s => s.UserID == sibling && s.Type == SanctionTypes.Ban));
		// the ban and its address block stay
		Assert.Equal(SanctionTargetKinds.Ip, Assert.Single(await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == ban.ID).ToListAsync()).Kind);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);

		List<AuditLogEntry> rows = await db.AuditLog.AsNoTracking().Where(e => e.Action == ModerationActions.SanctionTargetRemove).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal(2, rows.Count);
		Assert.All(rows, row =>
		{
			Assert.Equal(cheater, row.TargetID);
			Assert.Equal(moderator, row.ActorID);
			Assert.Equal("shared family PC", row.Reason);
			Assert.Equal(ban.ID, JsonDocument.Parse(row.Details!).RootElement.GetProperty("sanction_id").GetInt64());
		});
		Assert.Equal(guid.Key, JsonDocument.Parse(rows[0].Details!).RootElement.GetProperty("key").GetString());
		Assert.Empty((await ProbeServices.Sanctions(factory).DeviceBansAsync([guid.Key!], Granting(Permissions.ModerationBan))).Data!.Targets);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedRemovalKeepsTheTargetAndWritesNoAuditRow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long admin, long moderator, _, long sibling, Sanction ban) = await Seed(db);
		var factory = new OneContextFactory(probe);
		long target = (await db.SanctionTargets.AsNoTracking().FirstAsync(t => t.SanctionID == ban.ID && t.Kind == DeviceKinds.MachineGuid)).ID;

		async Task<string?> Refusal(long sanctionID, long targetID, string? reason, params string[] permissions)
		{
			Result<Empty> result = await ProbeServices.Sanctions(factory).RemoveTargetAsync(SanctionActions.ApiActorOf(moderator), sanctionID, targetID, reason, Granting(permissions));
			Assert.False(result.Ok);
			return result.Code;
		}

		Assert.Equal(ErrorCodes.Forbidden, await Refusal(ban.ID, target, "why", Permissions.ModerationMute, Permissions.ModerationKick));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, target, " ", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, target, null, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(ban.ID + 1000, target, "why", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(ban.ID, target + 1000, "why", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Sanctions(factory).TargetsAsync(ban.ID, Granting(Permissions.ModerationMute))).Code);
		Assert.Equal(ErrorCodes.Forbidden, (await ProbeServices.Sanctions(factory).DeviceBansAsync([Database.StaffInspection.KeyOf(Hash(1))], Granting(Permissions.ModerationMute))).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await ProbeServices.Sanctions(factory).DeviceBansAsync(["not-hex"], Granting(Permissions.ModerationBan))).Code);

		// a ban of a staff member is only freed by someone who outranks them
		var staffBan = new Sanction { UserID = admin, Type = SanctionTypes.Ban, Reason = "test", CreatedByKind = AuditActorKinds.Cli, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(1) };
		db.Sanctions.Add(staffBan);
		await db.SaveChangesAsync();
		var staffTarget = new SanctionTarget { SanctionID = staffBan.ID, Kind = DeviceKinds.Mac, ValueHmac = Hash(9), CreatedAt = DateTime.UtcNow };
		db.SanctionTargets.Add(staffTarget);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, await Refusal(staffBan.ID, staffTarget.ID, "why", Permissions.ModerationBan));

		Assert.True(await db.SanctionTargets.AnyAsync(t => t.ID == target));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove));
		Assert.NotNull(await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), sibling, null, DateTime.UtcNow));
	}
}

// A hardware ban, an alt that evasion banned with the same machine carried onto its ban, and the lift that unlocks the machine again
[Collection(AdminAreaCollection.Name)]
public class LiftHardwareProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static byte[] Hash(byte seed) => Enumerable.Repeat(seed, Device.ValueHmacLength).ToArray();

	private static async Task<long> AddUser(AppDbContext db, string name, int tag, string? role = null)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		if (role != null)
		{
			db.UserRoles.Add(new UserRole { UserID = user.ID, Role = role, GrantedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}
		db.ChangeTracker.Clear();
		return user.ID;
	}

	private static async Task AddDevice(AppDbContext db, long user, string kind, byte seed)
	{
		db.Devices.Add(new Device { UserID = user, Kind = kind, ValueHmac = Hash(seed), FirstSeenAt = DateTime.UtcNow, LastSeenAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
	}

	private static async Task<Sanction> AddBan(AppDbContext db, long user, long by, params (string Kind, byte Seed)[] targets)
	{
		var ban = new Sanction { UserID = user, Type = SanctionTypes.Ban, Reason = "cheating", CreatedByKind = AuditActorKinds.User, CreatedByID = by, CreatedAt = DateTime.UtcNow.AddDays(-1), ExpiresAt = DateTime.UtcNow.AddDays(30) };
		db.Sanctions.Add(ban);
		await db.SaveChangesAsync();
		foreach ((string kind, byte seed) in targets)
		{
			db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = kind, ValueHmac = Hash(seed), CreatedAt = ban.CreatedAt });
		}
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return ban;
	}

	// The player was hardware banned (machine id 1, volume serial 2, an address block), the alt on the same machine signed in and was
	// banned for evasion with both devices carried onto its own ban. The player's extra volume serial 4 is on no ban.
	private static async Task<(long Moderator, long Player, long Alt, Sanction Ban, Sanction AltBan)> Seed(ProbeDatabase probe, AppDbContext db)
	{
		long admin = await AddUser(db, "Chief", 3101, StaffRoles.Admin);
		long moderator = await AddUser(db, "Warden", 3102, StaffRoles.Moderator);
		long player = await AddUser(db, "Wronged", 3103);
		long alt = await AddUser(db, "Alt", 3104);
		await StaffRoles.Reload(db);

		Sanction ban = await AddBan(db, player, admin, (DeviceKinds.MachineGuid, 1), (DeviceKinds.VolumeSerial, 2));
		db.SanctionTargets.Add(new SanctionTarget { SanctionID = ban.ID, Kind = SanctionTargetKinds.Ip, Ip = "203.0.113.9", ExpiresAt = DateTime.UtcNow.AddDays(3), CreatedAt = ban.CreatedAt });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		foreach (long user in new[] { player, alt })
		{
			await AddDevice(db, user, DeviceKinds.MachineGuid, 1);
			await AddDevice(db, user, DeviceKinds.VolumeSerial, 2);
		}
		await AddDevice(db, player, DeviceKinds.VolumeSerial, 4);

		Assert.NotNull(await ProbeServices.Evasion(new OneContextFactory(probe)).RunAsync(new EvasionSettings(), alt, null, DateTime.UtcNow));
		Sanction altBan = await db.Sanctions.AsNoTracking().SingleAsync(s => s.UserID == alt && s.Type == SanctionTypes.Ban);
		Assert.Equal(2, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID && t.ValueHmac != null));
		return (moderator, player, alt, ban, altBan);
	}

	// The player signs in again: not refused and not banned, only one review entry for the machine they share with the banned alt.
	// The alt keeps its account ban, so its sign-in is still refused.
	private static async Task AssertUnlocked(ProbeDatabase probe, AppDbContext db, long player, long alt)
	{
		var factory = new OneContextFactory(probe);
		Assert.Null(await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), player, null, DateTime.UtcNow));
		Assert.Null(await Database.Moderation.GetActivePlayBan(db, player));
		Assert.Single(await db.Sanctions.AsNoTracking().Where(s => s.UserID == player && s.Type == SanctionTypes.Ban).ToListAsync());
		GenOnlineService.Rules.AutomatedRuleMatch review = Assert.Single(await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.UserID == player).ToListAsync());
		Assert.Equal(alt, JsonDocument.Parse(review.Facts).RootElement.GetProperty("alt_of").GetInt64());
		Assert.NotNull(await Database.Moderation.GetActivePlayBan(db, alt));
		Assert.Null(await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), alt, null, DateTime.UtcNow));
		Assert.Single(await db.Sanctions.AsNoTracking().Where(s => s.UserID == alt && s.Type == SanctionTypes.Ban && s.LiftedAt == null).ToListAsync());
	}

	private sealed class Grants(params string[] permissions) : IAuthorizationService
	{
		public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) => Task.FromResult(AuthorizationResult.Failed());

		public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
			Task.FromResult(permissions.Select(PermissionPolicies.For).Contains(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
	}

	private static async Task<int> DecideAppeal(ProbeDatabase probe, long reviewer, long appealID, DecideAppealRequest body)
	{
		DefaultHttpContext http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, reviewer.ToString())], "test")) };
		byte[] json = JsonSerializer.SerializeToUtf8Bytes(body, ApiResults.Json);
		http.Request.Body = new MemoryStream(json);
		http.Request.ContentLength = json.Length;
		http.Request.ContentType = "application/json";
		var controller = new StaffAppealsController(new OneContextFactory(probe), new Grants(Permissions.AppealsReview, Permissions.ModerationBan), GenOnlineService.Identity.AccessControl.Shared, ProbeServices.Sanctions(new OneContextFactory(probe))) { ControllerContext = new ControllerContext { HttpContext = http } };
		return await controller.Decide(appealID) switch
		{
			JsonResult result => result.StatusCode ?? 200,
			StatusCodeResult plain => plain.StatusCode,
			ObjectResult other => other.StatusCode ?? 200,
			IActionResult other => throw new InvalidOperationException(other.GetType().Name)
		};
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppealLiftWithTheHardwareUnlocksThePlayersMachineAndTheAltStaysBanned(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, long alt, Sanction ban, Sanction altBan) = await Seed(probe, db);
		long appeal = (await Database.Appeals.Open(db, player, ban.ID, "that was my brother", DateTime.UtcNow)).Appeal!.ID;

		// only a lift of a ban unlocks devices
		Assert.Equal(400, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "uphold", Reason = "no", RemoveHardware = true }));
		Assert.Equal(200, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "lift", Reason = "your brother keeps his ban", RemoveHardware = true }));

		Assert.NotNull((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);
		Assert.Equal(AppealStatuses.Lifted, (await db.Appeals.AsNoTracking().SingleAsync(a => a.ID == appeal)).Status);
		Assert.Equal(0, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));
		Assert.Equal(SanctionTargetKinds.Ip, Assert.Single(await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == ban.ID).ToListAsync()).Kind);
		List<AuditLogEntry> rows = await db.AuditLog.AsNoTracking().Where(e => e.Action == ModerationActions.SanctionTargetRemove).ToListAsync();
		Assert.Equal([player, alt], rows.Select(r => r.TargetID!.Value).Order());
		Assert.All(rows, row => Assert.Equal("your brother keeps his ban", row.Reason));
		await AssertUnlocked(probe, db, player, alt);

		// a decided appeal removes nothing more
		Assert.Equal(409, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "lift", Reason = "again", RemoveHardware = true }));
		Assert.Equal(2, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppealLiftWithoutTheHardwareLeavesTheCarriedDevices(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _, Sanction ban, Sanction altBan) = await Seed(probe, db);
		long appeal = (await Database.Appeals.Open(db, player, ban.ID, "please", DateTime.UtcNow)).Appeal!.ID;

		Assert.Equal(200, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "lift", Reason = "fine" }));

		Assert.NotNull((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);
		Assert.Equal(2, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove));
		Assert.NotNull(await ProbeServices.Evasion(new OneContextFactory(probe)).RunAsync(new EvasionSettings(), player, null, DateTime.UtcNow));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LiftingWithTheHardwareUnlocksThePlayersMachineAndTheAltStaysBanned(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, long alt, Sanction ban, Sanction altBan) = await Seed(probe, db);
		var factory = new OneContextFactory(probe);
		// another account banned on an unrelated machine keeps its ban and its device
		long other = await AddUser(db, "Stranger", 3105);
		Sanction otherBan = await AddBan(db, other, moderator, (DeviceKinds.MachineGuid, 9));

		Result<Empty> lifted = await ProbeServices.Sanctions(factory).LiftAsync(SanctionActions.ApiActorOf(moderator), ban.ID, " appeal accepted ", Granting(Permissions.ModerationBan), removeHardware: true);
		Assert.True(lifted.Ok, lifted.Code);

		Assert.NotNull((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);
		// the alt's ban stays, without the player's devices
		Sanction altNow = await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == altBan.ID);
		Assert.Null(altNow.LiftedAt);
		Assert.Equal(0, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));
		// the lifted ban keeps only its address block, which ended with it
		Assert.Equal(SanctionTargetKinds.Ip, Assert.Single(await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == ban.ID).ToListAsync()).Kind);
		Assert.Single(await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == otherBan.ID).ToListAsync());
		Assert.Empty((await ProbeServices.Sanctions(factory).DeviceBansAsync([Database.StaffInspection.KeyOf(Hash(1)), Database.StaffInspection.KeyOf(Hash(2))], Granting(Permissions.ModerationBan))).Data!.Targets);

		await AssertUnlocked(probe, db, player, alt);

		// one audit row per changed ban next to the lift
		List<AuditLogEntry> rows = await db.AuditLog.AsNoTracking().Where(e => e.Action == ModerationActions.SanctionTargetRemove).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal([player, alt], rows.Select(r => r.TargetID!.Value).Order());
		Assert.All(rows, row =>
		{
			Assert.Equal(moderator, row.ActorID);
			Assert.Equal("appeal accepted", row.Reason);
			JsonElement details = JsonDocument.Parse(row.Details!).RootElement;
			Assert.Equal(ban.ID, details.GetProperty("lifted_sanction_id").GetInt64());
			Assert.Equal(2, details.GetProperty("removed").GetInt32());
			Assert.Equal([DeviceKinds.MachineGuid, DeviceKinds.VolumeSerial], details.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
		});
		Assert.Equal(altBan.ID, JsonDocument.Parse(rows.Single(r => r.TargetID == alt).Details!).RootElement.GetProperty("sanction_id").GetInt64());
		Assert.Equal("appeal accepted", (await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.Unban)).Reason);
	}

	// Bans stack. The player's own bans never match the player, so freeing the devices of the one that stays would only let
	// the next alt on that machine through.
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task LiftingOneOfTwoBansWithTheHardwareLeavesTheDevicesOfThePlayersOtherBan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, long alt, Sanction ban, Sanction altBan) = await Seed(probe, db);
		var factory = new OneContextFactory(probe);
		Sanction second = await AddBan(db, player, moderator, (DeviceKinds.MachineGuid, 1), (DeviceKinds.VolumeSerial, 4));

		Result<Empty> lifted = await ProbeServices.Sanctions(factory).LiftAsync(SanctionActions.ApiActorOf(moderator), ban.ID, "appeal accepted", Granting(Permissions.ModerationBan), removeHardware: true);
		Assert.True(lifted.Ok, lifted.Code);

		Assert.NotNull((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == second.ID)).LiftedAt);
		Assert.Equal([DeviceKinds.MachineGuid, DeviceKinds.VolumeSerial], (await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == second.ID).ToListAsync()).Select(t => t.Kind).Order(StringComparer.Ordinal));
		// the lifted ban and the alt's ban lose the player's devices as before
		Assert.Equal(SanctionTargetKinds.Ip, Assert.Single(await db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == ban.ID).ToListAsync()).Kind);
		Assert.Equal(0, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));

		List<AuditLogEntry> rows = await db.AuditLog.AsNoTracking().Where(e => e.Action == ModerationActions.SanctionTargetRemove).ToListAsync();
		Assert.Equal(new[] { ban.ID, altBan.ID }.Order(), rows.Select(r => JsonDocument.Parse(r.Details!).RootElement.GetProperty("sanction_id").GetInt64()).Order());
		Assert.Equal([player, alt], rows.Select(r => r.TargetID!.Value).Order());

		// the player stays banned, and the ban that stays still catches a new account on the machine
		Assert.Equal(second.ID, (await Database.Moderation.GetActivePlayBan(db, player))!.ID);
		long next = await AddUser(db, "NextAlt", 3106);
		await AddDevice(db, next, DeviceKinds.MachineGuid, 1);
		Assert.NotNull(await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), next, null, DateTime.UtcNow));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlainLiftLeavesTheCarriedDevicesSoThePlayerIsBannedAgain(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _, Sanction ban, Sanction altBan) = await Seed(probe, db);
		var factory = new OneContextFactory(probe);

		Result<Empty> lifted = await ProbeServices.Sanctions(factory).LiftAsync(SanctionActions.ApiActorOf(moderator), ban.ID, null, Granting(Permissions.ModerationBan));
		Assert.True(lifted.Ok, lifted.Code);

		Assert.Equal(2, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove));
		Identity.PlayBan? again = await ProbeServices.Evasion(factory).RunAsync(new EvasionSettings(), player, null, DateTime.UtcNow);
		Assert.NotNull(again);
		Assert.Equal(2, await db.Sanctions.CountAsync(s => s.UserID == player && s.Type == SanctionTypes.Ban));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARefusedHardwareLiftChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player, _, Sanction ban, Sanction altBan) = await Seed(probe, db);
		var factory = new OneContextFactory(probe);

		async Task<string?> Refusal(long sanctionID, string? reason, params string[] permissions)
		{
			Result<Empty> result = await ProbeServices.Sanctions(factory).LiftAsync(SanctionActions.ApiActorOf(moderator), sanctionID, reason, Granting(permissions), removeHardware: true);
			Assert.False(result.Ok);
			return result.Code;
		}

		// lifting a ban, and so freeing its devices, needs moderation.ban
		Assert.Equal(ErrorCodes.Forbidden, await Refusal(ban.ID, "why", Permissions.ModerationMute, Permissions.ModerationKick));
		// a reason for the audit rows of the other bans
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, " ", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, null, Permissions.ModerationBan));

		// only a ban has devices
		var mute = new Sanction { UserID = player, Type = SanctionTypes.Mute, Reason = "spam", CreatedByKind = AuditActorKinds.Cli, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(1) };
		db.Sanctions.Add(mute);
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(mute.ID, "why", Permissions.ModerationMute, Permissions.ModerationBan));

		// a ban of a staff member that holds the machine is only changed by someone who outranks them
		long admin = await db.UserRoles.Where(r => r.Role == StaffRoles.Admin).Select(r => r.UserID).SingleAsync();
		Sanction staffBan = await AddBan(db, admin, moderator, (DeviceKinds.MachineGuid, 1));
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, await Refusal(ban.ID, "why", Permissions.ModerationBan));

		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == ban.ID)).LiftedAt);
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == mute.ID)).LiftedAt);
		Assert.Equal(2, await db.SanctionTargets.CountAsync(t => t.SanctionID == altBan.ID));
		Assert.Equal(1, await db.SanctionTargets.CountAsync(t => t.SanctionID == staffBan.ID));
		Assert.Equal(3, await db.SanctionTargets.CountAsync(t => t.SanctionID == ban.ID));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove || e.Action == ModerationActions.Unban || e.Action == ModerationActions.Unmute));
	}

	// An appeal decision checks no rank, but the unlock also removes the device targets of the lifted ban, so a reviewer who does
	// not outrank the player is refused it, as when removing one device. The plain lift of the appeal stays as it was.
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAppealLiftWithTheHardwareNeedsAReviewerWhoOutranksThePlayer(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, _, _, _, _) = await Seed(probe, db);
		long admin = await db.UserRoles.Where(r => r.Role == StaffRoles.Admin).Select(r => r.UserID).SingleAsync();
		await AddDevice(db, admin, DeviceKinds.MachineGuid, 7);
		Sanction appealed = await AddBan(db, admin, moderator, (DeviceKinds.MachineGuid, 7));
		Sanction other = await AddBan(db, admin, moderator, (DeviceKinds.MachineGuid, 7));
		long appeal = (await Database.Appeals.Open(db, admin, appealed.ID, "not me", DateTime.UtcNow)).Appeal!.ID;

		Assert.Equal(403, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "lift", Reason = "fine", RemoveHardware = true }));
		Assert.Null((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == appealed.ID)).LiftedAt);
		Assert.Equal(AppealStatuses.Open, (await db.Appeals.AsNoTracking().SingleAsync(a => a.ID == appeal)).Status);
		Assert.Equal(1, await db.SanctionTargets.CountAsync(t => t.SanctionID == other.ID));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.SanctionTargetRemove));

		Assert.Equal(200, await DecideAppeal(probe, moderator, appeal, new DecideAppealRequest { Decision = "lift", Reason = "fine" }));
		Assert.NotNull((await db.Sanctions.AsNoTracking().SingleAsync(s => s.ID == appealed.ID)).LiftedAt);
		Assert.Equal(1, await db.SanctionTargets.CountAsync(t => t.SanctionID == other.ID));
	}
}

