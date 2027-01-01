using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	// A setting change that disallows a slot's side moves the slot to its favourite army and colour, or to random
	public class LobbySettingsResetTests
	{
		private const int Observer = ClientFeatures.ObserverSide;
		private const int Usa = 2, China = 3, ChinaTank = 8, GlaToxin = 11;

		// the host in slot 0 on USA with colour 0, players 2 and 3 in slots 1 and 2, an AI in slot 3
		private static Lobby NewLobby(int side1, int color1, int side2, int color2, int aiSide = -1, int aiColor = -1, bool allowObservers = true, bool vanillaTeams = false) => ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 10,
			Owner = 1,
			Name = "lobby",
			State = (int)ELobbyState.GAME_SETUP,
			Type = (int)ELobbyType.CustomGame,
			AllowObservers = allowObservers,
			VanillaTeams = vanillaTeams,
			MaxCameraHeight = 310,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index <= 2 ? EPlayerType.SLOT_PLAYER : index == 3 ? EPlayerType.SLOT_MED_AI : EPlayerType.SLOT_OPEN),
				UserId = index <= 2 ? index + 1 : -1,
				Side = index switch { 0 => Usa, 1 => side1, 2 => side2, 3 => aiSide, _ => -1 },
				Color = index switch { 0 => 0, 1 => color1, 2 => color2, 3 => aiColor, _ => -1 }
			}).ToList()
		});

		private static Dictionary<long, UserLobbyPreferences> Favourites(params (long User, int Side, int Color)[] entries) =>
			entries.ToDictionary(e => e.User, e => new UserLobbyPreferences { favorite_side = e.Side, favorite_color = e.Color });

		private static LobbyMember Slot(Lobby lobby, int index) => lobby.GetMemberFromSlot(index)!;

		[Fact]
		public void ClosingTheObserverSeatMovesItsPlayersToTheirFavouriteArmyAndColour()
		{
			Lobby lobby = NewLobby(Observer, -1, China, 4);
			lobby.UpdateAllowObservers(false, Favourites((2, ChinaTank, 6), (3, Usa, 1)));

			Assert.Equal(ChinaTank, Slot(lobby, 1).Side);
			Assert.Equal(6, Slot(lobby, 1).Color);
			// a player on an army keeps it and their colour
			Assert.Equal(China, Slot(lobby, 2).Side);
			Assert.Equal(4, Slot(lobby, 2).Color);
			Assert.Equal(ChinaTank, RealtimeLobbies.StateOf(lobby).Slots[1].Side);
		}

		[Fact]
		public void AFavouriteColourAnotherSlotHoldsBecomesRandom()
		{
			Lobby lobby = NewLobby(Observer, -1, China, 4);
			lobby.UpdateAllowObservers(false, Favourites((2, Usa, 4)));

			Assert.Equal(Usa, Slot(lobby, 1).Side);
			Assert.Equal(-1, Slot(lobby, 1).Color);
		}

		[Fact]
		public void AnObserverWithoutAFavouriteArmyMovesToRandom()
		{
			Lobby lobby = NewLobby(Observer, -1, Observer, -1);
			lobby.UpdateAllowObservers(false, Favourites((2, Observer, 5)));

			Assert.Equal(-1, Slot(lobby, 1).Side);
			Assert.Equal(5, Slot(lobby, 1).Color);
			// no stored preferences keep the colour and send the side to random
			Assert.Equal(-1, Slot(lobby, 2).Side);
			Assert.Equal(-1, Slot(lobby, 2).Color);
		}

		[Fact]
		public void ALimitedLobbyRefusesAGeneral()
		{
			Lobby lobby = NewLobby(China, 2, Usa, 3, vanillaTeams: true);

			Assert.NotNull(RealtimeLobbies.RefuseLimitedArmy(lobby, [ChinaTank], "side"));
			Assert.NotNull(RealtimeLobbies.RefuseLimitedArmy(lobby, [null, GlaToxin], "slots.side"));
		}

		[Fact]
		public void ALimitedLobbyTakesRandomABaseArmyAndTheObserverSeat()
		{
			Lobby lobby = NewLobby(China, 2, Usa, 3, vanillaTeams: true);

			Assert.Null(RealtimeLobbies.RefuseLimitedArmy(lobby, [-1, Usa, China, Observer, null], "side"));
		}

		[Fact]
		public void AnUnlimitedLobbyTakesAGeneral()
		{
			Lobby lobby = NewLobby(China, 2, Usa, 3);

			Assert.Null(RealtimeLobbies.RefuseLimitedArmy(lobby, [ChinaTank, GlaToxin], "side"));
		}

		[Fact]
		public void LimitingArmiesMovesAGeneralToTheFavouriteBaseArmy()
		{
			Lobby lobby = NewLobby(ChinaTank, 2, GlaToxin, 3);
			lobby.UpdateVanillaTeams(true, Favourites((2, China, 2), (3, GlaToxin, 3)));

			Assert.Equal(China, Slot(lobby, 1).Side);
			Assert.Equal(2, Slot(lobby, 1).Color);
			// a favourite general is not allowed either, so the first allowed choice, random, takes its place
			Assert.Equal(-1, Slot(lobby, 2).Side);
			Assert.Equal(3, Slot(lobby, 2).Color);
			Assert.Equal(Usa, Slot(lobby, 0).Side);
			Assert.True(RealtimeLobbies.StateOf(lobby).Settings.VanillaTeams);
		}

		[Fact]
		public void LimitingArmiesKeepsObserversAndBaseArmies()
		{
			Lobby lobby = NewLobby(Observer, -1, China, 4);
			lobby.UpdateVanillaTeams(true, Favourites((2, ChinaTank, 6), (3, Usa, 1)));

			Assert.Equal(Observer, Slot(lobby, 1).Side);
			Assert.Equal(-1, Slot(lobby, 1).Color);
			Assert.Equal(China, Slot(lobby, 2).Side);
			Assert.Equal(4, Slot(lobby, 2).Color);
		}

		[Fact]
		public void AnAiOnAGeneralMovesToRandomAndKeepsItsColour()
		{
			Lobby lobby = NewLobby(China, 1, China, 2, aiSide: ChinaTank, aiColor: 7);
			lobby.UpdateVanillaTeams(true, Favourites());

			Assert.Equal(-1, Slot(lobby, 3).Side);
			Assert.Equal(7, Slot(lobby, 3).Color);
		}

		[Fact]
		public void ClosingObserversInALimitedLobbySkipsAFavouriteGeneral()
		{
			Lobby lobby = NewLobby(Observer, -1, China, 4, vanillaTeams: true);
			lobby.UpdateAllowObservers(false, Favourites((2, ChinaTank, 6)));

			Assert.Equal(-1, Slot(lobby, 1).Side);
			Assert.Equal(6, Slot(lobby, 1).Color);
		}

		[Fact]
		public void LiftingTheLimitsMovesNobody()
		{
			Lobby lobby = NewLobby(Observer, -1, China, 4, allowObservers: true, vanillaTeams: true);
			lobby.UpdateVanillaTeams(false, Favourites((2, ChinaTank, 6)));
			lobby.UpdateAllowObservers(true, Favourites((2, ChinaTank, 6)));

			Assert.Equal(Observer, Slot(lobby, 1).Side);
			Assert.Equal(-1, Slot(lobby, 1).Color);
		}

		[Theory]
		[InlineData(100)]
		[InlineData(310)]
		[InlineData(1000)]
		public void CameraHeightInsideTheRangeIsAccepted(int height)
		{
			Assert.Null(RealtimeHub.CameraHeightFailure(height));
			Lobby lobby = NewLobby(China, 1, China, 2);
			lobby.UpdateMaxCameraHeight((ushort)height);
			Assert.Equal(height, RealtimeLobbies.StateOf(lobby).Settings.MaxCameraHeight);
		}

		[Theory]
		[InlineData(99)]
		[InlineData(0)]
		[InlineData(1001)]
		[InlineData(int.MinValue)]
		public void CameraHeightOutsideTheRangeIsRefused(int height)
		{
			Failure? failure = RealtimeHub.CameraHeightFailure(height);
			Assert.Equal(ErrorCodes.InvalidArgument, failure?.Code);
			Assert.Equal("{\"Field\":\"settings.max_camera_height\"}", System.Text.Json.JsonSerializer.Serialize(failure?.Params));
			Lobby lobby = NewLobby(China, 1, China, 2);
			lobby.UpdateMaxCameraHeight((ushort)Math.Clamp(height, 0, ushort.MaxValue));
			Assert.Equal(310, RealtimeLobbies.StateOf(lobby).Settings.MaxCameraHeight);
		}

		[Fact]
		public void NoCameraHeightIsNoChange() => Assert.Null(RealtimeHub.CameraHeightFailure(null));
	}
}
