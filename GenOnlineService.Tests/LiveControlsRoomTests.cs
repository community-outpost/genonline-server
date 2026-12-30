using GenOnlineService.Catalog;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using GenOnlineService.Rooms;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class LiveControlsRoomTests
{
	private static SharedUserData Player(long id) => new(id, new UserSocialContainer(), "n", 1, new PlayerStats(id, 1000, 0, 1000));

	private static RoomCatalogEntry Room(int slowModeS = 0, bool locked = false) => new() { ID = 7, Name = "General", TargetRoomID = 7, SlowModeS = slowModeS, Locked = locked };

	[Fact]
	public void ASlowRoomTakesOneMessagePerIntervalFromEachPlayer()
	{
		SharedUserData one = Player(9001);
		SharedUserData two = Player(9002);
		Assert.True(RoomSlowMode.Rooms.TryConsume(one, 7, 30, 1_000, out _));
		Assert.False(RoomSlowMode.Rooms.TryConsume(one, 7, 30, 11_000, out long retryAfterMs));
		Assert.Equal(20_000, retryAfterMs);
		Assert.True(RoomSlowMode.Rooms.TryConsume(two, 7, 30, 11_000, out _));
		Assert.True(RoomSlowMode.Rooms.TryConsume(one, 8, 30, 11_000, out _));
		Assert.True(RoomSlowMode.Rooms.TryConsume(one, 7, 30, 31_000, out _));
	}

	[Fact]
	public void TheGameCountsOnThePortalKeyOnceAStaffMemberWroteFromThePortal()
	{
		SharedUserData connection = Player(9105);
		Assert.Same(connection, ChatSending.LimitKey(9105, connection));
		// what the game counted before the first line from the portal still counts
		object portal = ChatSending.PortalLimitKey(9105, connection);
		Assert.Same(connection, portal);
		Assert.Same(portal, ChatSending.PortalLimitKey(9105, null));
		Assert.Same(portal, ChatSending.PortalLimitKey(9105, Player(9105)));
		Assert.Same(portal, ChatSending.LimitKey(9105, connection));
		Assert.Same(portal, ChatSending.LimitKey(9105, Player(9105)));

		object offline = ChatSending.PortalLimitKey(9106, null);
		Assert.Same(offline, ChatSending.LimitKey(9106, Player(9106)));
	}

	[Fact]
	public void ALockedRoomRefusesAPlayerAndASlowRoomAnswersLikeTheRateLimit()
	{
		Assert.Null(RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, null, 9003, Player(9003), 0));
		Assert.Null(RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(), 9003, Player(9003), 0));
		Assert.Equal(ErrorCodes.ChatRoomLocked, RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(locked: true), 9003, Player(9003), 0)?.Code);
		// a portal sender without a connection counts on an object of their own
		object portal = new();
		Assert.Equal(ErrorCodes.ChatRoomLocked, RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(locked: true), 9003, portal, 0)?.Code);
		Assert.Null(RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(slowModeS: 10), 9003, portal, 0));
		Assert.Equal(ErrorCodes.ChatRateLimited, RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(slowModeS: 10), 9003, portal, 1_000)?.Code);

		SharedUserData player = Player(9004);
		Assert.Null(RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(slowModeS: 10), 9004, player, 0));
		Assert.Equal(ErrorCodes.ChatRateLimited, RealtimeHub.RoomRefusal(ProbeServices.StaffRoleMap, Room(slowModeS: 10), 9004, player, 1_000)?.Code);
	}

	[Fact]
	public void TheChannelListCarriesSlowModeAndLockOnlyWhileOn()
	{
		List<ChatRoomRow> rows =
		[
			new() { ID = 0, Name = "All Games", Position = 0 },
			new() { ID = 1, Name = "General", ParentID = 0, IsDefault = true, Position = 0, SlowModeS = 30, Locked = true }
		];
		IReadOnlyList<ChannelInfo> channels = RoomCatalogData.Create(rows).Channels();

		string json = JsonSerializer.Serialize(channels, RealtimeJson.Create());
		Assert.Equal("[{\"id\":0,\"name\":\"All Games\",\"parent_id\":null,\"show_all_matches\":false},{\"id\":1,\"name\":\"General\",\"parent_id\":0,\"show_all_matches\":false,\"slow_mode_s\":30,\"locked\":true}]", json);
	}

	[Fact]
	public void TheRoomModerationIsAuditedWithALabel()
	{
		Assert.Equal("room_moderation", ModerationActions.RoomModeration);
		Assert.Equal("Chat room slow mode or lock", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.RoomModeration));
		Assert.Equal("room_clear", ModerationActions.RoomClear);
		Assert.Equal("Chat room cleared", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.RoomClear));
	}
}

