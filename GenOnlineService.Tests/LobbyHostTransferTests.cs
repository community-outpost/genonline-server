using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	public class LobbyHostTransferTests
	{
		private const long Host = 1;
		private const long Guest = 2;
		private const long Third = 3;

		// Slot 0 holds the host, 1 the guest, 2 the third player, 3 a brutal AI, 4 is open and the rest are closed
		private static Lobby NewLobby(ELobbyState state = ELobbyState.GAME_SETUP, ELobbyType type = ELobbyType.CustomGame)
		{
			EPlayerType[] states = { EPlayerType.SLOT_PLAYER, EPlayerType.SLOT_PLAYER, EPlayerType.SLOT_PLAYER, EPlayerType.SLOT_BRUTAL_AI, EPlayerType.SLOT_OPEN, EPlayerType.SLOT_CLOSED, EPlayerType.SLOT_CLOSED, EPlayerType.SLOT_CLOSED };
			return ProbeServices.LobbyOf(new LobbyLive
			{
				Id = 10,
				Owner = Host,
				State = (int)state,
				Type = (int)type,
				StartPhase = state == ELobbyState.COUNTDOWN ? "countdown" : "none",
				CountdownEndsAtMs = state == ELobbyState.COUNTDOWN ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000 : null,
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
				{
					SlotIndex = index,
					SlotState = (int)states[index],
					UserId = index < 3 ? index + 1 : -1,
					Side = 10 + index,
					Color = index,
					JoinSequence = index < 3 ? index + 1 : 0
				}).ToList()
			});
		}

		[Fact]
		public async Task TheHostHandsOverAndTheTwoSwapSeats()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.Success, await lobby.TransferHostAsync(Host, Third));

			Assert.Equal(Third, lobby.Owner);
			LobbyMember newHost = lobby.GetMemberFromUserID(Third)!;
			LobbyMember oldHost = lobby.GetMemberFromUserID(Host)!;
			Assert.Equal(0, newHost.SlotIndex);
			Assert.Same(newHost, lobby.Members[0]);
			Assert.Equal(2, oldHost.SlotIndex);
			Assert.Same(oldHost, lobby.Members[2]);
			Assert.Equal(12, newHost.Side);
			Assert.Equal(10, oldHost.Side);
			Assert.True(newHost.IsReady);
			Assert.Equal(1, lobby.GetMemberFromUserID(Guest)!.SlotIndex);
			Assert.Equal(3, lobby.Members.Count(m => m.IsHuman()));
		}

		[Fact]
		public async Task AHandOverClearsEveryOtherReadyFlagAndTheNewHostStaysReady()
		{
			Lobby lobby = NewLobby();
			lobby.GetMemberFromUserID(Guest)!.SetReadyState(true);
			lobby.GetMemberFromUserID(Third)!.SetReadyState(true);

			Assert.Equal(LobbyMembershipStatus.Success, await lobby.TransferHostAsync(Host, Third));

			Assert.True(lobby.GetMemberFromUserID(Third)!.IsReady);
			Assert.False(lobby.GetMemberFromUserID(Guest)!.IsReady);
			Assert.False(lobby.GetMemberFromUserID(Host)!.IsReady);
		}

		[Fact]
		public async Task OnlyTheHostCanHandOver()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.ActorNotHost, await lobby.TransferHostAsync(Guest, Third));
			Assert.Equal(ErrorCodes.LobbyNotHost, RealtimeHub.TransferHostResult(LobbyMembershipStatus.ActorNotHost).Code);
			Assert.Equal(Host, lobby.Owner);
		}

		[Theory]
		[InlineData(Host)]
		[InlineData(-1L)]
		[InlineData(99L)]
		public async Task TheTargetMustBeAnotherHumanMember(long target)
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.NoChange, await lobby.TransferHostAsync(Host, target));
			Assert.Equal(ErrorCodes.NotFound, RealtimeHub.TransferHostResult(LobbyMembershipStatus.NoChange).Code);
			Assert.Equal(Host, lobby.Owner);
			Assert.Equal(0, lobby.GetMemberFromUserID(Host)!.SlotIndex);
		}

		[Theory]
		[InlineData(ELobbyState.INGAME, ELobbyType.CustomGame)]
		[InlineData(ELobbyState.COUNTDOWN, ELobbyType.CustomGame)]
		[InlineData(ELobbyState.GAME_SETUP, ELobbyType.QuickMatch)]
		public async Task NoHandOverOutsideTheSetupOfACustomLobby(ELobbyState state, ELobbyType type)
		{
			Lobby lobby = NewLobby(state, type);
			Assert.Equal(LobbyMembershipStatus.NotInSetup, await lobby.TransferHostAsync(Host, Guest));
			Assert.Equal(ErrorCodes.LobbyNotInSetup, RealtimeHub.TransferHostResult(LobbyMembershipStatus.NotInSetup).Code);
			Assert.Equal(Host, lobby.Owner);
		}
	}
}
