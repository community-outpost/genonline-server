using GenOnlineService.Failover;
using Xunit;

namespace GenOnlineService.Tests;

// A match is queued for the external leaderboards once every player in it has reported, not when the last human leaves the lobby
public class EarlyPublicationTests
{
	private static LobbyMemberLive Human(int slot, long user, int side = 3) =>
		new LobbyMemberLive { SlotIndex = slot, SlotState = (int)EPlayerType.SLOT_PLAYER, UserId = user, DisplayName = "user" + user, Side = side };

	private static LobbyMemberLive Ai(int slot) =>
		new LobbyMemberLive { SlotIndex = slot, SlotState = (int)EPlayerType.SLOT_BRUTAL_AI, Side = 5 };

	private static Lobby LobbyOf(params LobbyMemberLive[] taken) => Lobby.FromLive(new LobbyLive
	{
		Id = 10,
		Owner = taken[0].UserId,
		Name = "lobby",
		State = (int)ELobbyState.INGAME,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount)
			.Select(index => taken.FirstOrDefault(m => m.SlotIndex == index) ?? new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN })
			.ToList()
	});

	[Fact]
	public void TheMatchIsDecidedOnlyOnceEveryPlayerReported()
	{
		Lobby lobby = LobbyOf(Human(0, 5), Human(1, 6));

		lobby.MarkOutcomeSaved(5);
		Assert.False(lobby.HasEveryPlayerReported());

		lobby.MarkOutcomeSaved(6);
		Assert.True(lobby.HasEveryPlayerReported());
	}

	[Fact]
	public void ObserversAndAiNeverHoldTheMatchBack()
	{
		Lobby lobby = LobbyOf(Human(0, 5), Ai(1), Human(2, 7, Constants.OBSERVER_SIDE_VALUE));

		lobby.MarkOutcomeSaved(5);

		Assert.True(lobby.HasEveryPlayerReported());
	}

	[Fact]
	public void ALobbyWithOnlyObserversIsNeverDecidedEarly()
	{
		Lobby lobby = LobbyOf(Human(0, 7, Constants.OBSERVER_SIDE_VALUE));

		Assert.False(lobby.HasEveryPlayerReported());
	}

	[Fact]
	public async Task EachMatchIsQueuedEarlyOnce()
	{
		Lobby lobby = LobbyOf(Human(0, 5), Human(1, 6));
		await lobby.SetMatchID(41);

		Assert.True(lobby.TryTakeEarlyPublication(41));
		Assert.False(lobby.TryTakeEarlyPublication(41));

		// a later match on the same lobby is queued on its own
		await lobby.SetMatchID(42);
		Assert.False(lobby.TryTakeEarlyPublication(41));
		Assert.True(lobby.TryTakeEarlyPublication(42));
	}

	// A report counts once it is saved: one still being written would leave its player's result out of the published entry
	[Fact]
	public void AReportNotYetSavedDoesNotCount()
	{
		Lobby lobby = LobbyOf(Human(0, 5), Human(1, 6));

		lobby.RecordPlayerOutcome(5, true);
		lobby.RecordPlayerOutcome(6, false);
		lobby.MarkOutcomeSaved(6);

		Assert.False(lobby.HasEveryPlayerReported());
	}

	[Fact]
	public async Task ANewMatchForgetsTheSavedReportsOfThePreviousOne()
	{
		Lobby lobby = LobbyOf(Human(0, 5), Human(1, 6));
		lobby.MarkOutcomeSaved(5);
		lobby.MarkOutcomeSaved(6);

		await lobby.SetMatchID(42);

		Assert.False(lobby.HasEveryPlayerReported());
	}

	private static MatchdataMemberModel Player(int team, bool won, int side = 3, bool desynced = false) =>
		new MatchdataMemberModel { user_id = 100, team = team, won = won, side = side, desynced = desynced };

	private static bool Decided(params MatchdataMemberModel[] slots) =>
		Database.MatchHistory.IsDecidedByReports(slots.Select((m, i) => (i, m)).ToDictionary(p => p.i, p => p.m));

	// Reports that leave the winner open are settled by who left first, which only the lobby's deletion knows
	[Fact]
	public void OnlyReportsThatNameOneWinnerDecideTheMatchEarly()
	{
		Assert.True(Decided(Player(-1, true), Player(-1, false)));
		Assert.True(Decided(Player(0, true), Player(0, true), Player(1, false), Player(1, false)));
		Assert.False(Decided(Player(-1, true), Player(-1, true)));
		Assert.False(Decided(Player(-1, false), Player(-1, false)));
		Assert.False(Decided(Player(0, true), Player(1, true)));
		Assert.True(Decided(Player(-1, true, desynced: true), Player(-1, true, desynced: true)));
		Assert.False(Decided());
	}
}
