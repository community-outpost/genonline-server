/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GenOnlineService
{
	// Turns the reports of a match into its one result
	public sealed class MatchResultService(MatchRepository matches, MatchPublicationRepository publications, PlayerStatsRepository stats, RatingRepository ratings, LeaderboardRepository standings)
	{
		// the log category of the match queries before they moved here
		private static readonly ILogger s_log = AppLog.For(typeof(Database.MatchHistory));

		// The saved reports alone name the winner, so the match need not wait for the last player to leave
		public async Task<bool> IsDecidedByReports(AppDbContext db, long matchId, CancellationToken cancellationToken = default) =>
			MatchOutcomes.IsDecidedByReports(await matches.LoadMembersBySlot(db, matchId, cancellationToken));

		// Finishes the match, decides its winner, adds the statistics, rates it and queues it for the external leaderboard, all or nothing.
		// Only the call that finds the match unfinished counts it, on any service copy.
		// Returns the rating of each player before and after the match, empty when this call did not rate it
		public async Task<List<(long UserId, int Before, int After)>> FinishAsync(
			AppDbContext db,
			Lobby lobby,
			CancellationToken cancellationToken = default)
		{
			if (lobby.MatchID == 0)
				return [];

			var match = await matches.GetTimes(db, (long)lobby.MatchID, cancellationToken);
			bool hasAi = match?.HasAi ?? false;
			bool external = MatchOutcomes.PublishesExternally(lobby.Game, hasAi);
			List<(long UserId, int Before, int After)> changes = [];
			if (match != null && MatchOutcomes.NeverStarted(await matches.LoadMembersBySlot(db, (long)lobby.MatchID, cancellationToken), (match.FinishedAt ?? DateTime.UtcNow) - match.StartedAt))
			{
				await matches.FinishMatch(db, (long)lobby.MatchID, cancellationToken);
				s_log.LogInformation("Match {MatchId} lobby {LobbyId}: the game never ran, so the match has no result and is neither rated nor published",
					lobby.MatchID, lobby.LobbyID);
				return [];
			}
			// Read committed: under a snapshot the database refuses an upsert of a stats row another finishing match committed after it
			await using (var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken))
			{
				bool finishedNow = await matches.FinishMatch(db, (long)lobby.MatchID, cancellationToken);
				await DetermineLobbyWinnerIfNotPresent(db, lobby, cancellationToken);
				// Only the call that finishes the match counts it, and a rolled back finish counts again on the retry
				if (finishedNow)
				{
					await stats.AddMatchStats(db, (long)lobby.MatchID, cancellationToken);
				}
				if (external)
				{
					await publications.ScheduleExternalPublication(db, lobby.MatchID, cancellationToken);
				}
				// Only the call that finished the match rates it, so a repeated call never counts it twice
				if (MatchOutcomes.RatesLocally(lobby.Game, hasAi) && finishedNow)
				{
					changes = await RateMatch(db, transaction, lobby, cancellationToken);
				}

				await transaction.CommitAsync(cancellationToken);
			}
			return changes;
		}

		internal async Task DetermineLobbyWinnerIfNotPresent(
			AppDbContext db,
			Lobby lobby,
			CancellationToken cancellationToken = default)
		{
			if (lobby == null || lobby.MatchID == 0)
				return;

			try
			{
				Dictionary<int, MatchdataMemberModel> members = await matches.LoadMembersBySlot(db, (long)lobby.MatchID, cancellationToken);
				if (members.Count == 0)
					return;

				// A confirmed desync is a No Result: every non-observer loses, which the external leaderboard reads as such
				if (MatchOutcomes.IsConfirmedDesync(members))
				{
					foreach (var kv in members)
					{
						if (kv.Value.side == Constants.OBSERVER_SIDE_VALUE)
							continue;

						await matches.UpdateMatchHistorySetWinFlag(db, lobby.MatchID, kv.Key, false, cancellationToken);
					}
					return;
				}

				foreach (var kv in members.Where(m => m.Value.desynced && m.Value.side != Constants.OBSERVER_SIDE_VALUE))
					s_log.LogWarning("Match {MatchId}: unconfirmed desync report from slot={Slot} user={UserId}, deciding the winner normally",
						lobby.MatchID, kv.Key, kv.Value.user_id);

				(int? conclusiveWinningTeam, int conclusiveWinningSlot) = MatchOutcomes.ConclusiveWinner(members);

				// 6. If conclusively determined, propagate the win to the team 
				//    and explicitly award a loss to everyone else.
				if (conclusiveWinningTeam != null || conclusiveWinningSlot != -1)
				{
					foreach (var kv in members)
					{
						bool isWinner = conclusiveWinningTeam != null
							? kv.Value.team == conclusiveWinningTeam.Value
							: kv.Key == conclusiveWinningSlot;

						await matches.UpdateMatchHistorySetWinFlag(db, lobby.MatchID, kv.Key, isWinner, cancellationToken);
					}

					return;
				}

				// Against AI, who left last says nothing: see WinnersAgainstAi
				if (MatchOutcomes.WinnersAgainstAi(members, lobby.ReportedOutcomes) is IReadOnlySet<int> aiWinners)
				{
					s_log.LogInformation("Match {MatchId} lobby {LobbyId}: no human reported a win in a match with AI, winning slots=[{WinningSlots}]",
						lobby.MatchID, lobby.LobbyID, String.Join(",", aiWinners.Order()));
					foreach (var kv in members)
					{
						if (kv.Value.side == Constants.OBSERVER_SIDE_VALUE)
							continue;

						await matches.UpdateMatchHistorySetWinFlag(db, lobby.MatchID, kv.Key, aiWinners.Contains(kv.Key), cancellationToken);
					}
					return;
				}

				s_log.LogInformation("Match {MatchId} lobby {LobbyId}: no winner in DB, falling back to abandon timestamps. IngameAbandon={IngameAbandonCount} MemberLeft={MemberLeftCount}",
					lobby.MatchID, lobby.LobbyID, lobby.TimePlayerAbandonedIngame.Count, lobby.TimeMemberLeft.Count);
				foreach (var _kv in lobby.TimePlayerAbandonedIngame)
					s_log.LogDebug("Match {MatchId}: IngameAbandon user={UserId} at={AbandonTime}", lobby.MatchID, _kv.Key, _kv.Value);
				foreach (var _kv in lobby.TimeMemberLeft)
					s_log.LogDebug("Match {MatchId}: MemberLeft user={UserId} at={LeftTime}", lobby.MatchID, _kv.Key, _kv.Value);

				// In a 1v1, anyone who reported a loss is dropped - see BuildFallbackCandidates
				string strRosterType = await matches.GetRosterType(db, (long)lobby.MatchID, cancellationToken) ?? String.Empty;

				List<int> lstCandidateSlots = MatchOutcomes.BuildFallbackCandidates(members, strRosterType, lobby.ReportedOutcomes);
				s_log.LogInformation("Match {MatchId}: rosterType={RosterType} reported={ReportedOutcomeCount} candidates=[{CandidateSlots}]",
					lobby.MatchID, strRosterType, lobby.ReportedOutcomes.Count, String.Join(",", lstCandidateSlots));

				DateTime latestLeave = DateTime.MinValue;
				MatchdataMemberModel? lastPlayerNullable = null;
				int lastSlot = -1;

				foreach (var kv in members)
				{
					var model = kv.Value;

					// Observers, AI/placeholder slots and players who conceded can never be "last to leave = winner"
					if (!lstCandidateSlots.Contains(kv.Key))
						continue;

					DateTime abandonTime = DateTime.MinValue;
					string abandonSource = "none";

					// Use the in-game abandon timestamp if available (most accurate).
					if (lobby.TimePlayerAbandonedIngame.TryGetValue(model.user_id, out DateTime ingameAbandon))
					{
						abandonTime = ingameAbandon;
						abandonSource = "IngameAbandon";
					}
					else if (lobby.TimeMemberLeft.TryGetValue(model.user_id, out DateTime leftAt) && leftAt > DateTime.UnixEpoch)
					{
						// Fall back to lobby-removal time only if we have no in-game abandon record.
						abandonTime = leftAt;
						abandonSource = "MemberLeft";
					}

					s_log.LogDebug("Match {MatchId}: slot={Slot} user={UserId} side={Side} team={Team} time={AbandonTime} src={AbandonSource}",
						lobby.MatchID, kv.Key, model.user_id, model.side, model.team, abandonTime, abandonSource);
					if (abandonTime > latestLeave)
					{
						latestLeave = abandonTime;
						lastPlayerNullable = model;
						lastSlot = kv.Key;
					}
				}

				// A cleanly exited player can have no timestamp; if conceding left exactly one candidate they win regardless
				if (lastPlayerNullable == null && lstCandidateSlots.Count == 1)
				{
					lastSlot = lstCandidateSlots[0];
					lastPlayerNullable = members[lastSlot];
					s_log.LogInformation("Match {MatchId}: sole remaining candidate slot={Slot} user={UserId} has no abandon timestamp, awarding anyway",
						lobby.MatchID, lastSlot, lastPlayerNullable.Value.user_id);
				}

				if (lastPlayerNullable == null)
				{
					s_log.LogWarning("Match {MatchId}: no valid abandon timestamps found, fully inconclusive, clearing won flags", lobby.MatchID);
					foreach (var kv in members)
					{
						if (kv.Value.side == Constants.OBSERVER_SIDE_VALUE)
							continue;

						await matches.UpdateMatchHistorySetWinFlag(db, lobby.MatchID, kv.Key, false, cancellationToken);
					}
					return;
				}

				MatchdataMemberModel lastPlayer = lastPlayerNullable.Value;
				int winningTeam = lastPlayer.team;
				s_log.LogInformation("Match {MatchId}: winner selected, user={UserId} slot={Slot} team={Team} at={LeaveTime}",
					lobby.MatchID, lastPlayer.user_id, lastSlot, winningTeam, latestLeave);

				foreach (var kv in members)
				{
					var model = kv.Value;
					if (model.side == Constants.OBSERVER_SIDE_VALUE)
						continue;

					bool isWinner = model.user_id == lastPlayer.user_id ||
						(winningTeam != -1 && model.team == winningTeam);

					s_log.LogDebug("Match {MatchId}: marking slot={Slot} user={UserId} as {Result}",
						lobby.MatchID, kv.Key, model.user_id, isWinner ? "WINNER" : "loser");
					await matches.UpdateMatchHistorySetWinFlag(db, lobby.MatchID, kv.Key, isWinner, cancellationToken);
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "DetermineLobbyWinnerIfNotPresent failed");
				throw;
			}
		}

		// The lobby cleanup repeats a failed finish every five seconds, so this gives the ratings about a minute
		internal const int MaxRatingAttempts = 12;

		// A failure rolls the finish back with the ratings, so the next attempt rates the match. The last attempt finishes the match unrated.
		private async Task<List<(long UserId, int Before, int After)>> RateMatch(AppDbContext db, IDbContextTransaction transaction, Lobby lobby, CancellationToken cancellationToken)
		{
			const string unrated = "unrated";
			await transaction.CreateSavepointAsync(unrated, cancellationToken);
			try
			{
				var changes = await UpdateLeaderboardAndElo(db, lobby);
				lobby.FailedRatings = 0;
				return changes;
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				if (++lobby.FailedRatings < MaxRatingAttempts)
					throw;

				s_log.LogError(ex, "Match {MatchId}: rating failed {Attempts} times, so the match finishes without a rating", lobby.MatchID, lobby.FailedRatings);
				await transaction.RollbackToSavepointAsync(unrated, cancellationToken);
				db.ChangeTracker.Clear();
				lobby.FailedRatings = 0;
				return [];
			}
		}

		private async Task<List<(long UserId, int Before, int After)>> UpdateLeaderboardAndElo(AppDbContext db, Lobby lobby)
		{
			if (lobby.LobbyType != ELobbyType.QuickMatch)
				return [];

			var members = (await matches.LoadMembersBySlot(db, (long)lobby.MatchID)).Values
				.Where(m => m.side != Constants.OBSERVER_SIDE_VALUE && m.user_id > 0)
				.ToList();

			if (members.Count == 0)
				return [];

			string game = ClientGames.RatedOf(lobby.Game);
			// Only a 1v1 match changes ratings and leaderboards
			if (!Elo.IsOneVsOne(members))
				return [];

			// The day, month and year standings are not read from the external leaderboard, so they are always kept here
			List<(long UserId, int Before, int After)> changes = ExternalLeaderboardsClient.Rates(game) ? [] : await UpdateCurrentEloAsync(db, game, members);
			await UpdatePeriodEloAndLeaderboardsAsync(db, game, members, lobby.TimeCreated.ToUniversalTime());
			return changes;
		}

		// The rating of each player before and after the match
		private async Task<List<(long UserId, int Before, int After)>> UpdateCurrentEloAsync(AppDbContext db, string game, List<MatchdataMemberModel> members)
		{
			var userIds = members.Select(m => (long)m.user_id).ToList();
			var dictElo = await ratings.GetBulkELOData(db, userIds, game);
			var before = dictElo.ToDictionary(pair => pair.Key, pair => pair.Value.Rating);

			// --- ELO pairwise loop (ref-safe) ---
			foreach (var a in members)
			{
				foreach (var b in members)
				{
					if (a.user_id == b.user_id)
						continue;

					if (b.team == a.team && a.team != -1)
						continue;

					if (a.user_id >= b.user_id)
						continue;

					EloData A = dictElo[a.user_id];
					EloData B = dictElo[b.user_id];
					Elo.ApplyResult(A, B, a.won, b.won);
				}
			}

			// --- Increment matches (still ref-safe) ---
			foreach (var m in members)
			{
				dictElo[m.user_id].NumMatches++;
			}

			// The session stats hold the Zero Hour rating of the external leaderboard, so a local rating leaves them alone
			foreach (var pair in dictElo)
			{
				await ratings.Save(db, pair.Key, game, pair.Value);
			}
			return dictElo.Select(pair => (pair.Key, before[pair.Key], pair.Value.Rating)).ToList();
		}

		private async Task UpdatePeriodEloAndLeaderboardsAsync(AppDbContext db, string game, List<MatchdataMemberModel> members, DateTime matchTimeUtc)
		{
			var userIds = members.Select(m => (long)m.user_id).ToList();
			var bulk = await standings.GetBulkLeaderboardData(db, game, userIds, matchTimeUtc);

			var daily = new Dictionary<long, EloData>();
			var monthly = new Dictionary<long, EloData>();
			var yearly = new Dictionary<long, EloData>();

			// Initialize from DB
			foreach (var m in members)
			{
				var lb = bulk[m.user_id];
				daily[m.user_id] = new EloData(lb.daily, lb.daily_matches);
				monthly[m.user_id] = new EloData(lb.monthly, lb.monthly_matches);
				yearly[m.user_id] = new EloData(lb.yearly, lb.yearly_matches);
			}

			// --- Pairwise ELO (ref-safe) ---
			foreach (var a in members)
			{
				foreach (var b in members)
				{
					if (a.user_id == b.user_id)
						continue;

					if (b.team == a.team && a.team != -1)
						continue;

					if (a.user_id >= b.user_id)
						continue;

					foreach (var period in new[] { daily, monthly, yearly })
					{
						EloData A = period[a.user_id];
						EloData B = period[b.user_id];
						Elo.ApplyResult(A, B, a.won, b.won);
					}
				}
			}

			DateOnly day = LeaderboardPeriods.DayStart(matchTimeUtc);
			DateOnly month = LeaderboardPeriods.MonthStart(matchTimeUtc);
			DateOnly year = LeaderboardPeriods.YearStart(matchTimeUtc);

			foreach (var m in members)
			{
				long userId = m.user_id;
				int wins = m.won ? 1 : 0;
				int losses = m.won ? 0 : 1;

				foreach (var (period, start, points) in new[]
				{
					(LeaderboardPeriods.Day, day, daily[userId].Rating),
					(LeaderboardPeriods.Month, month, monthly[userId].Rating),
					(LeaderboardPeriods.Year, year, yearly[userId].Rating)
				})
				{
					await standings.AddResult(db, game, userId, period, start, points, wins, losses);
				}
			}
		}
	}
}
