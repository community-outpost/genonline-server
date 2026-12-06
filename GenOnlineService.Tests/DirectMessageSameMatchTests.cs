using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	// Whispers between two people in the same running match are refused, the hub answers chat.same_match
	public class DirectMessageSameMatchTests
	{
		private const long Host = 1;
		private const long Observer = 2;
		private const long Outsider = 3;

		private static Lobby NewLobby(ELobbyState state) => Lobby.FromLive(new LobbyLive
		{
			Id = 10,
			Owner = Host,
			State = (int)state,
			Type = (int)ELobbyType.CustomGame,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index == 0 ? Host : index == 1 ? Observer : -1,
				Side = index == 1 ? ClientFeatures.ObserverSide : -1
			}).ToList()
		});

		[Fact]
		public void PlayerAndObserverOfARunningMatchAreRefusedBothWays()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.True(lobby.InStartedMatchWith(Host, Observer));
			Assert.True(lobby.InStartedMatchWith(Observer, Host));
		}

		[Theory]
		[InlineData(ELobbyState.GAME_SETUP)]
		[InlineData(ELobbyState.COUNTDOWN)]
		[InlineData(ELobbyState.COMPLETE)]
		public void LobbiesNotInGameAllowDirectMessages(ELobbyState state)
		{
			Assert.False(NewLobby(state).InStartedMatchWith(Host, Observer));
		}

		[Fact]
		public void SomeoneOutsideTheMatchCanStillBeMessaged()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.False(lobby.InStartedMatchWith(Host, Outsider));
			Assert.False(lobby.InStartedMatchWith(Outsider, Observer));
		}

		[Fact]
		public void GroupLineSkipsTheOthersInTheRunningMatch()
		{
			Assert.Equal([Host, Outsider], NewLobby(ELobbyState.INGAME).OutsideStartedMatchOf(Host, [Host, Outsider, Observer]));
		}

		[Fact]
		public void GroupLineReachesEveryoneOutsideARunningMatch()
		{
			Assert.Equal([Host, Outsider, Observer], NewLobby(ELobbyState.GAME_SETUP).OutsideStartedMatchOf(Host, [Host, Outsider, Observer]));
		}

		[Fact]
		public void TheRefusalCodeIsChatSameMatch()
		{
			Assert.Equal("chat.same_match", ErrorCodes.ChatSameMatch);
		}
	}
}
