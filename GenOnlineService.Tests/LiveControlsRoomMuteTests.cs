using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class LiveControlsRoomMuteRuleTests
{
	[Fact]
	public void ARoomMuteNeedsTheMutePermissionAndKeepsItsOwnName()
	{
		Assert.Equal(Permissions.ModerationMute, SanctionActions.PermissionFor(SanctionType.RoomMute));
		Assert.Equal("\"room_mute\"", JsonSerializer.Serialize(SanctionType.RoomMute, RealtimeJson.Create()));
		Assert.Equal(SanctionTypes.RoomMute, SanctionActions.TypeName(SanctionType.RoomMute));
		Assert.Equal(SanctionTypes.Warn, SanctionActions.TypeName(SanctionType.Warn));
		Assert.Equal("Room mute", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.RoomMute));
		Assert.Equal("Room mute lifted", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.RoomUnmute));
	}

	[Fact]
	public void TheNoticeNamesTheRoom()
	{
		string json = JsonSerializer.Serialize(new ModerationNoticeEvent { Action = ModerationAction.Mute, Reason = "spam", ExpiresAt = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc), ChannelId = "channel:7" }, RealtimeJson.Create());
		Assert.Equal("{\"action\":\"mute\",\"reason\":\"spam\",\"expires_at\":\"2026-12-09T00:00:00Z\",\"channel_id\":\"channel:7\"}", json);
	}

	[Fact]
	public void AnOffenceLadderHasNoRoomToMuteIn()
	{
		OffenceRequest request = new()
		{
			Code = "room_spam",
			Title = "Room spam",
			PlayerText = "Spam",
			LookbackDays = 30,
			Ladder = [new OffenceStep { Type = SanctionType.RoomMute, DurationS = 3600 }]
		};
		Assert.NotNull(OffenceService.Validate(request));
	}

	[Fact]
	public async Task AnAutomatedRuleCannotGiveARoomMute()
	{
		Result<CreateSanctionResponse> applied = await ProbeServices.Sanctions(null!).ApplyAsync(SanctionActions.ApiActorOf(1), 2, SanctionType.RoomMute, 3600, "spam");
		Assert.Equal(ErrorCodes.InvalidArgument, applied.Code);
	}
}

