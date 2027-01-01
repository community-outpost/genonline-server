using GenOnlineService.Failover;
using Xunit;

namespace GenOnlineService.Tests;

// A start that records no match must not carry the match of an earlier start of the same lobby
public class StaleMatchIdTests
{
	[Fact]
	public async Task AStartWithoutAMatchClearsThePreviousMatch()
	{
		Lobby lobby = ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 10,
			Owner = 5,
			Name = "lobby",
			State = (int)ELobbyState.GAME_SETUP,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount)
				.Select(index => index == 0
					? new LobbyMemberLive { SlotIndex = 0, SlotState = (int)EPlayerType.SLOT_PLAYER, UserId = 5, DisplayName = "user5", Side = 3 }
					: index == 1
						? new LobbyMemberLive { SlotIndex = 1, SlotState = (int)EPlayerType.SLOT_BRUTAL_AI, Side = 5 }
						: new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN })
				.ToList()
		});
		await lobby.SetMatchID(41);

		await lobby.UpdateState(ELobbyState.INGAME);

		Assert.Equal(0UL, lobby.MatchID);
	}
}
