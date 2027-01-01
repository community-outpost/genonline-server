using GenOnlineService.Failover;
using Xunit;

namespace GenOnlineService.Tests
{
	public class AnticheatPeerTests
	{
		[Fact]
		public void APeerWithoutAnEosIdIsNotAnnouncedToAnticheat()
		{
			LobbyLive live = new LobbyLive
			{
				Id = 20,
				Owner = 990001,
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
				{
					SlotIndex = index,
					SlotState = (int)(index == 0 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
					UserId = index == 0 ? 990001 : -1
				}).ToList()
			};
			LobbyMember member = ProbeServices.LobbyOf(live).GetMemberFromUserID(990001)!;

			Assert.Equal(string.Empty, member.MiddlewareUserID);
			Assert.Null(Lobby.AnticheatPeerFor(member));
		}
	}
}