[Collection(AdminAreaCollection.Name)]
public class LiveControlsRoomMuteProbeTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private const short RoomID = 500;
	private const short OtherRoomID = 501;

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static async Task<(long Moderator, long Player)> Seed(AppDbContext db)
	{
		db.ChatRooms.Add(new ChatRoomRow { ID = RoomID, Name = "Probe room", Position = 500 });
		db.ChatRooms.Add(new ChatRoomRow { ID = OtherRoomID, Name = "Other room", Position = 501 });
		await db.SaveChangesAsync();
		long moderator = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 3001, StaffRoles.Moderator);
		long player = await LiveControlsRoomProbeTests.AddUser(db, "Flooder", 3002);
		await ProbeServices.Roles.RunAsync(db);
		return (moderator, player);
	}

	private static Task<Result<CreateSanctionResponse>> RoomMute(ProbeDatabase probe, long by, long target, long? roomID, long? durationS = 3600, params string[] permissions) =>
		ProbeServices.Sanctions(new OneContextFactory(probe)).CreateAsync(by, target, new CreateSanctionRequest { Type = SanctionType.RoomMute, RoomId = roomID, DurationS = durationS, Reason = "flooding" },
			Granting(permissions.Length == 0 ? [Permissions.ModerationMute] : permissions));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARoomMuteHoldsInItsRoomOnlyAndReachesThePlayer(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player) = await Seed(db);
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Result<CreateSanctionResponse> created = await RoomMute(probe, moderator, player, RoomID);

			Assert.True(created.Ok, created.Code);
			Sanction mute = await db.Sanctions.AsNoTracking().SingleAsync(s => s.UserID == player);
			Assert.Equal(SanctionTypes.RoomMute, mute.Type);
			Assert.Equal(RoomID, mute.RoomID);
			Assert.NotNull(await ProbeServices.SanctionRows.GetActiveRoomMute(db, player, RoomID));
			Assert.Null(await ProbeServices.SanctionRows.GetActiveRoomMute(db, player, OtherRoomID));
			Assert.Null(await ProbeServices.SanctionRows.GetActiveMute(db, player));

			AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.TargetID == player);
			Assert.Equal(ModerationActions.RoomMute, entry.Action);
			Assert.Equal(RoomID, JsonDocument.Parse(entry.Details!).RootElement.GetProperty("room_id").GetInt32());

			(string group, string method, object? notice) = Assert.Single(sent);
			Assert.Equal((RealtimeGroups.User(player), nameof(IRealtimeClient.ModerationNotice)), (group, method));
			// the stored end is rounded to the precision of the database
			ModerationNoticeEvent told = Assert.IsType<ModerationNoticeEvent>(notice);
			Assert.InRange(told.ExpiresAt!.Value, mute.ExpiresAt!.Value.AddSeconds(-1), mute.ExpiresAt.Value.AddSeconds(1));
			Assert.Equal(new ModerationNoticeEvent { Action = ModerationAction.Mute, Reason = "flooding", ExpiresAt = told.ExpiresAt, ChannelId = Database.Chat.ChannelConversationKey(RoomID) }, told);

			Result<SanctionsResponse> history = await ProbeServices.Sanctions(new OneContextFactory(probe)).ListAsync(player, activeOnly: true);
			SanctionInfo listed = Assert.Single(history.Data!.Sanctions);
			Assert.Equal((SanctionType.RoomMute, (long?)RoomID), (listed.Type, listed.RoomId));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARoomMuteNeedsTheMutePermissionAKnownRoomAndADuration(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player) = await Seed(db);

		Assert.Equal(ErrorCodes.Forbidden, (await RoomMute(probe, moderator, player, RoomID, permissions: Permissions.ModerationKick)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await RoomMute(probe, moderator, player, null)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await RoomMute(probe, moderator, player, 999)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await RoomMute(probe, moderator, player, RoomID, durationS: null)).Code);
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await RoomMute(probe, player, moderator, RoomID)).Code);
		Result<CreateSanctionResponse> muteWithRoom = await ProbeServices.Sanctions(new OneContextFactory(probe)).CreateAsync(moderator, player,
			new CreateSanctionRequest { Type = SanctionType.Mute, RoomId = RoomID, DurationS = 3600 }, Granting(Permissions.ModerationMute));
		Assert.Equal(ErrorCodes.InvalidArgument, muteWithRoom.Code);
		Assert.False(await db.Sanctions.AnyAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARoomMuteIsEditedAndLiftedLikeAMuteAndTellsThePlayerItsRoom(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		(long moderator, long player) = await Seed(db);
		var factory = new OneContextFactory(probe);
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			long id = (await RoomMute(probe, moderator, player, RoomID)).Data!.SanctionId;
			DateTime later = DateTime.UtcNow.AddDays(1);

			Result<Empty> edited = await ProbeServices.Sanctions(factory).EditAsync(SanctionActions.ApiActorOf(moderator), id, new EditSanctionRequest { ExpiresAt = later, ChangeReason = "kept going" }, Granting(Permissions.ModerationMute));
			Assert.True(edited.Ok, edited.Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await ProbeServices.Sanctions(factory).EditAsync(SanctionActions.ApiActorOf(moderator), id, new EditSanctionRequest { Permanent = true, ChangeReason = "forever" }, Granting(Permissions.ModerationMute))).Code);
			ModerationNoticeEvent extended = Assert.IsType<ModerationNoticeEvent>(sent[^1].Event);
			Assert.Equal(Database.Chat.ChannelConversationKey(RoomID), extended.ChannelId);

			Result<Empty> lifted = await ProbeServices.Sanctions(factory).LiftAsync(moderator, id, "calmed down", Granting(Permissions.ModerationMute));
			Assert.True(lifted.Ok, lifted.Code);
			Assert.Null(await ProbeServices.SanctionRows.GetActiveRoomMute(db, player, RoomID));
			Assert.Equal(new ModerationNoticeEvent { Action = ModerationAction.Unmute, ChannelId = Database.Chat.ChannelConversationKey(RoomID) }, sent[^1].Event);
			Assert.True(await db.AuditLog.AnyAsync(e => e.Action == ModerationActions.RoomUnmute && e.TargetID == player));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}
}
