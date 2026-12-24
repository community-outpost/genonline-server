using System.Data.Common;
using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace GenOnlineService.Tests;

public class StandingsReadTests
{
	private const long MatchId = 78;

	// Points calculated from an empty standing would overwrite the stored ones
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedReadLeavesTheStoredStandingsAlone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Lobby lobby = Lobby.FromLive(new LobbyLive
		{
			Id = 10,
			Owner = 10,
			Name = "lobby",
			Type = (int)ELobbyType.QuickMatch,
			Build = new LiveBuild { Game = ClientGames.Generals },
			State = (int)ELobbyState.INGAME,
			MatchId = MatchId,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN, UserId = -1 }).ToList()
		});
		await using AppDbContext db = probe.Open();
		long winner = (await Database.Users.Create(db, "StandingWinner")).ID;
		long loser = (await Database.Users.Create(db, "StandingLoser")).ID;
		Match match = new() { Id = MatchId, Name = "standings", MapName = "map", RosterType = "1v1", TrackStats = true, LobbyType = ELobbyType.QuickMatch, StartedAt = MatchSeed.Origin, Game = ClientGames.Generals };
		match.Players.Add(new MatchPlayer { Slot = 0, UserId = winner, Side = 2, Team = -1, Result = MatchResults.Win });
		match.Players.Add(new MatchPlayer { Slot = 1, UserId = loser, Side = 3, Team = -1, Result = MatchResults.Loss });
		db.Matches.Add(match);
		foreach ((string period, DateOnly start) in Database.Leaderboards.Periods(lobby.TimeCreated.ToUniversalTime()))
		{
			foreach (long user in new[] { winner, loser })
			{
				db.LeaderboardEntries.Add(new LeaderboardEntry { Game = ClientGames.Generals, Period = period, PeriodStart = start, UserId = user, Points = 1700, Wins = 30, Losses = 10 });
			}
		}
		await db.SaveChangesAsync();

		await using (AppDbContext failing = new PostgresAppDbContext(new DbContextOptionsBuilder<PostgresAppDbContext>()
			.UseNpgsql(db.Database.GetConnectionString())
			.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
			.AddInterceptors(new FailingStandingsRead()).Options))
		{
			await Assert.ThrowsAnyAsync<Exception>(() => Database.MatchHistory.FinalizeAndScheduleExternalPublication(failing, lobby));
		}
		Assert.All(await Standings(), entry => Assert.Equal((1700, 30, 10), (entry.Points, entry.Wins, entry.Losses)));

		// The same update with a working read counts the match, so the check above saw a real update
		await Database.MatchHistory.FinalizeAndScheduleExternalPublication(db, lobby);
		Assert.All(await Standings(), entry => Assert.Equal(entry.UserId == winner ? (true, 31, 10) : (false, 30, 11), (entry.Points > 1700, entry.Wins, entry.Losses)));

		async Task<List<LeaderboardEntry>> Standings()
		{
			List<LeaderboardEntry> entries = await db.LeaderboardEntries.AsNoTracking().ToListAsync();
			Assert.Equal(6, entries.Count);
			return entries;
		}
	}

	private sealed class FailingStandingsRead : DbCommandInterceptor
	{
		public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
		{
			if (command.CommandText.Contains("FROM leaderboard_entries"))
			{
				throw new InvalidOperationException("The standings read fails");
			}
			return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
		}
	}
}
