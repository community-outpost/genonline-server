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

	// MVC binds [FromBody] with its own options (Program sets no naming policy), not ApiResults.Json
	private static readonly JsonSerializerOptions s_mvcBinding = new(new Microsoft.AspNetCore.Mvc.JsonOptions().JsonSerializerOptions) { PropertyNamingPolicy = null };

	[Fact]
	public void TheRoomRequestsBindFromThePortalBodiesThroughMvc()
	{
		RoomModerationRequest slow = JsonSerializer.Deserialize<RoomModerationRequest>(JsonSerializer.Serialize(new PortalRoomModeration { SlowModeS = 30 }, PortalJson.Options), s_mvcBinding)!;
		Assert.Equal(30, slow.SlowModeS);

		RoomClearRequest clear = JsonSerializer.Deserialize<RoomClearRequest>(JsonSerializer.Serialize(new PortalRoomClear { SinceS = 900, Reason = "spam" }, PortalJson.Options), s_mvcBinding)!;
		Assert.Equal((900L, "spam"), (clear.SinceS, clear.Reason));

		StaffLobbyKickRequest kick = JsonSerializer.Deserialize<StaffLobbyKickRequest>(JsonSerializer.Serialize(new PortalLobbyKick { UserId = 7, Reason = "spam" }, PortalJson.Options), s_mvcBinding)!;
		Assert.Equal(7L, kick.UserId);

		DiscordBotLinkRequest link = JsonSerializer.Deserialize<DiscordBotLinkRequest>("{\"discord_user_id\":\"123\"}", s_mvcBinding)!;
		Assert.Equal("123", link.DiscordUserId);
	}

	// Every client sends snake_case, so a [FromBody] property whose snake_case name is not its lowercased name needs it spelled out
	[Fact]
	public void EveryBoundBodyNamesItsMultiWordFieldsInSnakeCase()
	{
		string[] unnamed = typeof(RoomControlsController).Assembly.GetTypes()
			.Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t))
			.SelectMany(t => t.GetMethods())
			.SelectMany(m => m.GetParameters())
			.Where(p => p.IsDefined(typeof(Microsoft.AspNetCore.Mvc.FromBodyAttribute), false) && p.ParameterType.Namespace?.StartsWith("GenOnlineService", StringComparison.Ordinal) == true)
			.SelectMany(p => p.ParameterType.GetProperties())
			.Where(prop => JsonNamingPolicy.SnakeCaseLower.ConvertName(prop.Name) != prop.Name.ToLowerInvariant()
				&& !prop.IsDefined(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false))
			.Select(prop => $"{prop.DeclaringType!.Name}.{prop.Name}")
			.Distinct().ToArray();
		Assert.Empty(unnamed);
	}

	[Fact]
	public void ThePortalReadsTheLiveRooms()
	{
		LiveRoomsResponse sent = new() { Rooms = [new LiveRoom { Id = 3, Name = "Main", ParentId = 1, SlowModeS = 30, Locked = true, Online = 12 }] };
		PortalLiveRooms read = JsonSerializer.Deserialize<PortalLiveRooms>(JsonSerializer.Serialize(sent, ApiResults.Json), PortalJson.Options)!;
		Assert.Equal(new PortalLiveRoom { Id = 3, Name = "Main", ParentId = 1, SlowModeS = 30, Locked = true, Online = 12 }, Assert.Single(read.Rooms));
	}
}
