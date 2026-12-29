using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	public class LobbyReadyAcceptTests
	{
		// Slot 0 holds the host (1), slots 1 and 2 the players 2 and 3, the rest are open
		private static Lobby NewLobby(ELobbyState state = ELobbyState.GAME_SETUP) => ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 10,
			Owner = 1,
			Name = "lobby",
			State = (int)state,
			Type = (int)ELobbyType.CustomGame,
			StartPhase = state == ELobbyState.COUNTDOWN ? "countdown" : "none",
			CountdownEndsAtMs = state == ELobbyState.COUNTDOWN ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000 : null,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index <= 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index <= 2 ? index + 1 : -1
			}).ToList()
		});

		[Fact]
		public void ReadyFalseIsRefusedAndChangesNothing()
		{
			LobbyMember member = NewLobby().GetMemberFromUserID(2)!;
			Failure? failure = RealtimeHub.AcceptReady(member, false);
			Assert.Equal(ErrorCodes.InvalidArgument, failure?.Code);
			Assert.False(member.IsReady);

			member.SetReadyState(true);
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.AcceptReady(member, false)?.Code);
			Assert.True(member.IsReady);
		}

		[Fact]
		public void ReadyTrueAcceptsAndARepeatSucceedsWithNoWait()
		{
			LobbyMember member = NewLobby().GetMemberFromUserID(2)!;
			Assert.Null(RealtimeHub.AcceptReady(member, true));
			Assert.True(member.IsReady);
			Assert.Null(RealtimeHub.AcceptReady(member, true));
			Assert.True(member.IsReady);
		}

		[Fact]
		public void AChangeClearsEveryFlagAndCancelsThePendingStart()
		{
			Lobby lobby = NewLobby(ELobbyState.COUNTDOWN);
			lobby.GetMemberFromUserID(2)!.SetReadyState(true);
			lobby.GetMemberFromUserID(3)!.SetReadyState(true);

			lobby.ResetReadyStates();
			lobby.CancelStartForSettingsChangeLocked();

			Assert.False(lobby.GetMemberFromUserID(2)!.IsReady);
			Assert.False(lobby.GetMemberFromUserID(3)!.IsReady);
			Assert.Equal(ELobbyState.GAME_SETUP, lobby.State);
		}

		[Fact]
		public void ForceReadyClearsNoFlag()
		{
			Lobby lobby = NewLobby();
			lobby.ForceReady();
			Assert.True(lobby.GetMemberFromUserID(2)!.IsReady);
			Assert.True(lobby.GetMemberFromUserID(3)!.IsReady);
		}
	}
}