[Collection(AdminAreaCollection.Name)]
public class LiveControlsRoomProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private const short RoomID = 500;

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

	internal sealed class RecordingHub(List<(string, string, object?)> sent) : IHubContext<RealtimeHub, IRealtimeClient>
	{
		public IHubClients<IRealtimeClient> Clients { get; } = new RecordingClients(sent);
		public IGroupManager Groups { get; } = new NoGroups();

		private sealed class NoGroups : IGroupManager
		{
			public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
			public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
		}
	}

	internal static async Task<long> AddUser(AppDbContext db, string name, int tag, string? role = null)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		if (role != null)
		{
			db.UserRoles.Add(new UserRole { UserID = user.ID, Role = role, GrantedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}
		return user.ID;
	}

	private static async Task AddRoom(AppDbContext db)
	{
		db.ChatRooms.Add(new ChatRoomRow { ID = RoomID, Name = "Probe room", Position = 500 });
		await db.SaveChangesAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task SlowModeAndLockAreStoredAndAuditedWithTheirOldValues(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await AddRoom(db);
		var rooms = new RoomService(new OneContextFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);

		Result<Empty> set = await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { SlowModeS = 30, Locked = true, Reason = "raid" });

		Assert.True(set.Ok, set.Code);
		ChatRoomRow row = await db.ChatRooms.AsNoTracking().SingleAsync(r => r.ID == RoomID);
		Assert.Equal(30, row.SlowModeS);
		Assert.True(row.Locked);
		AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.RoomModeration);
		Assert.Equal(RoomID, entry.TargetID);
		Assert.Equal("raid", entry.Reason);
		JsonElement details = JsonDocument.Parse(entry.Details!).RootElement;
		Assert.Equal(0, details.GetProperty("before").GetProperty("slow_mode_s").GetInt32());
		Assert.True(details.GetProperty("after").GetProperty("locked").GetBoolean());

		// an omitted field keeps its value and a request that changes nothing writes no audit row
		Assert.True((await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { Locked = true })).Ok);
		Assert.Equal(1, await db.AuditLog.CountAsync(e => e.Action == ModerationActions.RoomModeration));
		Assert.True((await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { SlowModeS = 0 })).Ok);
		row = await db.ChatRooms.AsNoTracking().SingleAsync(r => r.ID == RoomID);
		Assert.Equal(0, row.SlowModeS);
		Assert.True(row.Locked);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnUnknownRoomOrASlowModeOutOfRangeChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await AddRoom(db);
		var rooms = new RoomService(new OneContextFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);

		Assert.Equal(ErrorCodes.NotFound, (await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), 501, new RoomModerationRequest { Locked = true })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { SlowModeS = RoomService.MaximumSlowModeS + 1 })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { SlowModeS = -1 })).Code);

		// players in a parent room sit in its default child, so the parent takes no slow mode or lock
		db.ChatRooms.Add(new ChatRoomRow { ID = 502, Name = "Probe child", ParentID = RoomID, IsDefault = true, Position = 0 });
		await db.SaveChangesAsync();
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ModerateAsync(SanctionActions.ApiActorOf(42), RoomID, new RoomModerationRequest { Locked = true })).Code);
		Assert.False(await db.AuditLog.AnyAsync(e => e.Action == ModerationActions.RoomModeration));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ClearTombstonesTheRecentMessagesOfThatRoomAndSparesOutrankingStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await AddRoom(db);
		long moderator = await AddUser(db, "Warden", 2001, StaffRoles.Moderator);
		long admin = await AddUser(db, "Chief", 2002, StaffRoles.Admin);
		long player = await AddUser(db, "Raider", 2003);
		await ProbeServices.Roles.RunAsync(db);

		List<long> recent = [];
		for (int i = 0; i < 3; i++)
		{
			recent.Add((await new ChatRepository().InsertChannelMessage(db, RoomID, player, "text", $"spam {i}")).ID);
		}
		long old = (await new ChatRepository().InsertChannelMessage(db, RoomID, player, "text", "old")).ID;
		await db.ChatMessages.Where(m => m.ID == old).ExecuteUpdateAsync(u => u.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddHours(-2)));
		long staff = (await new ChatRepository().InsertChannelMessage(db, RoomID, admin, "text", "calm down")).ID;
		long elsewhere = (await new ChatRepository().InsertChannelMessage(db, 501, player, "text", "other room")).ID;

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new RecordingHub(sent));
		try
		{
			Result<RoomClearResponse> cleared = await new RoomService(new OneContextFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals).ClearAsync(SanctionActions.ApiActorOf(moderator), RoomID, new RoomClearRequest { SinceS = 3600, Reason = "raid" });

			Assert.True(cleared.Ok, cleared.Code);
			Assert.Equal(3, cleared.Data!.Cleared);
			Dictionary<long, DateTime?> deleted = await db.ChatMessages.AsNoTracking().ToDictionaryAsync(m => m.ID, m => m.DeletedAt);
			Assert.All(recent, id => Assert.NotNull(deleted[id]));
			Assert.Null(deleted[old]);
			Assert.Null(deleted[staff]);
			Assert.Null(deleted[elsewhere]);

			AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.RoomClear);
			Assert.Equal(RoomID, entry.TargetID);
			Assert.Equal(moderator, entry.ActorID);
			Assert.Equal("raid", entry.Reason);
			Assert.Equal(3, JsonDocument.Parse(entry.Details!).RootElement.GetProperty("count").GetInt32());

			Assert.All(sent, s => Assert.Equal((RealtimeGroups.Channel(RoomID), nameof(IRealtimeClient.MessageDelete)), (s.Group, s.Method)));
			Assert.Equal(recent.Select(id => id.ToString()).OrderBy(id => id), sent.Select(s => ((MessageRefEvent)s.Event!).MessageId).OrderBy(id => id));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ClearNeedsAReasonAWindowAndAKnownRoom(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await AddRoom(db);
		var rooms = new RoomService(new OneContextFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);
		var actor = SanctionActions.ApiActorOf(42);

		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ClearAsync(actor, RoomID, new RoomClearRequest { SinceS = 3600 })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ClearAsync(actor, RoomID, new RoomClearRequest { Reason = "raid" })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ClearAsync(actor, RoomID, new RoomClearRequest { SinceS = 59, Reason = "raid" })).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await rooms.ClearAsync(actor, RoomID, new RoomClearRequest { SinceS = 31L * 86400, Reason = "raid" })).Code);
		Assert.Equal(ErrorCodes.NotFound, (await rooms.ClearAsync(actor, 501, new RoomClearRequest { SinceS = 3600, Reason = "raid" })).Code);
		Assert.False(await db.AuditLog.AnyAsync());
	}
}
