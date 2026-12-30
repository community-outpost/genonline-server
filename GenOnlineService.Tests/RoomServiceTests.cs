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

using GenOnlineService.Catalog;
using GenOnlineService.Rest;
using GenOnlineService.Rooms;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class RoomServiceTests
{
	private sealed class ProbeFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static readonly Database.ModerationActor s_staff = SanctionActions.ApiActorOf(42);

	private static RoomService Rooms(ProbeDatabase probe) => new(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);

	// The seed reads data/rooms.json of the service project
	private static async Task SeedAsync(RoomService rooms)
	{
		DirectoryInfo? dir = new(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
		{
			dir = dir.Parent;
		}
		string before = CatalogStartup.DataDirectory;
		CatalogStartup.DataDirectory = Path.Combine(dir!.FullName, "GenOnlineService", "data");
		try
		{
			await rooms.SeedAsync();
		}
		finally
		{
			CatalogStartup.DataDirectory = before;
		}
	}

	private static async Task<List<JsonElement>> Audit(ProbeDatabase probe, string action)
	{
		await using AppDbContext db = probe.Open();
		List<AuditLogEntry> entries = await db.AuditLog.AsNoTracking().Where(a => a.Action == action && a.TargetKind == AuditTargetKinds.Room && a.ActorID == 42).OrderBy(a => a.ID).ToListAsync();
		return entries.Select(a => JsonDocument.Parse(a.Details!).RootElement).ToList();
	}

	private static string[] Names(RoomsResponse rooms) => rooms.Rooms.Select(r => r.Name + (r.IsDefault ? "*" : "") + (r.Enabled ? "" : "-")).ToArray();

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSeedRunsOnlyWhileThereAreNoRooms(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = Rooms(probe);

		await SeedAsync(rooms);
		Assert.Equal(["All Games", "General*", "Tournament"], Names(await rooms.ListAsync()));

		Assert.True((await rooms.UpdateAsync(s_staff, 2, new RoomUpdateRequest { Name = "Cups" })).Ok);
		await SeedAsync(rooms);
		Assert.Equal(["All Games", "General*", "Cups"], Names(await rooms.ListAsync()));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffChangesAreStoredAndAudited(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = Rooms(probe);
		await SeedAsync(rooms);

		Result<RoomsResponse> added = await rooms.CreateAsync(s_staff, new RoomCreateRequest { Name = " Ladder ", ParentId = 0, Game = "zerohour" });
		Assert.True(added.Ok, added.Code);
		Assert.Equal(["All Games", "General*", "Tournament", "Ladder"], Names(added.Data!));
		Assert.Equal("zerohour", added.Data!.Rooms[3].Game);
		JsonElement create = Assert.Single(await Audit(probe, ModerationActions.RoomCreate));
		Assert.Equal((0, 1), (create.GetProperty("before").GetArrayLength(), create.GetProperty("after").GetArrayLength()));

		// disabling the default promotes the next sibling, and the slow mode of the room stays
		await using (AppDbContext db = probe.Open())
		{
			await db.ChatRooms.Where(r => r.ID == 1).ExecuteUpdateAsync(u => u.SetProperty(r => r.SlowModeS, 30));
		}
		Result<RoomsResponse> disabled = await rooms.UpdateAsync(s_staff, 1, new RoomUpdateRequest { Enabled = false });
		Assert.Equal(["All Games", "General-", "Tournament*", "Ladder"], Names(disabled.Data!));
		Assert.Equal(2, Assert.Single(await Audit(probe, ModerationActions.RoomUpdate)).GetProperty("promoted").GetInt32());
		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal(30, (await db.ChatRooms.SingleAsync(r => r.ID == 1)).SlowModeS);
		}

		Result<RoomsResponse> ordered = await rooms.ReorderAsync(s_staff, new RoomReorderRequest { ParentId = 0, Ids = [3, 1, 2] });
		Assert.Equal(["All Games", "Ladder", "General-", "Tournament*"], Names(ordered.Data!));
		Assert.Equal(2, (await Audit(probe, ModerationActions.RoomUpdate)).Count);

		// a refused change and one that changes nothing write nothing
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.CreateAsync(s_staff, new RoomCreateRequest { Name = "", ParentId = 0 })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.UpdateAsync(s_staff, 40, new RoomUpdateRequest { Name = "x" })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ReorderAsync(s_staff, new RoomReorderRequest { ParentId = 0, Ids = [1] })).Code);
		Assert.True((await rooms.UpdateAsync(s_staff, 3, new RoomUpdateRequest { Name = "Ladder" })).Ok);
		Assert.Equal(["All Games", "Ladder", "General-", "Tournament*"], Names(await rooms.ListAsync()));
		Assert.Equal((1, 2), ((await Audit(probe, ModerationActions.RoomCreate)).Count, (await Audit(probe, ModerationActions.RoomUpdate)).Count));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AReloadTakesTheStoredRoomsAndKeepsTheLastGoodOnes(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = Rooms(probe);
		await SeedAsync(rooms);
		await using AppDbContext db = probe.Open();
		string[] Channels() => rooms.Current.Channels().Select(c => c.Name).ToArray();

		await rooms.ReloadAsync(db);
		Assert.Equal(["All Games", "General", "Tournament"], Channels());

		Assert.True((await rooms.UpdateAsync(s_staff, 2, new RoomUpdateRequest { Enabled = false })).Ok);
		await rooms.ReloadAsync(db);
		Assert.Equal(["All Games", "General"], Channels());

		// two defaults under one parent break the rules, so the rooms in memory stay
		await db.ChatRooms.Where(r => r.ID == 2).ExecuteUpdateAsync(u => u.SetProperty(r => r.Enabled, true).SetProperty(r => r.IsDefault, true));
		await rooms.ReloadAsync(db);
		Assert.Equal(["All Games", "General"], Channels());
	}
}
