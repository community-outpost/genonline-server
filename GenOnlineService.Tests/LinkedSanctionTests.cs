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
using GenOnlineService.Portal.Client;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class LinkedSanctionRouteTests
{
	[Fact]
	public void TheLinkedRouteIsAPostOnThePlayerForWarnMuteAndBanHolders()
	{
		MethodInfo linked = typeof(ModerationController).GetMethod(nameof(ModerationController.CreateLinkedSanctions))!;
		Assert.Equal("~/api/v1/players/{userID:long}/sanctions/linked", linked.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpPostAttribute>()!.Template);
		Assert.Equal([Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan], linked.GetCustomAttribute<RequirePermissionAttribute>()!.AnyOf);
	}
}

[Collection(AdminAreaCollection.Name)]
public class LinkedSanctionProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static readonly string[] s_all = [Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.PlayersInspect];

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	private static byte[] Hash(byte seed) => Enumerable.Repeat(seed, Device.ValueHmacLength).ToArray();

	private static void AddDevice(AppDbContext db, long user, string kind, byte seed) =>
		db.Devices.Add(new Device { UserID = user, Kind = kind, ValueHmac = Hash(seed), FirstSeenAt = DateTime.UtcNow, LastSeenAt = DateTime.UtcNow });

	private static void AddSignIn(AppDbContext db, long user, string ip) =>
		db.SessionEvents.Add(new SessionEvent { UserID = user, Kind = "sign_in", Result = SessionEventResults.Ok, Ip = ip, CreatedAt = DateTime.UtcNow });

	private sealed record Accounts(long Admin, long Moderator, long Player, long DeviceAlt, long AddressAlt, long Stranger);

	// The device alt shares a machine GUID and a MAC with the player, the address alt only an address, the stranger nothing
	private static async Task<Accounts> Seed(AppDbContext db)
	{
		long admin = await AddUser(db, "Chief", 1201);
		long moderator = await AddUser(db, "Warden", 1202);
		long player = await AddUser(db, "Player", 1203);
		long deviceAlt = await AddUser(db, "Second", 1204);
		long addressAlt = await AddUser(db, "Third", 1205);
		long stranger = await AddUser(db, "Stranger", 1206);
		db.UserRoles.Add(new UserRole { UserID = admin, Role = StaffRoles.Admin, GrantedAt = DateTime.UtcNow });
		db.UserRoles.Add(new UserRole { UserID = moderator, Role = StaffRoles.Moderator, GrantedAt = DateTime.UtcNow });
		AddDevice(db, player, DeviceKinds.MachineGuid, 1);
		AddDevice(db, player, DeviceKinds.Mac, 2);
		AddDevice(db, deviceAlt, DeviceKinds.MachineGuid, 1);
		AddDevice(db, deviceAlt, DeviceKinds.Mac, 2);
		AddDevice(db, stranger, DeviceKinds.MachineGuid, 3);
		AddSignIn(db, player, "192.0.2.10");
		AddSignIn(db, addressAlt, "192.0.2.10");
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		await StaffRoles.Reload(db);
		return new Accounts(admin, moderator, player, deviceAlt, addressAlt, stranger);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EachDuplicateNamesTheDeviceKindsThatMatched(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Accounts seeded = await Seed(db);

		List<Database.DuplicateAccount> duplicates = await Database.StaffInspection.GetDuplicates(db, seeded.Player);

		Database.DuplicateAccount device = Assert.Single(duplicates, d => d.UserID == seeded.DeviceAlt);
		Assert.Equal(Database.DuplicateMatches.Device, device.Match);
		Assert.Equal([DeviceKinds.Mac, DeviceKinds.MachineGuid], device.Kinds);
		Database.DuplicateAccount address = Assert.Single(duplicates, d => d.UserID == seeded.AddressAlt);
		Assert.Equal(Database.DuplicateMatches.Ip, address.Match);
		Assert.Empty(address.Kinds);
		Assert.DoesNotContain(duplicates, d => d.UserID == seeded.Stranger);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EachAccountGetsItsOwnSanctionAndAuditRowSharingOneGroup(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Accounts seeded = await Seed(db);
		var request = new CreateLinkedSanctionsRequest { UserIds = [seeded.Player, seeded.DeviceAlt, seeded.AddressAlt], Type = SanctionType.Ban, DurationS = 7 * 86400, Reason = "alt accounts" };

		Result<CreateLinkedSanctionsResponse> created = await ProbeServices.Sanctions(new OneContextFactory(probe)).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, request, Granting(s_all));

		Assert.True(created.Ok, created.Code);
		Guid group = created.Data!.GroupId;
		Assert.Equal([seeded.Player, seeded.DeviceAlt, seeded.AddressAlt], created.Data.Results.Select(r => r.UserId));
		Assert.All(created.Data.Results, r => Assert.Null(r.Error));
		List<Sanction> bans = await db.Sanctions.AsNoTracking().OrderBy(s => s.ID).ToListAsync();
		Assert.Equal(created.Data.Results.Select(r => r.SanctionId!.Value), bans.Select(s => s.ID));
		Assert.All(bans, s =>
		{
			Assert.Equal(SanctionTypes.Ban, s.Type);
			Assert.Equal(group, s.GroupID);
			Assert.Equal("alt accounts", s.Reason);
		});

		List<AuditLogEntry> entries = await db.AuditLog.AsNoTracking().Where(e => e.Action == SanctionTypes.Ban).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal([seeded.Player, seeded.DeviceAlt, seeded.AddressAlt], entries.Select(e => e.TargetID!.Value));
		Assert.All(entries, e =>
		{
			JsonElement details = JsonDocument.Parse(e.Details!).RootElement.GetProperty("group");
			Assert.Equal(group.ToString(), details.GetProperty("id").GetString());
			Assert.Equal(3, details.GetProperty("size").GetInt32());
		});

		Dictionary<long, List<PortalMember>> together = await GenOnlineService.Rest.StaffPlayerActions.SanctionedTogetherAsync(db, seeded.DeviceAlt);
		List<PortalMember> others = Assert.Single(together).Value;
		Assert.Equal(new[] { seeded.Player, seeded.AddressAlt }.Order(), others.Select(m => m.Id));
		Assert.Empty(await GenOnlineService.Rest.StaffPlayerActions.SanctionedTogetherAsync(db, seeded.Stranger));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyStaffWhoMayInspectPlayersReadWhoWasSanctionedTogether(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Accounts seeded = await Seed(db);
		var request = new CreateLinkedSanctionsRequest { UserIds = [seeded.Player, seeded.DeviceAlt, seeded.AddressAlt], Type = SanctionType.Ban, DurationS = 7 * 86400, Reason = "alt accounts" };
		Assert.True((await ProbeServices.Sanctions(new OneContextFactory(probe)).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, request, Granting(s_all))).Ok);
		Result<PortalPlayer> read = await GenOnlineService.Rest.StaffPlayerActions.GetAsync(new OneContextFactory(probe), ProbeServices.Sanctions(new OneContextFactory(probe)), new GenOnlineService.Identity.GameSessions(null), seeded.DeviceAlt);
		Assert.True(read.Ok);

		PortalSanction inspected = Assert.Single(GenOnlineService.Rest.StaffPlayerActions.ForCaller(read.Data!, canInspect: true).Sanctions);
		Assert.Equal(new[] { seeded.Player, seeded.AddressAlt }.Order(), inspected.Together.Select(m => m.Id));
		Assert.Equal(2, inspected.TogetherCount);

		PortalSanction counted = Assert.Single(GenOnlineService.Rest.StaffPlayerActions.ForCaller(read.Data!, canInspect: false).Sanctions);
		Assert.Empty(counted.Together);
		Assert.Equal(2, counted.TogetherCount);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AWarningGroupLeavesOutThePlayerWhenStaffDoNotPickThem(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Accounts seeded = await Seed(db);
		var request = new CreateLinkedSanctionsRequest { UserIds = [seeded.DeviceAlt, seeded.AddressAlt], Type = SanctionType.Warn, Reason = "one account only" };

		Result<CreateLinkedSanctionsResponse> created = await ProbeServices.Sanctions(new OneContextFactory(probe)).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Moderator), seeded.Player, request, Granting(s_all));

		Assert.True(created.Ok, created.Code);
		List<Sanction> warnings = await db.Sanctions.AsNoTracking().ToListAsync();
		Assert.Equal(new[] { seeded.AddressAlt, seeded.DeviceAlt }.Order(), warnings.Select(s => s.UserID).Order());
		Assert.All(warnings, s => Assert.Equal(SanctionTypes.Warn, s.Type));
		Assert.Single(warnings.Select(s => s.GroupID).Distinct());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OneAccountThatFailsTheChecksRefusesTheWholeGroupBeforeAnyIsSanctioned(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Accounts seeded = await Seed(db);
		// the admin shares the address of the player, so the moderator sees the admin among the duplicates
		AddSignIn(db, seeded.Admin, "192.0.2.10");
		await db.SaveChangesAsync();
		var factory = new OneContextFactory(probe);
		CreateLinkedSanctionsRequest Mute(params long[] ids) => new CreateLinkedSanctionsRequest { UserIds = ids, Type = SanctionType.Mute, DurationS = 3600 };

		Result<CreateLinkedSanctionsResponse> outranked = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Moderator), seeded.Player, Mute(seeded.DeviceAlt, seeded.Admin), Granting(s_all));
		Result<CreateLinkedSanctionsResponse> unlinked = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, Mute(seeded.DeviceAlt, seeded.Stranger), Granting(s_all));
		Result<CreateLinkedSanctionsResponse> self = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, Mute(seeded.Player, seeded.Admin), Granting(s_all));
		Result<CreateLinkedSanctionsResponse> repeated = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, Mute(seeded.Player, seeded.Player), Granting(s_all));
		Result<CreateLinkedSanctionsResponse> unpermitted = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, Mute(seeded.Player), Granting(Permissions.ModerationWarn));
		Result<CreateLinkedSanctionsResponse> blind = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player, Mute(seeded.Player), Granting(Permissions.ModerationMute));
		Result<CreateLinkedSanctionsResponse> kick = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player,
			new CreateLinkedSanctionsRequest { UserIds = [seeded.Player], Type = SanctionType.Kick }, Granting(Permissions.ModerationKick));
		Result<CreateLinkedSanctionsResponse> unreasoned = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player,
			new CreateLinkedSanctionsRequest { UserIds = [seeded.Player], Type = SanctionType.Ban }, Granting(s_all));
		Result<CreateLinkedSanctionsResponse> tooMany = await ProbeServices.Sanctions(factory).CreateLinkedAsync(SanctionActions.ApiActorOf(seeded.Admin), seeded.Player,
			Mute(Enumerable.Range(1, SanctionService.MaximumLinkedAccounts + 1).Select(i => (long)i).ToArray()), Granting(s_all));

		Assert.Equal(ErrorCodes.ModerationTargetOutranks, outranked.Code);
		Assert.Equal(seeded.Admin, JsonSerializer.SerializeToElement(outranked.Params).GetProperty("UserId").GetInt64());
		Assert.Equal(ErrorCodes.InvalidArgument, unlinked.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, self.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, repeated.Code);
		Assert.Equal(ErrorCodes.Forbidden, unpermitted.Code);
		Assert.Equal(ErrorCodes.Forbidden, blind.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, kick.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, unreasoned.Code);
		Assert.Equal(ErrorCodes.InvalidArgument, tooMany.Code);
		Assert.Empty(await db.Sanctions.AsNoTracking().ToListAsync());
	}
}
