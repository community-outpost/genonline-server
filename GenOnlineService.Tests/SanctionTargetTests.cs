using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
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
		Assert.Equal([Permissions.ModerationBan], method.GetCustomAttribute<ApiPermissionAttribute>()!.AnyOf);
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

		Result<SanctionTargetsResponse> listed = await SanctionActions.TargetsAsync(factory, ban.ID, Granting(Permissions.ModerationBan));
		Assert.True(listed.Ok, listed.Code);
		Assert.Equal([DeviceKinds.MachineGuid, DeviceKinds.VolumeSerial, SanctionTargetKinds.Ip], listed.Data!.Targets.Select(t => t.Kind));
		SanctionTargetInfo guid = listed.Data.Targets[0];
		Assert.Equal(Database.StaffInspection.KeyOf(Hash(1)), guid.Key);
		Assert.Equal(Database.StaffInspection.FingerprintOf(Hash(1)), guid.Fingerprint);
		Assert.Equal("203.0.113.9", listed.Data.Targets[2].Ip);
		Assert.NotNull(listed.Data.Targets[2].ExpiresAt);

		// the lookup from the devices tab finds the ban through either device
		Result<SanctionTargetsResponse> found = await SanctionActions.DeviceBansAsync(factory, [guid.Key!, Database.StaffInspection.KeyOf(Hash(2))], Granting(Permissions.ModerationBan));
		Assert.True(found.Ok, found.Code);
		Assert.Equal(2, found.Data!.Targets.Count);
		Assert.All(found.Data.Targets, t => Assert.Equal(cheater, t.Player!.Id));

		foreach (SanctionTargetInfo device in found.Data.Targets)
		{
			Result<Empty> removed = await SanctionActions.RemoveTargetAsync(factory, SanctionActions.ApiActorOf(moderator), ban.ID, device.Id, " shared family PC ", Granting(Permissions.ModerationBan));
			Assert.True(removed.Ok, removed.Code);
		}

		Assert.Null(await EvasionCheck.RunAsync(factory, new EvasionSettings(), sibling, null, DateTime.UtcNow));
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
		Assert.Empty((await SanctionActions.DeviceBansAsync(factory, [guid.Key!], Granting(Permissions.ModerationBan))).Data!.Targets);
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
			Result<Empty> result = await SanctionActions.RemoveTargetAsync(factory, SanctionActions.ApiActorOf(moderator), sanctionID, targetID, reason, Granting(permissions));
			Assert.False(result.Ok);
			return result.Code;
		}

		Assert.Equal(ErrorCodes.Forbidden, await Refusal(ban.ID, target, "why", Permissions.ModerationMute, Permissions.ModerationKick));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, target, " ", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.InvalidArgument, await Refusal(ban.ID, target, null, Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(ban.ID + 1000, target, "why", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.NotFound, await Refusal(ban.ID, target + 1000, "why", Permissions.ModerationBan));
		Assert.Equal(ErrorCodes.Forbidden, (await SanctionActions.TargetsAsync(factory, ban.ID, Granting(Permissions.ModerationMute))).Code);
		Assert.Equal(ErrorCodes.Forbidden, (await SanctionActions.DeviceBansAsync(factory, [Database.StaffInspection.KeyOf(Hash(1))], Granting(Permissions.ModerationMute))).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await SanctionActions.DeviceBansAsync(factory, ["not-hex"], Granting(Permissions.ModerationBan))).Code);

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
		Assert.NotNull(await EvasionCheck.RunAsync(factory, new EvasionSettings(), sibling, null, DateTime.UtcNow));
	}
}
