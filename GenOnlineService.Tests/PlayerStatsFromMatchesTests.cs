using System.Text.Json;
using GenOnlineService.Failover;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class PlayerStatsFromMatchesTests
{
	private static MatchPlayer Player(short slot, long? user, int side, string result, uint? durationS = null, bool desynced = false, int unitsKilled = 0) => new MatchPlayer
	{
		Slot = slot,
		UserId = user,
		Side = side,
		Result = result,
		Details = Database.MatchHistory.WriteDetails(new MatchPlayerDetails { duration = durationS, desynced = desynced, units_killed = unitsKilled, total_money = 5000 })
	};

	private static PlayerStats Read(IEnumerable<KeyValuePair<int, int>> values)
	{
		PlayerStats stats = new PlayerStats(1, 0, 0, 0);
		foreach (var (statId, value) in values)
		{
			stats.ProcessFromDB((EStatIndex)statId, value);
		}
		return stats;
	}

	// The client rank formula with the retail point values
	private static int RankPoints(PlayerStats stats) =>
		Math.Max(0, stats.wins.Sum() * 3 + stats.duration.Sum() / 60 - stats.discons.Sum() - stats.desyncs.Sum());

	private static Dictionary<long, PlayerStats> Count(Match match) =>
		Database.UserStats.MatchStatDeltas(match, match.Players).ToDictionary(kv => kv.Key, kv => Read(kv.Value));

	[Fact]
	public void AWinALossADisconnectAndADesyncMoveTheirOwnCountersAndRank()
	{
		Match match = new Match { TrackStats = true, LobbyType = ELobbyType.QuickMatch };
		match.Players.AddRange(new[]
		{
			Player(0, 10, 2, MatchResults.Win, 3600, unitsKilled: 7),
			Player(1, 11, 5, MatchResults.Loss, 1800),
			Player(2, 12, 3, MatchResults.Loss),
			Player(3, 13, 4, MatchResults.Loss, 600, desynced: true)
		});

		Dictionary<long, PlayerStats> stats = Count(match);

		PlayerStats winner = stats[10];
		Assert.Equal(1, winner.wins[2]);
		Assert.Equal(1, winner.games[2]);
		Assert.Equal(60, winner.duration[2]);
		Assert.Equal(7, winner.unitsKilled[2]);
		Assert.Equal(5000, winner.earnings[2]);
		Assert.Equal(1, winner.quickMatchesPerGeneral[2]);
		Assert.Equal(1, winner.gamesOf4p[2]);
		Assert.Equal(4, RankPoints(winner));

		PlayerStats loser = stats[11];
		Assert.Equal(1, loser.losses[5]);
		Assert.Equal(0, loser.wins.Sum());
		Assert.Equal(30, loser.duration[5]);
		Assert.Equal(0, RankPoints(loser));

		PlayerStats disconnected = stats[12];
		Assert.Equal(1, disconnected.discons[3]);
		Assert.Equal(0, disconnected.losses.Sum());
		Assert.Equal(1, disconnected.games[3]);

		PlayerStats desynced = stats[13];
		Assert.Equal(1, desynced.desyncs[4]);
		Assert.Equal(0, desynced.losses.Sum() + desynced.wins.Sum());
	}

	[Fact]
	public void EachPlayerTakesTheOutcomeItsCountersTake()
	{
		Match match = new Match { TrackStats = true };
		match.Players.AddRange(new[]
		{
			Player(0, 10, 2, MatchResults.Win),
			Player(1, 11, 5, MatchResults.Loss, 1800),
			Player(2, 12, 3, MatchResults.Loss),
			Player(3, 13, 4, MatchResults.Win, 600, desynced: true),
			Player(4, 14, Constants.OBSERVER_SIDE_VALUE, MatchResults.Loss, 600)
		});

		Assert.Equal(new Dictionary<long, MatchOutcome>
		{
			[10] = MatchOutcome.Win,
			[11] = MatchOutcome.Loss,
			[12] = MatchOutcome.Disconnect,
			[13] = MatchOutcome.Desync
		}, Database.UserStats.MatchOutcomes(match, match.Players));
		match.TrackStats = false;
		Assert.Empty(Database.UserStats.MatchOutcomes(match, match.Players));
	}

	[Fact]
	public void AServerAwardedWinWithoutAReportStaysAWin()
	{
		Match match = new Match { TrackStats = true };
		match.Players.Add(Player(0, 10, 2, MatchResults.Win));

		PlayerStats stats = Count(match)[10];
		Assert.Equal(1, stats.wins[2]);
		Assert.Equal(0, stats.discons.Sum());
		Assert.Equal(1, stats.customGamesPerGeneral[2]);
	}

	[Fact]
	public void ObserversAndAiAreNotCounted()
	{
		Match match = new Match { TrackStats = true };
		match.Players.AddRange(new[]
		{
			Player(0, 10, 2, MatchResults.Win, 600),
			Player(1, null, 3, MatchResults.Loss, 600),
			Player(2, 14, -2, MatchResults.Loss),
			Player(3, 15, Constants.OBSERVER_SIDE_VALUE, MatchResults.Loss, 600)
		});

		Dictionary<long, PlayerStats> stats = Count(match);
		Assert.Equal(new long[] { 10 }, stats.Keys.ToArray());
		Assert.Equal(1, stats[10].gamesOf2p[2]);
	}

	[Fact]
	public void AMatchWithoutTrackedStatsCountsNothing()
	{
		Match match = new Match { TrackStats = false };
		match.Players.Add(Player(0, 10, 2, MatchResults.Win, 600));
		Assert.Empty(Database.UserStats.MatchStatDeltas(match, match.Players));
	}

	[Fact]
	public void ARandomPlayerWhoNeverReportedTakesOnlyTheDisconnect()
	{
		Match match = new Match { TrackStats = true };
		match.Players.Add(Player(0, 10, -1, MatchResults.Loss));

		PlayerStats stats = Count(match)[10];
		Assert.Equal(1, stats.discons[0]);
		Assert.Equal(0, stats.games.Sum());
	}

	private static readonly Dictionary<int, int> LegacyDocument = new()
	{
		[(int)EStatIndex.WINS_PER_GENERAL_0 + 2] = 3,
		[(int)EStatIndex.DURATION_PER_GENERAL_0 + 2] = 120,
		[(int)EStatIndex.SURRENDERS_PER_GENERAL_0 + 13] = 2,
		[(int)EStatIndex.QUICKMATCHES_PER_GENERAL_0 + 14] = 1,
		[(int)EStatIndex.BATTLEHONORS] = 64,
		[(int)EStatIndex.MAXWINSINAROW] = 5,
		[(int)EStatIndex.LOCALE] = 4
	};

	[Fact]
	public void ALegacyDocumentBecomesRowsThatReadBackTheSame()
	{
		var (generals, game) = PlayerStatColumns.RowsOf(7, ClientGames.ZeroHour, LegacyDocument);
		Assert.Equal(new short[] { 2, 13, 14 }, generals.Select(g => g.General).ToArray());
		Assert.Equal(3, generals[0].Wins);
		Assert.Equal(64, game!.BattleHonors);

		PlayerStats fromRows = new PlayerStats(7, 1000, 0, 1000);
		PlayerStatColumns.Apply(fromRows, generals, game);
		PlayerStats fromDocument = new PlayerStats(7, 1000, 0, 1000);
		foreach (var (statId, value) in LegacyDocument.Where(kv => kv.Key != (int)EStatIndex.LOCALE))
		{
			fromDocument.ProcessFromDB((EStatIndex)statId, value);
		}

		// The endpoint keeps its shape and its values, only the locale that it never sent is dropped
		JsonSerializerOptions options = RealtimeJson.Create();
		Assert.Equal(JsonSerializer.Serialize(PlayerStatsResponse.Of(fromDocument), options), JsonSerializer.Serialize(PlayerStatsResponse.Of(fromRows), options));
	}

	[Fact]
	public void AnEmptyDocumentGivesNoRows()
	{
		var (generals, game) = PlayerStatColumns.RowsOf(7, ClientGames.ZeroHour, new Dictionary<int, int> { [(int)EStatIndex.LOCALE] = 3, [0] = 0 });
		Assert.Empty(generals);
		Assert.Null(game);
	}

	private static Lobby FinishedLobby(long matchId) => Lobby.FromLive(new LobbyLive
	{
		Id = 10,
		Owner = 10,
		Name = "lobby",
		State = (int)ELobbyState.INGAME,
		MatchId = (ulong)matchId,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
		{
			SlotIndex = index,
			SlotState = (int)EPlayerType.SLOT_OPEN,
			UserId = -1
		}).ToList()
	});

	private static void SeedUnfinished(AppDbContext db, long matchId, string? game = ClientGames.ZeroHour, bool firstWins = true, ELobbyType lobbyType = ELobbyType.QuickMatch)
	{
		Match match = new Match { Id = matchId, Name = "m", MapName = "map", RosterType = "1v1", TrackStats = true, LobbyType = lobbyType, StartedAt = MatchSeed.Origin, Game = game };
		match.Players.Add(Player(0, 10, 2, firstWins ? MatchResults.Win : MatchResults.Loss, 3600));
		match.Players.Add(Player(1, 11, 3, firstWins ? MatchResults.Loss : MatchResults.Win, 3600));
		db.Matches.Add(match);
	}

	private static async Task<PlayerStats> Stored(AppDbContext db, long userId, string game = ClientGames.ZeroHour)
	{
		PlayerStats stats = new PlayerStats(userId, 0, 0, 0);
		List<PlayerGeneralStat> generals = await db.PlayerGeneralStats.Where(s => s.UserId == userId && s.Game == game).ToListAsync();
		PlayerStatColumns.Apply(stats, generals, await db.PlayerGameStats.SingleOrDefaultAsync(s => s.UserId == userId && s.Game == game));
		return stats;
	}

	private static async Task Finish(ProbeDatabase probe, long matchId)
	{
		await using AppDbContext db = probe.Open();
		await Database.MatchHistory.FinalizeAndScheduleExternalPublication(db, FinishedLobby(matchId));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFinalizeRetryDoesNotCountTheMatchTwice(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			SeedUnfinished(db, 1);
			await db.SaveChangesAsync();
		}

		await Finish(probe, 1);
		await Finish(probe, 1);

		await using AppDbContext check = probe.Open();
		PlayerStats winner = await Stored(check, 10);
		Assert.Equal(1, winner.wins[2]);
		Assert.Equal(60, winner.duration[2]);
		Assert.Equal(1, (await Stored(check, 11)).losses[3]);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task MatchesFinishingTogetherForOnePlayerAreAllCounted(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			for (long id = 1; id <= 4; ++id)
			{
				SeedUnfinished(db, id);
			}
			await db.SaveChangesAsync();
		}

		await Task.WhenAll(Enumerable.Range(1, 4).Select(id => Finish(probe, id)));

		await using AppDbContext check = probe.Open();
		Assert.Equal(4, (await Stored(check, 10)).wins[2]);
		Assert.Equal(4, (await Stored(check, 11)).losses[3]);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnOutcomeExtendsItsOwnStreakAndEndsTheOthers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			SeedUnfinished(db, 1);
			SeedUnfinished(db, 2);
			SeedUnfinished(db, 3, firstWins: false, lobbyType: ELobbyType.CustomGame);
			SeedUnfinished(db, 4, firstWins: false);
			await db.SaveChangesAsync();
		}

		await Finish(probe, 1);
		await Finish(probe, 2);
		await using (AppDbContext check = probe.Open())
		{
			PlayerStats leader = await Stored(check, 10);
			Assert.Equal((2, 2, 2, 2), (leader.winsInARow, leader.maxWinsInARow, leader.QMwinsInARow, leader.maxQMwinsInARow));
			PlayerStats trailer = await Stored(check, 11);
			Assert.Equal((2, 2, 0), (trailer.lossesInARow, trailer.maxLossesInARow, trailer.winsInARow));
		}

		// A custom game loss ends the win streak and leaves the quick match win streak alone
		await Finish(probe, 3);
		await using (AppDbContext check = probe.Open())
		{
			PlayerStats leader = await Stored(check, 10);
			Assert.Equal((0, 2, 1, 1, 2), (leader.winsInARow, leader.maxWinsInARow, leader.lossesInARow, leader.maxLossesInARow, leader.QMwinsInARow));
			PlayerStats trailer = await Stored(check, 11);
			Assert.Equal((1, 0, 2, 0), (trailer.winsInARow, trailer.lossesInARow, trailer.maxLossesInARow, trailer.QMwinsInARow));
		}

		await Finish(probe, 4);
		await using (AppDbContext check = probe.Open())
		{
			PlayerStats leader = await Stored(check, 10);
			Assert.Equal((2, 2, 0, 2), (leader.lossesInARow, leader.maxLossesInARow, leader.QMwinsInARow, leader.maxQMwinsInARow));
			PlayerStats trailer = await Stored(check, 11);
			Assert.Equal((2, 2, 1, 1), (trailer.winsInARow, trailer.maxWinsInARow, trailer.QMwinsInARow, trailer.maxQMwinsInARow));
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AGeneralsMatchNeverTouchesZeroHourStats(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			SeedUnfinished(db, 1, ClientGames.Generals);
			SeedUnfinished(db, 2, null);
			await db.SaveChangesAsync();
		}

		await Finish(probe, 1);
		await Finish(probe, 2);

		await using AppDbContext check = probe.Open();
		Assert.Equal(1, (await Stored(check, 10, ClientGames.Generals)).wins[2]);
		Assert.Equal(1, (await Stored(check, 10, ClientGames.ZeroHour)).wins[2]);
		Assert.Equal(1, (await Stored(check, 11, ClientGames.Generals)).losses[3]);
		Assert.Equal(2, await check.PlayerGeneralStats.CountAsync(s => s.UserId == 10));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TodayByArmyCountsOnlyTheMatchesOfOneGame(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = MatchSeed.Origin.AddHours(1);
		MatchSeed.Add(db, 1, MatchSeed.Origin, game: ClientGames.Generals, players: new SeedPlayer(5, Side: 2));
		MatchSeed.Add(db, 2, MatchSeed.Origin, game: ClientGames.ZeroHour, players: new SeedPlayer(5, Side: 3));
		MatchSeed.Add(db, 3, MatchSeed.Origin, players: new SeedPlayer(5, Side: 3));
		await db.SaveChangesAsync();

		FactionStatsStructure generals = await Database.FactionStats.Compute(db, now, ClientGames.Generals);
		FactionStatsStructure zeroHour = await Database.FactionStats.Compute(db, now, ClientGames.ZeroHour);
		Assert.Equal(1, generals.matches[0]);
		Assert.Equal(0, generals.matches[1]);
		Assert.Equal(0, zeroHour.matches[0]);
		Assert.Equal(2, zeroHour.matches[1]);
	}
}
