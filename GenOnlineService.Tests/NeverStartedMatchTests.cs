using Database;
using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class NeverStartedMatchTests
{
	private static MatchdataMemberModel Player(long user, uint? duration = null, int side = 3) =>
		new MatchdataMemberModel { user_id = user, side = side, duration = duration };

	private static Dictionary<int, MatchdataMemberModel> Members(params MatchdataMemberModel[] players) =>
		players.Select((p, slot) => (p, slot)).ToDictionary(x => x.slot, x => x.p);

	[Fact]
	public void AMatchThatEndedAtOnceWithoutADurationNeverStarted()
	{
		Assert.True(MatchHistory.NeverStarted(Members(Player(5), Player(6)), TimeSpan.FromMilliseconds(300)));
	}

	[Fact]
	public void AnySavedDurationMeansTheGameRan()
	{
		Assert.False(MatchHistory.NeverStarted(Members(Player(5, duration: 2), Player(6)), TimeSpan.FromMilliseconds(300)));
	}

	[Fact]
	public void AMatchThatLastedLongerThanTheWindowIsDecidedNormally()
	{
		Assert.False(MatchHistory.NeverStarted(Members(Player(5), Player(6)), MatchHistory.NeverStartedWindow));
	}

	[Fact]
	public void AnObserverDurationDoesNotCount()
	{
		Assert.True(MatchHistory.NeverStarted(Members(Player(5), Player(6), Player(7, duration: 30, side: Constants.OBSERVER_SIDE_VALUE)), TimeSpan.FromSeconds(1)));
	}

	private const long Alice = 5;
	private const long Bob = 6;

	private sealed class StubWorkerStore : IMatchIdWorkerStore
	{
		public Task<MatchIdSlot?> AcquireAsync(string holder, long nowSecond, int windowSeconds, CancellationToken cancellationToken) =>
			Task.FromResult<MatchIdSlot?>(new MatchIdSlot(1, 1, nowSecond, nowSecond + windowSeconds));

		public Task<bool> ExtendAsync(MatchIdSlot slot, long reservedUntil, CancellationToken cancellationToken) => Task.FromResult(true);
	}

	private static readonly MatchIdGenerator s_matchIds = new MatchIdGenerator(new StubWorkerStore(), TimeProvider.System, "test");

	private static LobbyMemberLive Human(int slot, long user) =>
		new LobbyMemberLive { SlotIndex = slot, SlotState = (int)EPlayerType.SLOT_PLAYER, UserId = user, DisplayName = "user" + user, Side = 3, Team = -1 };

	private static Lobby TwoPlayers() => Lobby.FromLive(new LobbyLive
	{
		Id = 10,
		Owner = Alice,
		Name = "lobby",
		State = (int)ELobbyState.INGAME,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount)
			.Select(index => index switch { 0 => Human(0, Alice), 1 => Human(1, Bob), _ => new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN } })
			.ToList()
	});

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedLaunchLeavesTheMatchWithoutAResult(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Lobby lobby = TwoPlayers();
		long matchID = (long)await new MatchRepository().CreatePlaceholderMatchHistory(db, lobby, s_matchIds);
		lobby.TimeMemberLeft[Alice] = DateTime.UtcNow;
		lobby.TimeMemberLeft[Bob] = DateTime.UtcNow.AddMilliseconds(300);

		await MatchHistory.FinalizeAndScheduleExternalPublication(db, lobby);

		Assert.All(await db.MatchPlayers.Where(p => p.MatchId == matchID).Select(p => p.Result).ToListAsync(), Assert.Null);
		Assert.NotNull(await db.Matches.Where(m => m.Id == matchID).Select(m => m.FinishedAt).SingleAsync());
		Assert.False(await db.MatchPublications.AnyAsync(p => p.MatchId == matchID));
	}
}
