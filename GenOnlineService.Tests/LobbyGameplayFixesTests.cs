using System.Text.Json;
using GenOnlineService.Failover;
using GenOnlineService.Flags;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GenOnlineService.Tests
{
	public class LobbyGameplayFixesTests
	{
		private const long Host = 1;
		private const long Guest = 2;

		private static readonly FlagSnapshot s_flags = FlagSnapshot.Parse(1, """
			{"flags":{
				"client.gameplay_fixes.ping_wheel":{"state":"ENABLED","variants":{"on":"fixed","off":"original"},"defaultVariant":"on","targeting":{"if":[{"==":[{"var":"targetingKey"},"1"]},"off","on"]}},
				"client.lobby.host_migration":{"state":"ENABLED","variants":{"on":true},"defaultVariant":"on"}}}
			""");

		private static JsonElement? FixesFor(FlagSnapshot flags, long user)
		{
			var catalog = new FlagCatalog(new FlagRepository());
			catalog.Install(flags);
			var environment = ServiceEnvironment.Read(new ConfigurationBuilder().Build(), isDevelopment: true);
			return new LobbyGameplayFixes(catalog, ProbeServices.StaffRoleMap, environment).For(new UserSession(user, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0));
		}

		private static LobbyLive LiveOf(JsonElement? fixes) => new()
		{
			Id = 10,
			Owner = Host,
			State = (int)ELobbyState.GAME_SETUP,
			Type = (int)ELobbyType.CustomGame,
			GameplayFixes = fixes,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index < 2 ? index + 1 : -1,
				JoinSequence = index + 1
			}).ToList()
		};

		private static JsonElement StateJson(Lobby lobby) => JsonSerializer.SerializeToElement(RealtimeLobbies.StateOf(lobby), RealtimeJson.Create());

		[Fact]
		public void TheCreatorsTargetedRulesAreTaken()
		{
			Assert.Equal("""{"ping_wheel":"original"}""", FixesFor(s_flags, Host)!.Value.GetRawText());
			Assert.Equal("""{"ping_wheel":"fixed"}""", FixesFor(s_flags, Guest)!.Value.GetRawText());
			Assert.Null(FixesFor(FlagSnapshot.Empty, Host));
		}

		[Fact]
		public async Task TheRulesSurviveHostMigrationAndTheLiveState()
		{
			Lobby lobby = ProbeServices.LobbyOf(LiveOf(FixesFor(s_flags, Host)));
			await lobby.RemoveMemberAsync(Host);
			Assert.Equal(Guest, lobby.Owner);

			LobbyLive live = await lobby.RunExclusiveAsync(() => Task.FromResult(lobby.CaptureLiveLocked()));
			Lobby restored = ProbeServices.LobbyOf(JsonSerializer.Deserialize<LobbyLive>(JsonSerializer.Serialize(live))!);
			Assert.Equal("original", StateJson(restored).GetProperty("gameplay_fixes").GetProperty("ping_wheel").GetString());
		}

		[Fact]
		public void ACaptureOfAnOlderCopySendsNoRules()
		{
			string older = JsonSerializer.Serialize(LiveOf(null));
			Assert.DoesNotContain("GameplayFixes", older);
			Assert.False(StateJson(ProbeServices.LobbyOf(JsonSerializer.Deserialize<LobbyLive>(older)!)).TryGetProperty("gameplay_fixes", out _));
		}
	}
}
