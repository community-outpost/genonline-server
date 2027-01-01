using Database;
using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class MatchWithAiTests
{
	private const long Alice = 5;
	private const long Bob = 6;

	private sealed class StubWorkerStore : IMatchIdWorkerStore
	{
		public Task<MatchIdSlot?> AcquireAsync(string holder, long nowSecond, int windowSeconds, CancellationToken cancellationToken) =>
			Task.FromResult<MatchIdSlot?>(new MatchIdSlot(1, 1, nowSecond, nowSecond + windowSeconds));

		public Task<bool> ExtendAsync(MatchIdSlot slot, long reservedUntil, CancellationToken cancellationToken) => Task.FromResult(true);
	}

	private static LobbyMemberLive Human(int slot, long user, int team = -1, int side = 3) =>
		new LobbyMemberLive { SlotIndex = slot, SlotState = (int)EPlayerType.SLOT_PLAYER, UserId = user, DisplayName = "user" + user, Side = side, Team = team };

	private static LobbyMemberLive Ai(int slot, EPlayerType difficulty, int team = -1, int side = 5) =>
		new LobbyMemberLive { SlotIndex = slot, SlotState = (int)difficulty, Side = side, Team = team, Color = 4, StartPosition = 2 };

	private static Lobby LobbyOf(LobbyCountsLive? atStart = null, params LobbyMemberLive[] taken) => ProbeServices.LobbyOf(new LobbyLive
	{
		Id = 10,
		Owner = Alice,
		Name = "lobby",
		State = (int)ELobbyState.INGAME,
		AtStart = atStart,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount)
			.Select(index => taken.FirstOrDefault(m => m.SlotIndex == index) ?? new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN })
			.ToList()
	});

	// one generator, so two matches of a test never share an id
	private static readonly MatchIdGenerator s_matchIds = new MatchIdGenerator(new StubWorkerStore(), TimeProvider.System, "test");

	private static Task<ulong> Start(AppDbContext db, Lobby lobby) => new MatchRepository().CreatePlaceholderMatchHistory(db, lobby, s_matchIds);

	[Theory]
	[InlineData(2, 0, true)]
	[InlineData(2, 1, true)]
	[InlineData(3, 4, true)]
	[InlineData(1, 1, false)]
	[InlineData(1, 7, false)]
	[InlineData(0, 2, false)]
	public void AMatchIsRecordedWhenTwoHumansStartItWithOrWithoutAi(int humans, int ai, bool recorded)
	{
		Assert.Equal(recorded, Lobby.RecordsMatch(humans));
		Assert.Equal(recorded, LobbyOf(new LobbyCountsLive { Humans = humans, Ai = ai }).WasRecordedAtStart());
	}

	[Fact]
	public void ALobbyThatNeverStartedRecordsNothing()
	{
		Assert.False(LobbyOf().WasRecordedAtStart());
	}

	[Theory]
	[InlineData("zerohour", false, true, false)]
	[InlineData("zerohour", true, false, false)]
	[InlineData("generals", false, false, true)]
	[InlineData("generals", true, false, false)]
	public void AMatchWithAiReachesNoLadderOrRating(string game, bool hasAi, bool published, bool rated)
	{
		Assert.Equal(published, MatchOutcomes.PublishesExternally(game, hasAi));
		Assert.Equal(rated, MatchOutcomes.RatesLocally(game, hasAi));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAiSlotIsStoredWithItsSeatAndADifficultyName(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		long withAi = (long)await Start(db, LobbyOf(null, Human(0, Alice, team: 0), Human(1, Bob, team: 0), Ai(2, EPlayerType.SLOT_BRUTAL_AI, team: 1), Ai(3, EPlayerType.SLOT_EASY_AI, team: 1)));
		long humansOnly = (long)await Start(db, LobbyOf(null, Human(0, Alice), Human(1, Bob)));
		Assert.NotEqual(0, withAi);

		Assert.True((await db.Matches.SingleAsync(m => m.Id == withAi)).HasAi);
		Assert.False((await db.Matches.SingleAsync(m => m.Id == humansOnly)).HasAi);

		List<MatchPlayer> players = await db.MatchPlayers.Where(p => p.MatchId == withAi).OrderBy(p => p.Slot).ToListAsync();
		Assert.Equal(new long?[] { Alice, Bob, null, null }, players.Select(p => p.UserId));
		MatchPlayer brutal = players[2];
		Assert.Equal((5, (short)1, 4), (brutal.Side!.Value, brutal.Team!.Value, brutal.Color!.Value));
		MatchPlayerDetails details = MatchHistory.ReadDetails(brutal.Details);
		Assert.Equal(("Brutal AI", EPlayerType.SLOT_BRUTAL_AI, 2), (details.display_name, details.slot_state, details.startpos));
		Assert.Equal("Easy AI", MatchHistory.ReadDetails(players[3].Details).display_name);
		Assert.Equal("user5", MatchHistory.ReadDetails(players[0].Details).display_name);
		Assert.Equal("2v2", (await db.Matches.SingleAsync(m => m.Id == withAi)).RosterType);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheArmyStatisticsLeaveOutMatchesWithAi(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;

		MatchSeed.Add(db, 1, now, players: [new SeedPlayer(Alice, Side: 2), new SeedPlayer(Bob, Side: 3, Result: MatchResults.Loss)]);
		MatchSeed.Add(db, 2, now, players: [new SeedPlayer(Alice, Side: 2), new SeedPlayer(Bob, Side: 2)]);
		db.ChangeTracker.Entries<Match>().Single(e => e.Entity.Id == 2).Entity.HasAi = true;
		await db.SaveChangesAsync();

		FactionStatsStructure stats = await ProbeServices.FactionRows.Compute(db, now, ClientGames.ZeroHour);
		Assert.Equal((1, 1), (stats.matches[0], stats.wins[0]));
		Assert.Equal((1, 0), (stats.matches[1], stats.wins[1]));
	}

	private static Dictionary<int, MatchdataMemberModel> Members(params (int Slot, long User, EPlayerType State, int Team, int Side)[] slots) =>
		slots.ToDictionary(s => s.Slot, s => new MatchdataMemberModel { user_id = s.User, slot_state = s.State, team = s.Team, side = s.Side });

	private static (int, long, EPlayerType, int, int) H(int slot, long user, int team = -1, int side = 3) => (slot, user, EPlayerType.SLOT_PLAYER, team, side);

	private static (int, long, EPlayerType, int, int) A(int slot, int team = -1) => (slot, -1, EPlayerType.SLOT_MED_AI, team, 5);

	private static Dictionary<long, bool> Reported(params (long User, bool Won)[] reports) => reports.ToDictionary(r => r.User, r => r.Won);

	[Fact]
	public void WithoutAiTheTimestampsDecide()
	{
		Assert.Null(MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice), H(1, Bob)), Reported((Alice, false), (Bob, false))));
	}

	[Fact]
	public void HumansWhoAllLostToTheOnlyAiSideGiveItTheWin()
	{
		Assert.Equal([2, 3], MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice, team: 0), H(1, Bob, team: 0), A(2, team: 1), A(3, team: 1)), Reported((Alice, false), (Bob, false)))!.Order());
		// opposing humans who both lost were beaten by the AI too
		Assert.Equal([2], MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice), H(1, Bob), A(2)), Reported((Alice, false), (Bob, false)))!);
	}

	[Fact]
	public void HumansOnOneSideNeverWinWithoutAReportedWin()
	{
		var members = Members(H(0, Alice, team: 0), H(1, Bob, team: 0), A(2, team: 1));
		Assert.Empty(MatchOutcomes.WinnersAgainstAi(members, Reported())!);
		Assert.Empty(MatchOutcomes.WinnersAgainstAi(members, Reported((Alice, false)))!);
	}

	[Fact]
	public void NobodyWinsWhenTheWinningAiCannotBeTold()
	{
		// two AI sides, and an AI that only played on the humans' own team
		Assert.Empty(MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice), A(1), A(2)), Reported((Alice, false)))!);
		Assert.Empty(MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice, team: 0), H(1, Bob, team: 0), A(2, team: 0)), Reported((Alice, false), (Bob, false)))!);
	}

	[Fact]
	public void OpposingHumansWithAMissingReportStillCompareTimestamps()
	{
		Assert.Null(MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice), H(1, Bob), A(2)), Reported((Alice, false))));
		// an observer is no player: the one human left shares a side with nobody
		Assert.Empty(MatchOutcomes.WinnersAgainstAi(Members(H(0, Alice), H(1, Bob, side: Constants.OBSERVER_SIDE_VALUE), A(2)), Reported())!);
	}

	// Without a report that names a winner, who left last decides; a player who conceded or a desync overrules that
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WithoutAReportedWinTheLastToLeaveWins(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime at = DateTime.UtcNow;

		async Task<string> Decide(Action<Lobby> happened, Func<ulong, Task>? reported = null, params LobbyMemberLive[] players)
		{
			Lobby lobby = LobbyOf(null, players.Length > 0 ? players : [Human(0, Alice), Human(1, Bob)]);
			ulong matchID = await Start(db, lobby);
			if (reported != null) await reported(matchID);
			happened(lobby);
			await ProbeServices.Results.DetermineLobbyWinnerIfNotPresent(db, lobby);
			return String.Join(' ', await db.MatchPlayers.Where(p => p.MatchId == (long)matchID).OrderBy(p => p.Slot).Select(p => p.Result).ToListAsync());
		}

		Assert.Equal("loss win", await Decide(lobby => { lobby.TimeMemberLeft[Alice] = at; lobby.TimeMemberLeft[Bob] = at.AddSeconds(5); }));
		// the drop during the game counts, not when the player was removed from the lobby
		Assert.Equal("loss win", await Decide(lobby =>
		{
			lobby.TimePlayerAbandonedIngame[Alice] = at;
			lobby.TimeMemberLeft[Alice] = at.AddMinutes(9);
			lobby.TimeMemberLeft[Bob] = at.AddSeconds(5);
		}));
		Assert.Equal("win loss", await Decide(lobby => { lobby.RecordPlayerOutcome(Bob, false); lobby.TimeMemberLeft[Bob] = at.AddSeconds(5); }));
		Assert.Equal("loss loss", await Decide(_ => { }));
		Assert.Equal("loss loss", await Decide(lobby => lobby.TimeMemberLeft[Bob] = at, async matchID =>
		{
			await new MatchRepository().CommitPlayerOutcome(db, 0, matchID, 2, 0, 0, 0, 0, 0, 0, 0, true, true, 60);
			await new MatchRepository().CommitPlayerOutcome(db, 1, matchID, 3, 0, 0, 0, 0, 0, 0, 0, false, true, 60);
		}));
		Assert.Equal("win loss win loss", await Decide(lobby => { lobby.TimeMemberLeft[Alice] = at.AddSeconds(5); lobby.TimeMemberLeft[Bob] = at; }, null,
			Human(0, Alice, team: 0), Human(1, Bob, team: 1), Human(2, 900001, team: 0), Human(3, 900002, team: 1)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task HumansWhoAllLostToAiGetNoWinHoweverLateTheyLeft(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Lobby lobby = LobbyOf(null, Human(0, Alice, team: 0), Human(1, Bob, team: 0), Ai(2, EPlayerType.SLOT_BRUTAL_AI, team: 1));
		long matchID = (long)await Start(db, lobby);
		lobby.RecordPlayerOutcome(Alice, false);
		lobby.RecordPlayerOutcome(Bob, false);
		lobby.TimeMemberLeft[Alice] = DateTime.UtcNow.AddMinutes(-5);
		lobby.TimeMemberLeft[Bob] = DateTime.UtcNow;

		await ProbeServices.Results.DetermineLobbyWinnerIfNotPresent(db, lobby);

		Dictionary<short, string?> results = await db.MatchPlayers.Where(p => p.MatchId == matchID).ToDictionaryAsync(p => p.Slot, p => p.Result);
		Assert.Equal(MatchResults.Loss, results[0]);
		Assert.Equal(MatchResults.Loss, results[1]);
		Assert.Equal(MatchResults.Win, results[2]);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AHumanWhoReportedBeatingTheAiWinsWithTheirTeam(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Lobby lobby = LobbyOf(null, Human(0, Alice, team: 0), Human(1, Bob, team: 0), Ai(2, EPlayerType.SLOT_BRUTAL_AI, team: 1));
		long matchID = (long)await Start(db, lobby);
		await new MatchRepository().UpdateMatchHistorySetWinFlag(db, (ulong)matchID, 0, true);

		await ProbeServices.Results.DetermineLobbyWinnerIfNotPresent(db, lobby);

		Dictionary<short, string?> results = await db.MatchPlayers.Where(p => p.MatchId == matchID).ToDictionaryAsync(p => p.Slot, p => p.Result);
		Assert.Equal((MatchResults.Win, MatchResults.Win, MatchResults.Loss), (results[0], results[1], results[2]));
	}
}
