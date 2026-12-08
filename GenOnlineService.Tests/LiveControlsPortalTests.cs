using GenOnlineService.Api;
using GenOnlineService.Portal.Client;
using GenOnlineService.Portal.Client.Layout;
using GenOnlineService.Rest;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class LiveControlsPortalTests
{
	[Fact]
	public void ARoomMuteHasItsOwnWordsIconAndDurations()
	{
		Assert.Equal("Room mute", PortalWords.SanctionType("room_mute"));
		Assert.Equal("mic-off", PortalBadges.IconOfSanction("room_mute"));
		Assert.Equal("600", SanctionDecision.DefaultDuration("room_mute"));
		Assert.Equal("Room mute 10 minutes", SanctionDecision.DurationText("room_mute", "600"));
		Assert.Equal("Mute 1 hour", SanctionDecision.DurationText("mute", "3600"));
		Assert.False(SanctionDecision.Blocked("room_mute", null));
	}

	[Fact]
	public void TheRoomRequestsReachTheServiceAsItReadsThem()
	{
		string patch = JsonSerializer.Serialize(new PortalRoomModeration { Locked = true }, PortalJson.Options);
		Assert.Equal("{\"locked\":true}", patch);
		RoomModerationRequest read = JsonSerializer.Deserialize<RoomModerationRequest>(patch, ApiResults.Json)!;
		Assert.Equal((null, (bool?)true), (read.SlowModeS, read.Locked));

		RoomClearRequest clear = JsonSerializer.Deserialize<RoomClearRequest>(JsonSerializer.Serialize(new PortalRoomClear { SinceS = 900, Reason = "spam" }, PortalJson.Options), ApiResults.Json)!;
		Assert.Equal((900L, "spam"), (clear.SinceS, clear.Reason));

		StaffLobbyKickRequest kick = JsonSerializer.Deserialize<StaffLobbyKickRequest>(JsonSerializer.Serialize(new PortalLobbyKick { UserId = 7, Reason = "spam" }, PortalJson.Options), ApiResults.Json)!;
		Assert.Equal((7L, "spam"), (kick.UserId, kick.Reason));

		CreateSanctionRequest sanction = JsonSerializer.Deserialize<CreateSanctionRequest>(JsonSerializer.Serialize(new PortalSanctionRequest { Type = "room_mute", DurationS = 600, RoomId = 5 }, PortalJson.Options), ApiResults.Json)!;
		Assert.Equal((SanctionType.RoomMute, (long?)5), (sanction.Type, sanction.RoomId));
	}

	[Fact]
	public void ThePortalReadsTheLiveRooms()
	{
		LiveRoomsResponse sent = new() { Rooms = [new LiveRoom { Id = 3, Name = "Main", ParentId = 1, SlowModeS = 30, Locked = true, Online = 12 }] };
		PortalLiveRooms read = JsonSerializer.Deserialize<PortalLiveRooms>(JsonSerializer.Serialize(sent, ApiResults.Json), PortalJson.Options)!;
		Assert.Equal(new PortalLiveRoom { Id = 3, Name = "Main", ParentId = 1, SlowModeS = 30, Locked = true, Online = 12 }, Assert.Single(read.Rooms));
	}
}
