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

using Database;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	public sealed record MatchTimes(bool HasAi, DateTime StartedAt, DateTime? FinishedAt);

	// The stored matches and their players: the lists and pages read from them, and each write of a match from its start to its end
	public sealed class MatchRepository
	{
		// the log category of the match queries before they moved here
		private static readonly ILogger s_log = AppLog.For(typeof(Database.MatchHistory));

		// Name, map and host of each match, by match id
		public async Task<Dictionary<long, (string Name, string Map, long? Host)>> SummariesOf(AppDbContext db, List<long> matchIDs, CancellationToken cancellationToken = default) =>
			(await db.Matches.AsNoTracking().Where(m => matchIDs.Contains(m.Id))
				.Select(m => new { m.Id, m.Name, m.MapName, m.OwnerUserId }).ToListAsync(cancellationToken)).ToDictionary(m => m.Id, m => (m.Name, m.MapName, m.OwnerUserId));

		// null when the user did not play in the match
		public async Task<(int Slot, DateTime StartedAt, DateTime? FinishedAt)?> FindSeat(AppDbContext db, Int64 matchID, Int64 me)
		{
			var seat = await db.MatchPlayers.AsNoTracking()
				.Where(player => player.MatchId == matchID && player.UserId == me)
				.Join(db.Matches.AsNoTracking(), player => player.MatchId, match => match.Id, (player, match) => new { player.Slot, match.StartedAt, match.FinishedAt })
				.FirstOrDefaultAsync();
			if (seat == null)
			{
				return null;
			}
			DateTime? finishedAt = seat.FinishedAt == null ? null : DateTime.SpecifyKind(seat.FinishedAt.Value, DateTimeKind.Utc);
			return (seat.Slot, DateTime.SpecifyKind(seat.StartedAt, DateTimeKind.Utc), finishedAt);
		}

		// The accounts that play or played in the match
		public Task<List<long>> GetRoster(AppDbContext db, long matchID) =>
			db.MatchPlayers.AsNoTracking().Where(p => p.MatchId == matchID && p.UserId != null).Select(p => p.UserId!.Value).ToListAsync();

		public Task<int> FinishedSince(AppDbContext db, DateTime since, CancellationToken cancellationToken = default) =>
			db.Matches.AsNoTracking().CountAsync(m => m.FinishedAt != null && m.FinishedAt >= since, cancellationToken);

		public async Task<List<MatchHistory_Entry>> GetMatchesOfPlayer(AppDbContext db, long userID, long? beforeID, int take, CancellationToken cancellationToken = default)
		{
			MatchFeedKey? boundary = beforeID is long before ? new MatchFeedKey(default, before) : null;
			MatchFeedPage page = await GetMatchFeed(db, new MatchFeedQuery(new MatchFeedFilter { Players = [userID] }, MatchFeedSort.Id, true, take, boundary), cancellationToken);
			return page.Matches;
		}

		// shortcut: 50 index rows per requested row is a guess, tune it once real data shows how rare the filters are
		public const int FeedScanBudgetPerRow = 50;

		public async Task<MatchFeedPage> GetMatchFeed(AppDbContext db, MatchFeedQuery query, CancellationToken cancellationToken = default)
		{
			(IQueryable<MatchFeedRow> rows, List<Func<MatchFeedRow, bool>> residuals, int take) = BuildFeedQuery(db, query);
			List<MatchFeedRow> examined = await rows.ToListAsync(cancellationToken);
			List<MatchFeedRow> passing = examined.Where(row => residuals.All(residual => residual(row))).Take(query.PerPage + 1).ToList();

			bool more = passing.Count > query.PerPage;
			bool partial = !more && residuals.Count > 0 && examined.Count == take;
			List<MatchFeedRow> page = passing.Take(query.PerPage).ToList();

			// beyond continues in the direction of the read, behind turns back towards the boundary
			MatchFeedKey? beyond = more ? KeyOf(page[^1], query.Sort) : partial ? KeyOf(examined[^1], query.Sort) : null;
			MatchFeedKey? behind = query.Boundary == null ? null : page.Count > 0 ? KeyOf(page[0], query.Sort) : query.Boundary;
			if (query.Backward)
			{
				page.Reverse();
				(beyond, behind) = (behind, beyond);
			}

			List<long> ids = page.Select(row => row.Id).ToList();
			Dictionary<long, Match> matches = await db.Matches.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, cancellationToken);
			List<MatchHistory_Entry> entries = await ToEntries(db, ids.Select(id => matches[id]).ToList(), cancellationToken);
			return new MatchFeedPage(entries, beyond, behind, partial);
		}

		private static MatchFeedKey KeyOf(MatchFeedRow row, MatchFeedSort sort) =>
			new MatchFeedKey(sort == MatchFeedSort.Id ? default : row.FinishedAt!.Value, row.Id);

		// The rows in index order up to take, and the filters left to check on them: one equality filter leads the global feed,
		// the first player leads a player feed, and the rest is checked in memory so a rare combination never scans unbounded
		internal static (IQueryable<MatchFeedRow> Rows, List<Func<MatchFeedRow, bool>> Residuals, int Take) BuildFeedQuery(AppDbContext db, MatchFeedQuery query)
		{
			MatchFeedFilter filter = query.Filter;
			bool byId = query.Sort == MatchFeedSort.Id;
			IQueryable<MatchFeedRow> rows;
			string? lead = null;

			if (filter.Players.Count > 0)
			{
				long first = filter.Players[0];
				IQueryable<MatchPlayer> players = db.MatchPlayers.AsNoTracking().Where(p => p.UserId == first);
				if (!byId)
				{
					players = players.Where(p => p.FinishedAt != null);
				}
				int? side = filter.Side;
				string? result = filter.Result;
				if (side != null)
				{
					players = players.Where(p => p.Side == side);
				}
				if (result != null)
				{
					players = players.Where(p => p.Result == result);
				}
				// A user holding two slots keeps only the lowest matching slot, so the match comes once
				players = players.Where(p => !db.MatchPlayers.Any(o => o.MatchId == p.MatchId && o.UserId == first && o.Slot < p.Slot
					&& (side == null || o.Side == side) && (result == null || o.Result == result)));
				foreach (long other in filter.Players.Skip(1))
				{
					players = players.Where(p => db.MatchPlayers.Any(o => o.MatchId == p.MatchId && o.UserId == other));
				}
				rows = players.Join(db.Matches.AsNoTracking().Where(m => m.FinishedAt != null), p => p.MatchId, m => m.Id, (p, m) => new MatchFeedRow
				{
					Id = p.MatchId,
					FinishedAt = p.FinishedAt,
					StartedAt = m.StartedAt,
					MapName = m.MapName,
					LobbyType = m.LobbyType,
					TrackStats = m.TrackStats,
					TeamSize = m.TeamSize,
					Desynced = m.Desynced,
					Game = m.Game
				});
			}
			else
			{
				IQueryable<Match> matches = db.Matches.AsNoTracking().Where(m => m.FinishedAt != null);
				if (filter.Map is string map)
				{
					lead = nameof(filter.Map);
					matches = matches.Where(m => m.MapName == map);
				}
				else if (filter.TeamSize is short teamSize)
				{
					lead = nameof(filter.TeamSize);
					matches = matches.Where(m => m.TeamSize == teamSize);
				}
				else if (filter.Type is ELobbyType type)
				{
					lead = nameof(filter.Type);
					matches = matches.Where(m => m.LobbyType == type);
				}
				else if (filter.Desync == true)
				{
					lead = nameof(filter.Desync);
					matches = matches.Where(m => m.Desynced);
				}
				else if (filter.Game is string game)
				{
					lead = nameof(filter.Game);
					matches = matches.Where(m => m.Game == game);
				}
				else if (filter.Rated is bool rated)
				{
					lead = nameof(filter.Rated);
					matches = matches.Where(m => m.TrackStats == rated);
				}
				rows = matches.Select(m => new MatchFeedRow
				{
					Id = m.Id,
					FinishedAt = m.FinishedAt,
					StartedAt = m.StartedAt,
					MapName = m.MapName,
					LobbyType = m.LobbyType,
					TrackStats = m.TrackStats,
					TeamSize = m.TeamSize,
					Desynced = m.Desynced,
					Game = m.Game
				});
			}

			if (filter.FinishedAfter is DateTime after)
			{
				rows = rows.Where(r => r.FinishedAt >= after);
			}
			if (filter.FinishedBefore is DateTime before)
			{
				rows = rows.Where(r => r.FinishedAt < before);
			}

			bool descending = query.Descending != query.Backward;
			if (query.Boundary is MatchFeedKey key)
			{
				long id = key.Id;
				DateTime finished = key.FinishedAt;
				if (byId)
				{
					rows = descending ? rows.Where(r => r.Id < id) : rows.Where(r => r.Id > id);
				}
				else
				{
					rows = descending
						? rows.Where(r => r.FinishedAt < finished || (r.FinishedAt == finished && r.Id < id))
						: rows.Where(r => r.FinishedAt > finished || (r.FinishedAt == finished && r.Id > id));
				}
			}
			if (byId)
			{
				rows = descending ? rows.OrderByDescending(r => r.Id) : rows.OrderBy(r => r.Id);
			}
			else
			{
				rows = descending ? rows.OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id) : rows.OrderBy(r => r.FinishedAt).ThenBy(r => r.Id);
			}

			List<Func<MatchFeedRow, bool>> residuals = new();
			// the map always checks again as exact ordinal text, whatever collation the database compares it with
			if (filter.Map is string residualMap)
			{
				residuals.Add(r => String.Equals(r.MapName, residualMap, StringComparison.Ordinal));
			}
			if (filter.TeamSize is short residualTeamSize && lead != nameof(filter.TeamSize))
			{
				residuals.Add(r => r.TeamSize == residualTeamSize);
			}
			if (filter.Type is ELobbyType residualType && lead != nameof(filter.Type))
			{
				residuals.Add(r => r.LobbyType == residualType);
			}
			if (filter.Desync is bool desync && lead != nameof(filter.Desync))
			{
				residuals.Add(r => r.Desynced == desync);
			}
			if (filter.Game is string residualGame && lead != nameof(filter.Game))
			{
				residuals.Add(r => r.Game == residualGame);
			}
			if (filter.Rated is bool residualRated && lead != nameof(filter.Rated))
			{
				residuals.Add(r => r.TrackStats == residualRated);
			}
			if (filter.DurationMin is int minimum)
			{
				residuals.Add(r => DurationOf(r) >= minimum);
			}
			if (filter.DurationMax is int maximum)
			{
				residuals.Add(r => DurationOf(r) <= maximum);
			}

			int take = residuals.Count == 0 ? query.PerPage + 1 : query.PerPage * FeedScanBudgetPerRow;
			return (rows.Take(take), residuals, take);
		}

		// The same whole seconds as the staff match list shows
		private static long DurationOf(MatchFeedRow row) => (long)(row.FinishedAt!.Value - row.StartedAt).TotalSeconds;

		public async Task<MatchHistory_Entry?> LoadMatchHistoryEntryAsync(
			AppDbContext db,
			long matchId,
			CancellationToken cancellationToken = default)
		{
			Match? match = await db.Matches.AsNoTracking().FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);
			if (match == null)
				return null;

			List<MatchPlayer> players = await db.MatchPlayers.AsNoTracking()
				.Where(p => p.MatchId == matchId)
				.ToListAsync(cancellationToken);

			return ToEntry(match, players);
		}

		public async Task<MatchAnticheatState> LoadAnticheatStateAsync(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			bool? requireAnticheat = await db.Matches.AsNoTracking().Where(m => m.Id == matchId).Select(m => m.RequireAnticheat).FirstOrDefaultAsync(cancellationToken);
			List<MatchSlotBuild> slots = await db.MatchPlayers.AsNoTracking()
				.Where(p => p.MatchId == matchId)
				.Select(p => new MatchSlotBuild(p.Slot, p.UserId, p.ClientId, p.ExeCrc, p.AnticheatId))
				.ToListAsync(cancellationToken);
			return new MatchAnticheatState(requireAnticheat, slots);
		}

		public async Task<MatchTimes?> GetTimes(AppDbContext db, long matchId, CancellationToken cancellationToken = default) =>
			await db.Matches.AsNoTracking().Where(m => m.Id == matchId).Select(m => new MatchTimes(m.HasAi, m.StartedAt, m.FinishedAt)).FirstOrDefaultAsync(cancellationToken);

		public Task<string?> GetRosterType(AppDbContext db, long matchId, CancellationToken cancellationToken = default) =>
			db.Matches.Where(m => m.Id == matchId).Select(m => (string?)m.RosterType).FirstOrDefaultAsync(cancellationToken);

		public async Task<Dictionary<int, MatchdataMemberModel>> LoadMembersBySlot(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			var players = await db.MatchPlayers.AsNoTracking()
				.Where(p => p.MatchId == matchId)
				.ToListAsync(cancellationToken);

			return players.ToDictionary(p => (int)p.Slot, MatchHistory.ToMemberModel);
		}

		private static MatchHistory_Entry ToEntry(Match match, IEnumerable<MatchPlayer> players)
		{
			var entry = new MatchHistory_Entry(
				match.Id,
				match.OwnerUserId ?? -1,
				match.Name,
				match.FinishedAt != null,
				match.StartedAt.ToString("O"),
				(match.FinishedAt ?? match.StartedAt).ToString("O"),
				match.MapName,
				match.MapPath ?? string.Empty,
				match.RosterType,
				match.LobbyType,
				match.IsOfficialMap,
				match.VanillaTeams,
				match.StartingCash,
				match.LimitSuperweapons,
				match.TrackStats,
				match.AllowObservers,
				match.MaxCamHeight,
				match.ExeCrc,
				match.IniCrc
			)
			{
				game = match.Game
			};

			foreach (MatchPlayer player in players.OrderBy(p => p.Slot))
			{
				entry.members.Add(MatchHistory.ToMemberModel(player));
			}

			return entry;
		}

		private async Task<List<MatchHistory_Entry>> ToEntries(AppDbContext db, List<Match> matches, CancellationToken cancellationToken = default)
		{
			List<MatchHistory_Entry> entries = new();

			if (matches.Count == 0)
				return entries;

			List<long> ids = matches.Select(m => m.Id).ToList();
			var players = (await db.MatchPlayers.AsNoTracking()
				.Where(p => ids.Contains(p.MatchId))
				.ToListAsync(cancellationToken))
				.ToLookup(p => p.MatchId);

			foreach (Match match in matches)
			{
				entries.Add(ToEntry(match, players[match.Id]));
			}

			return entries;
		}

		// The id comes from the match id generator (MatchIds.cs), 0 means no match history was written
		public async Task<ulong> CreatePlaceholderMatchHistory(
			AppDbContext db,
			GenOnlineService.Lobby lobby,
			MatchIdGenerator matchIds)
		{
			if (lobby == null)
				return 0;

			try
			{
				DateTime now = DateTime.UtcNow;
				var match = new Match
				{
					Id = await matchIds.NextAsync(),
					StartedAt = now,
					OwnerUserId = lobby.Owner > 0 ? lobby.Owner : null,
					Name = TextSanitizer.Clean(lobby.Name, Match.NameMaxLength),
					MapName = TextSanitizer.Clean(lobby.MapName, Match.MapNameMaxLength),
					MapPath = TextSanitizer.Clean(lobby.MapPath, Match.MapPathMaxLength),
					IsOfficialMap = lobby.IsMapOfficial,
					LobbyType = lobby.LobbyType,
					VanillaTeams = lobby.IsVanillaTeamsOnly,
					StartingCash = lobby.StartingCash,
					LimitSuperweapons = lobby.IsLimitSuperweapons,
					TrackStats = lobby.IsTrackingStats,
					AllowObservers = lobby.AllowObservers,
					MaxCamHeight = lobby.MaximumCameraHeight,
					Game = MatchHistory.StoredGameOf(lobby.Game),
					ExeCrc = lobby.ExeCRC,
					IniCrc = lobby.IniCRC,
					HasAi = lobby.IsBotOpponent || lobby.Members.Any(m => MatchHistory.IsAi(m.SlotState)),
					RequireAnticheat = lobby.AnticheatID == EKnownAnticheatID.EASY_ANTICHEAT
				};

				Dictionary<int, int> playersPerTeam = new();

				List<long> userIDs = lobby.Members.Where(m => m.UserID > 0).Select(m => m.UserID).ToList();
				await using var transaction = await db.Database.BeginTransactionAsync();
				HashSet<long> erased = await LockAccounts(db, userIDs);

				// an event the retention already purged would fail the whole insert
				Dictionary<long, long> startedEvents = new();
				foreach (var member in lobby.Members.Where(m => m.UserID > 0 && !erased.Contains(m.UserID)))
				{
					if (lobby.Sessions.GetSessionFromUser(member.UserID, EUserSessionType.GameClient)?.SessionEventID is long eventID)
					{
						startedEvents[member.UserID] = eventID;
					}
				}
				List<long> eventIDs = startedEvents.Values.ToList();
				HashSet<long> existingEvents = (await db.SessionEvents.AsNoTracking().Where(e => eventIDs.Contains(e.ID)).Select(e => e.ID).ToListAsync()).ToHashSet();

				// The stored registration is read so a lobby on any service copy records what each player registered
				Dictionary<long, GameSessionRow> registrations = await db.GameSessions.AsNoTracking()
					.Where(r => userIDs.Contains(r.UserID) && r.SessionType == (int)EUserSessionType.GameClient)
					.ToDictionaryAsync(r => r.UserID);

				foreach (var member in lobby.Members)
				{
					if (member.SlotState == EPlayerType.SLOT_OPEN ||
						member.SlotState == EPlayerType.SLOT_CLOSED)
						continue;

					GameSessionRow? registration = member.UserID > 0 ? registrations.GetValueOrDefault(member.UserID) : null;
					var details = new MatchPlayerDetails
					{
						display_name = MatchHistory.IsAi(member.SlotState) ? MatchHistory.AiName(member.SlotState) : erased.Contains(member.UserID) ? String.Empty : member.DisplayName,
						slot_state = member.SlotState,
						startpos = member.StartingPosition
					};

					match.Players.Add(new MatchPlayer
					{
						Slot = (short)member.SlotIndex,
						UserId = member.UserID > 0 ? member.UserID : null,
						Team = (short)member.Team,
						Side = member.Side,
						Color = member.Color,
						Details = MatchHistory.WriteDetails(details),
						SessionEventId = startedEvents.TryGetValue(member.UserID, out long started) && existingEvents.Contains(started) ? started : null,
						ClientId = registration?.ClientID,
						ExeCrc = registration?.ExeCrc is long exeCrc ? (uint)exeCrc : null,
						AnticheatId = registration?.AnticheatID
					});

					// Observers still have PLAYERTEMPLATE_RANDOM (-2) at match start and are not active players
					if (member.Side != -2)
					{
						playersPerTeam[member.Team] = playersPerTeam.GetValueOrDefault(member.Team, 0) + 1;
					}
				}

				match.RosterType = ComputeRosterType(playersPerTeam);

				db.Matches.Add(match);
				await db.SaveChangesAsync();
				await transaction.CommitAsync();

				ulong id = (ulong)match.Id;
				await lobby.SetMatchID(id);

				return id;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "CreatePlaceholderMatchHistory failed");
				return 0;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		private static string ComputeRosterType(Dictionary<int, int> playersPerTeam)
		{
			int noTeamCount = playersPerTeam.GetValueOrDefault(-1, 0);

			var groups = playersPerTeam
				.Where(kv => kv.Key != -1)
				.Select(kv => kv.Value)
				.Concat(Enumerable.Repeat(1, noTeamCount))
				.OrderBy(c => c)
				.ToList();

			int activePlayers = groups.Sum();

			if (activePlayers == 0 || groups.Count == 1)
			{
				return "Unknown";
			}

			if (activePlayers > 2 && groups.All(c => c == 1))
			{
				return $"{activePlayers} Player FFA";
			}

			return string.Join("v", groups);
		}

		private static readonly TimeSpan s_accountLockWait = TimeSpan.FromSeconds(2);

		// The players a new match stores without name and session: erased, or their account still locked after the wait, maybe by an
		// erasure. An erasure changes the account row before it blanks the names in the matches, so while these locks are held it
		// waits and then finds the new match. A locked row is skipped and tried again, never waited for, so a match start cannot deadlock.
		private async Task<HashSet<long>> LockAccounts(AppDbContext db, List<long> userIDs)
		{
			HashSet<long> unlocked = (await db.Users.AsNoTracking().Where(u => userIDs.Contains(u.ID)).Select(u => u.ID).ToListAsync()).ToHashSet();
			long started = Environment.TickCount64;
			while (true)
			{
				unlocked.ExceptWith(await db.Database.SqlQuery<long>($"SELECT id AS \"Value\" FROM users WHERE id = ANY ({unlocked.ToArray()}) FOR SHARE SKIP LOCKED").ToListAsync());
				if (unlocked.Count == 0 || Environment.TickCount64 - started >= s_accountLockWait.TotalMilliseconds)
				{
					break;
				}
				await Task.Delay(50);
			}
			if (unlocked.Count > 0)
			{
				s_log.LogWarning("{Count} accounts stayed locked at a match start, their players are stored without a name", unlocked.Count);
			}
			unlocked.UnionWith(await db.ErasedAccounts.AsNoTracking().Where(e => userIDs.Contains(e.UserID)).Select(e => e.UserID).ToListAsync());
			return unlocked;
		}

		// Details is saved as a whole, so every writer reads it through here inside a transaction: the row stays locked until the
		// commit and no other writer's change (a report, a file, an erased name) is overwritten
		internal static async Task<MatchPlayer?> LockPlayerRow(AppDbContext db, long matchId, int slotIndex, CancellationToken cancellationToken = default)
		{
			return (await db.MatchPlayers.FromSql($"SELECT * FROM match_players WHERE match_id = {matchId} AND slot = {(short)slotIndex} FOR UPDATE")
				.AsTracking().ToListAsync(cancellationToken)).SingleOrDefault();
		}

		// True when the stored outcome of the player changed
		public async Task<bool> CommitPlayerOutcome(
			AppDbContext db,
			int slotIndex,
			ulong matchId,
			int side,
			int buildingsBuilt,
			int buildingsKilled,
			int buildingsLost,
			int unitsBuilt,
			int unitsKilled,
			int unitsLost,
			int totalMoney,
			bool won,
			bool desynced,
			uint duration)
		{
			if (slotIndex < 0 || slotIndex >= MatchHistory.SlotCount)
				return false;

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync();
				MatchPlayer? player = await LockPlayerRow(db, (long)matchId, slotIndex);
				if (player == null)
					return false;

				MatchPlayerDetails details = MatchHistory.ReadDetails(player.Details);
				bool changed = MatchHistory.OutcomeChanged(details, player.Result, won, desynced, duration);
				details.buildings_built = buildingsBuilt;
				details.buildings_killed = buildingsKilled;
				details.buildings_lost = buildingsLost;
				details.units_built = unitsBuilt;
				details.units_killed = unitsKilled;
				details.units_lost = unitsLost;
				details.total_money = totalMoney;
				details.desynced = desynced;
				details.duration = duration;

				player.Side = side;
				player.Result = won ? MatchResults.Win : MatchResults.Loss;
				player.Details = MatchHistory.WriteDetails(details);

				await db.SaveChangesAsync();
				// before the match row is touched: FinishMatch locks the match first and its players second
				await transaction.CommitAsync();

				if (desynced)
				{
					await db.Matches.Where(m => m.Id == (long)matchId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Desynced, true));
				}

				return changed;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "CommitPlayerOutcome failed");
				return false;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public async Task UpdateMatchHistorySetWinFlag(
			AppDbContext db,
			ulong matchId,
			int slotIndex,
			bool won,
			CancellationToken cancellationToken = default)
		{
			if (matchId == 0 || slotIndex < 0 || slotIndex >= MatchHistory.SlotCount)
				return;

			try
			{
				string result = won ? MatchResults.Win : MatchResults.Loss;

				int updated = await db.MatchPlayers
					.Where(p => p.MatchId == (long)matchId && p.Slot == (short)slotIndex)
					.ExecuteUpdateAsync(s => s.SetProperty(p => p.Result, result), cancellationToken);

				if (updated != 1)
					throw new InvalidOperationException($"Match {matchId} slot {slotIndex} disappeared while its winner was being finalized.");
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "UpdateMatchHistorySetWinFlag failed");
				throw;
			}
		}

		// True when this call finished the match
		public async Task<bool> FinishMatch(
			AppDbContext db,
			long matchID,
			CancellationToken cancellationToken)
		{
			if (matchID == 0)
				return false;

			// Whole microseconds, the precision PostgreSQL stores, so a page cursor equals the stored value
			DateTime now = DateTime.UtcNow;
			now = now.AddTicks(-(now.Ticks % 10));

			List<MatchPlayer> players = await db.MatchPlayers.AsNoTracking().Where(p => p.MatchId == matchID).ToListAsync(cancellationToken);
			short? teamSize = MatchHistory.TeamSizeOf(players);
			bool desynced = players.Any(p => MatchHistory.ReadDetails(p.Details).desynced);

			int finished = await db.Matches
				.Where(m => m.Id == matchID && m.FinishedAt == null)
				.ExecuteUpdateAsync(s => s
					.SetProperty(m => m.FinishedAt, now)
					.SetProperty(m => m.TeamSize, teamSize)
					.SetProperty(m => m.Desynced, m => m.Desynced || desynced), cancellationToken);
			if (finished == 1)
			{
				await db.MatchPlayers
					.Where(p => p.MatchId == matchID)
					.ExecuteUpdateAsync(s => s.SetProperty(p => p.FinishedAt, now), cancellationToken);
			}

			bool matchExists = await db.Matches
				.AnyAsync(m => m.Id == matchID && m.FinishedAt != null, cancellationToken);

			if (!matchExists)
				throw new InvalidOperationException($"Finished match {matchID} was not found.");
			return finished == 1;
		}

		// Blanks the display name the player's match rows keep, the number of rows changed
		// One statement on the stored value: it waits for a match writer that holds the row and keeps what that writer saved
		public Task<int> RemoveNameOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken) =>
			db.Database.ExecuteSqlAsync($$"""
				UPDATE match_players SET details = jsonb_set(details, '{display_name}', '""')
				WHERE user_id = {{userID}} AND jsonb_typeof(details) = 'object'
				""", cancellationToken);
	}
}
