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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text.Json;

public class PlayerStat
{
	public long UserId { get; set; }
	public string Stats { get; set; } = "{}";
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerStatConfiguration : IEntityTypeConfiguration<PlayerStat>
{
	public void Configure(EntityTypeBuilder<PlayerStat> builder)
	{
		builder.ToTable("player_stats");

		builder.HasKey(x => x.UserId);

		builder.Property(x => x.UserId)
			.HasColumnName("user_id")
			.ValueGeneratedNever();

		builder.Property(x => x.Stats)
			.HasColumnName("stats")
			.IsRequired();

		builder.Property(x => x.UpdatedAt)
			.HasColumnName("updated_at");
	}
}


namespace Database
{
	public static class UserStats
	{
		private static readonly ILogger s_log = AppLog.For(typeof(UserStats));

		// The rating and stats of one player in one game; the external leaderboard is asked for the rating first when it rates the game
		public static async Task<PlayerStats> GetPlayerStats(AppDbContext db, long userId, string game)
		{
			EloData elo;
			try
			{
				elo = await Database.Users.GetELOData(db, userId, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStats failed");
				return new PlayerStats(userId, EloConfig.BaseRating, 0, EloConfig.BaseRating);
			}

			PlayerStats ps = new PlayerStats(userId, elo.Rating, elo.NumMatches, elo.MonthlyRating);
			try
			{
				await FillStats(db, new Dictionary<long, PlayerStats> { [userId] = ps }, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStats failed");
			}

			return ps;
		}

		// A session carries the Zero Hour rating, so the sign-in of another game's client only refreshes the stored rating of that game
		public static async Task<PlayerStats> LoadForSession(AppDbContext db, long userId, string? clientGame)
		{
			if (clientGame is not (null or ClientGames.ZeroHour) && ExternalLeaderboardsClient.Rates(clientGame))
			{
				await Database.Users.GetELOData(db, userId, clientGame);
			}
			return await GetPlayerStats(db, userId, ClientGames.ZeroHour);
		}

		private static async Task FillStats(AppDbContext db, Dictionary<long, PlayerStats> byUser, string game)
		{
			List<long> ids = byUser.Keys.ToList();
			List<PlayerGeneralStat> generals = await db.PlayerGeneralStats.AsNoTracking().Where(s => s.Game == game && ids.Contains(s.UserId)).ToListAsync();
			Dictionary<long, PlayerGameStat> games = await db.PlayerGameStats.AsNoTracking().Where(s => s.Game == game && ids.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId);
			foreach (var (userId, stats) in byUser)
			{
				PlayerStatColumns.Apply(stats, generals.Where(s => s.UserId == userId), games.GetValueOrDefault(userId));
			}
		}

		// Stored stats of the visible users among userIds in one game; ratings come from player_ratings, not the external API
		public static async Task<Dictionary<long, PlayerStats>> GetPlayerStatsBulk(AppDbContext db, List<long> userIds, string game)
		{
			var results = new Dictionary<long, PlayerStats>();
			if (userIds.Count == 0)
				return results;

			List<long> known = await PublicPlayers.Visible(db)
				.Where(u => userIds.Contains(u.ID))
				.Select(u => u.ID)
				.ToListAsync();
			if (known.Count == 0)
				return results;

			Dictionary<long, EloData> ratings = await PlayerRatings.GetBulk(db, known, game);
			foreach (long userId in known)
			{
				EloData elo = ratings.TryGetValue(userId, out EloData? stored) ? stored : new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
				results[userId] = new PlayerStats(userId, elo.Rating, elo.NumMatches, elo.MonthlyRating);
			}

			try
			{
				await FillStats(db, results, game);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPlayerStatsBulk could not read the stats");
			}

			return results;
		}

		// The side of a match player is the player template index that keys every per general block, as in the retail score screen
		private const int FirstPlayableSide = 2;

		// Observers keep -2 until they report and then report the observer template
		private static List<MatchPlayer> ActivePlayers(IReadOnlyCollection<MatchPlayer> players) =>
			players.Where(p => p.Side != -2 && p.Side != Constants.OBSERVER_SIDE_VALUE).ToList();

		// Only a player report stores the duration, so a player without one never finished the match on their side
		internal static MatchOutcome OutcomeOf(MatchPlayer player, MatchPlayerDetails details)
		{
			if (details.desynced)
			{
				return MatchOutcome.Desync;
			}
			bool won = player.Result == MatchResults.Win;
			if (details.duration == null && !won)
			{
				return MatchOutcome.Disconnect;
			}
			return won ? MatchOutcome.Win : MatchOutcome.Loss;
		}

		// The outcome of each human player of a finished match that tracks stats, keyed by user
		internal static Dictionary<long, MatchOutcome> MatchOutcomes(Match match, IReadOnlyCollection<MatchPlayer> players)
		{
			Dictionary<long, MatchOutcome> result = new();
			if (!match.TrackStats)
			{
				return result;
			}
			foreach (MatchPlayer player in ActivePlayers(players))
			{
				if (player.UserId is long userId && userId > 0)
				{
					result[userId] = OutcomeOf(player, MatchHistory.ReadDetails(player.Details));
				}
			}
			return result;
		}

		// The stat increments a finished match gives each human player, keyed by user and stat index
		internal static Dictionary<long, Dictionary<int, int>> MatchStatDeltas(Match match, IReadOnlyCollection<MatchPlayer> players)
		{
			Dictionary<long, Dictionary<int, int>> result = new();
			if (!match.TrackStats)
			{
				return result;
			}

			List<MatchPlayer> active = ActivePlayers(players);
			EStatIndex? sizeBlock = active.Count switch
			{
				2 => EStatIndex.GAMESOF2P_PER_GENERAL_0,
				3 => EStatIndex.GAMESOF3P_PER_GENERAL_0,
				4 => EStatIndex.GAMESOF4P_PER_GENERAL_0,
				5 => EStatIndex.GAMESOF5P_PER_GENERAL_0,
				6 => EStatIndex.GAMESOF6P_PER_GENERAL_0,
				7 => EStatIndex.GAMESOF7P_PER_GENERAL_0,
				8 => EStatIndex.GAMESOF8P_PER_GENERAL_0,
				_ => null
			};

			foreach (MatchPlayer player in active)
			{
				if (player.UserId is not long userId || userId <= 0)
				{
					continue;
				}

				MatchPlayerDetails details = MatchHistory.ReadDetails(player.Details);
				bool knownGeneral = player.Side >= FirstPlayableSide && player.Side < PlayerStatColumns.GeneralsPerBlock;
				int general = knownGeneral ? player.Side!.Value : 0;
				Dictionary<int, int> deltas = new();
				void Add(EStatIndex block, int amount)
				{
					if (amount > 0)
					{
						int key = (int)block + general;
						deltas[key] = deltas.GetValueOrDefault(key) + amount;
					}
				}

				Add(OutcomeOf(player, details) switch
				{
					MatchOutcome.Desync => EStatIndex.DESYNCS_PER_GENERAL_0,
					MatchOutcome.Disconnect => EStatIndex.DISCONS_PER_GENERAL_0,
					MatchOutcome.Win => EStatIndex.WINS_PER_GENERAL_0,
					_ => EStatIndex.LOSSES_PER_GENERAL_0
				}, 1);

				// A random player who never reported has no general, so the result lands on index 0 and no general gains the game
				if (knownGeneral)
				{
					Add(EStatIndex.GAMES_PER_GENERAL_0, 1);
					Add(EStatIndex.DURATION_PER_GENERAL_0, (int)((details.duration ?? 0) / 60));
					Add(EStatIndex.UNITSBUILT_PER_GENERAL_0, details.units_built);
					Add(EStatIndex.UNITSKILLED_PER_GENERAL_0, details.units_killed);
					Add(EStatIndex.UNITSLOST_PER_GENERAL_0, details.units_lost);
					Add(EStatIndex.BUILDINGSBUILT_PER_GENERAL_0, details.buildings_built);
					Add(EStatIndex.BUILDINGSKILLED_PER_GENERAL_0, details.buildings_killed);
					Add(EStatIndex.BUILDINGSLOST_PER_GENERAL_0, details.buildings_lost);
					Add(EStatIndex.EARNINGS_PER_GENERAL_0, details.total_money);
					Add(match.LobbyType == ELobbyType.QuickMatch ? EStatIndex.QUICKMATCHES_PER_GENERAL_0 : EStatIndex.CUSTOMGAMES_PER_GENERAL_0, 1);
					if (sizeBlock != null)
					{
						Add(sizeBlock.Value, 1);
					}
				}

				result[userId] = deltas;
			}

			return result;
		}

		// Runs in the transaction that finishes the match; each row changes in one upsert, so matches finishing together never lose a count
		internal static async Task AddMatchStats(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			Match? match = await db.Matches.AsNoTracking().Include(m => m.Players).FirstOrDefaultAsync(m => m.Id == matchId, cancellationToken);
			if (match == null)
			{
				return;
			}

			string game = ClientGames.RatedOf(match.Game ?? ClientGames.ZeroHour);
			foreach (var (userId, deltas) in MatchStatDeltas(match, match.Players).OrderBy(kv => kv.Key))
			{
				foreach (var row in deltas.GroupBy(kv => kv.Key % PlayerStatColumns.GeneralsPerBlock).OrderBy(g => g.Key))
				{
					List<string> columns = row.Select(kv => PlayerStatColumns.GeneralColumnOf(kv.Key)!.Column).ToList();
					List<object> values = new() { userId, game, (short)row.Key };
					values.AddRange(row.Select(kv => (object)kv.Value));
					await db.Database.ExecuteSqlRawAsync(PlayerStatColumns.AddSql(columns), values, cancellationToken);
				}
			}
			bool quickMatch = match.LobbyType == ELobbyType.QuickMatch;
			foreach (var (userId, outcome) in MatchOutcomes(match, match.Players).OrderBy(kv => kv.Key))
			{
				await db.Database.ExecuteSqlRawAsync(PlayerStatColumns.StreakSql(outcome, quickMatch), new object[] { userId, game }, cancellationToken);
			}
		}
	}
}