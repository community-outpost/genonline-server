using GenOnlineService.Flags;
using System.Text.Json.Nodes;
using Xunit;

namespace GenOnlineService.Tests;

public class FlagSeedTests
{
	[Fact]
	public void ClientsDefaultToSmallScreenshotsAndLobbyHostMigration()
	{
		var config = (JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!;
		var flags = FlagSeed.FromGroupedConfig(config).ToDictionary(flag => flag.Key);
		Assert.Equal(960, flags["client.telemetry.screenshot_width"].Value.GetInt32());
		Assert.Equal(540, flags["client.telemetry.screenshot_height"].Value.GetInt32());
		Assert.True(flags["client.lobby.host_migration"].Value.GetBoolean());
	}

	[Fact]
	public void ClientsSendNoMatchEventsUntilTheFlagIsTurnedOn()
	{
		var config = (JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!;
		var flags = FlagSeed.FromGroupedConfig(config).ToDictionary(flag => flag.Key);
		Assert.False(flags["client.telemetry.match_events"].Value.GetBoolean());
		Assert.False(flags["client.feedback.enabled"].Value.GetBoolean());
	}
}
