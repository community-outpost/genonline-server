using GenOnlineService.Contracts;
using GenOnlineService.Failover;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests
{
	public class ModLobbySidesTests
	{
		private const long Host = 1;
		private const string Client = "genonline_zerohour";

		// Zero Hour Reborn 4.0: civilian, observer, the twelve armies of Zero Hour and nine of its own
		private const int ModSideCount = 23;
		private const int ModSide = 20;

		private static Lobby LobbyWith(int? sideCount, bool vanillaTeams = false) => ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 10,
			Owner = Host,
			State = (int)ELobbyState.GAME_SETUP,
			Type = (int)ELobbyType.CustomGame,
			VanillaTeams = vanillaTeams,
			SideCount = sideCount,
			Slots = Enumerable.Range(0, 8).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)EPlayerType.SLOT_OPEN,
				UserId = -1
			}).ToList()
		});

		private static async Task<int> SideOfJoiner(Lobby lobby, int favorite)
		{
			UserSession host = new(Host, EUserSessionType.GameClient, Client, "", "", 0, 0);
			Assert.Equal(LobbyMembershipStatus.Success, await lobby.AddCreatorAsync(host, "Host", 0, 0, new UserLobbyPreferences { favorite_side = favorite }));
			return lobby.GetMemberFromUserID(Host)!.Side;
		}

		[Theory]
		[InlineData("{}", null)]
		[InlineData("{\"side_count\":23}", 23)]
		public void HostMaySendTheNumberOfSidesOfItsGame(string json, int? expected) =>
			Assert.Equal(expected, JsonSerializer.Deserialize<CreateLobbyRequest>(json, RealtimeJson.Create())!.SideCount);

		[Theory]
		[InlineData(-2)]
		[InlineData(-1)]
		[InlineData(2)]
		[InlineData(14)]
		[InlineData(22)]
		public void SideOfTheModIsAccepted(int side) => Assert.Null(RealtimeHub.SlotFieldFailure(side, null, default, null, "", sideCount: ModSideCount));

		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		[InlineData(23)]
		public void SideTheModDoesNotHaveIsRefused(int side) =>
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.SlotFieldFailure(side, null, default, null, "", sideCount: ModSideCount)?.Code);

		[Fact]
		public void ModWithFewerArmiesRefusesTheOthersOfTheOriginalGame() =>
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.SlotFieldFailure(13, null, default, null, "", sideCount: 5)?.Code);

		[Fact]
		public void LobbyWithoutANumberOfSidesKeepsTheTwelveArmies()
		{
			Lobby lobby = LobbyWith(null);
			Assert.True(lobby.IsAllowedSide(13));
			Assert.False(lobby.IsAllowedSide(14));
		}

		[Fact]
		public void LimitArmiesLeavesTheThreeBaseArmiesOfAMod()
		{
			Assert.True(LobbyWith(ModSideCount).IsAllowedSide(ModSide));

			Lobby limited = LobbyWith(ModSideCount, vanillaTeams: true);
			Assert.True(limited.IsAllowedSide(4));
			Assert.False(limited.IsAllowedSide(ModSide));
		}

		[Fact]
		public void SideCountSurvivesAHandoverToAnotherCopy() => Assert.Equal(ModSideCount, LobbyWith(ModSideCount).CaptureLiveLocked().SideCount);

		[Fact]
		public async Task JoinerKeepsAFavoriteTheModHas() => Assert.Equal(13, await SideOfJoiner(LobbyWith(ModSideCount), 13));

		[Fact]
		public async Task JoinerStartsOnRandomWhenTheModLacksTheFavorite() => Assert.Equal(-1, await SideOfJoiner(LobbyWith(5), 13));

		[Theory]
		[InlineData(3, true)]
		[InlineData(Lobby.SideCountLimit, true)]
		[InlineData(2, false)]
		[InlineData(-1, false)]
		[InlineData(Lobby.SideCountLimit + 1, false)]
		public void SideCountLeavesAtLeastOneArmyAndHasALimit(int sideCount, bool valid) => Assert.Equal(valid, Lobby.IsValidSideCount(sideCount));
	}
}
