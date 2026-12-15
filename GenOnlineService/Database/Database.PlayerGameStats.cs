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

// The counters of one player with one general in one game; general is the player template index
public class PlayerGeneralStat
{
	public long UserId { get; set; }
	public string Game { get; set; } = ClientGames.ZeroHour;
	public short General { get; set; }
	public int Wins { get; set; }
	public int Losses { get; set; }
	public int Games { get; set; }
	public int Duration { get; set; }
	public int UnitsKilled { get; set; }
	public int UnitsLost { get; set; }
	public int UnitsBuilt { get; set; }
	public int BuildingsKilled { get; set; }
	public int BuildingsLost { get; set; }
	public int BuildingsBuilt { get; set; }
	public int Earnings { get; set; }
	public int TechCaptured { get; set; }
	public int Disconnects { get; set; }
	public int Desyncs { get; set; }
	public int Surrenders { get; set; }
	public int GamesOf2p { get; set; }
	public int GamesOf3p { get; set; }
	public int GamesOf4p { get; set; }
	public int GamesOf5p { get; set; }
	public int GamesOf6p { get; set; }
	public int GamesOf7p { get; set; }
	public int GamesOf8p { get; set; }
	public int CustomGames { get; set; }
	public int QuickMatches { get; set; }
}

// The values of one player in one game that belong to no general
public class PlayerGameStat
{
	public long UserId { get; set; }
	public string Game { get; set; } = ClientGames.ZeroHour;
	public int GamesAsRandom { get; set; }
	public int LastGeneral { get; set; }
	public int GamesInRowWithLastGeneral { get; set; }
	public int ChallengeMedals { get; set; }
	public int BattleHonors { get; set; }
	public int QmWinsInARow { get; set; }
	public int MaxQmWinsInARow { get; set; }
	public int WinsInARow { get; set; }
	public int MaxWinsInARow { get; set; }
	public int LossesInARow { get; set; }
	public int MaxLossesInARow { get; set; }
	public int DisconsInARow { get; set; }
	public int MaxDisconsInARow { get; set; }
	public int DesyncsInARow { get; set; }
	public int MaxDesyncsInARow { get; set; }
	public int BuiltParticleCannon { get; set; }
	public int BuiltNuke { get; set; }
	public int BuiltScud { get; set; }
}

// How a finished match ended for one human player
public enum MatchOutcome { Win, Loss, Disconnect, Desync }

// One stored counter: its entity property, its column and the stat index of the legacy document and the response model
public sealed record StatColumn(string Property, string Column, EStatIndex Stat)
{
	public int Get(object row) => (int)row.GetType().GetProperty(Property)!.GetValue(row)!;

	public void Set(object row, int value) => row.GetType().GetProperty(Property)!.SetValue(row, value);
}

public class PlayerGeneralStatConfiguration : IEntityTypeConfiguration<PlayerGeneralStat>
{
	public void Configure(EntityTypeBuilder<PlayerGeneralStat> builder)
	{
		builder.ToTable("player_general_stats");
		builder.HasKey(x => new { x.UserId, x.Game, x.General });
		builder.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(x => x.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(x => x.General).HasColumnName("general").ValueGeneratedNever();
		foreach (StatColumn column in PlayerStatColumns.General)
		{
			builder.Property<int>(column.Property).HasColumnName(column.Column).HasDefaultValue(0);
		}
	}
}

public class PlayerGameStatConfiguration : IEntityTypeConfiguration<PlayerGameStat>
{
	public void Configure(EntityTypeBuilder<PlayerGameStat> builder)
	{
		builder.ToTable("player_game_stats");
		builder.HasKey(x => new { x.UserId, x.Game });
		builder.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(x => x.Game).HasColumnName("game").HasMaxLength(16);
		foreach (StatColumn column in PlayerStatColumns.Game)
		{
			builder.Property<int>(column.Property).HasColumnName(column.Column).HasDefaultValue(0);
		}
	}
}

public static class PlayerStatColumns
{
	public const int GeneralsPerBlock = 15;

	public static readonly StatColumn[] General =
	{
		new("Wins", "wins", EStatIndex.WINS_PER_GENERAL_0),
		new("Losses", "losses", EStatIndex.LOSSES_PER_GENERAL_0),
		new("Games", "games", EStatIndex.GAMES_PER_GENERAL_0),
		new("Duration", "duration", EStatIndex.DURATION_PER_GENERAL_0),
		new("UnitsKilled", "units_killed", EStatIndex.UNITSKILLED_PER_GENERAL_0),
		new("UnitsLost", "units_lost", EStatIndex.UNITSLOST_PER_GENERAL_0),
		new("UnitsBuilt", "units_built", EStatIndex.UNITSBUILT_PER_GENERAL_0),
		new("BuildingsKilled", "buildings_killed", EStatIndex.BUILDINGSKILLED_PER_GENERAL_0),
		new("BuildingsLost", "buildings_lost", EStatIndex.BUILDINGSLOST_PER_GENERAL_0),
		new("BuildingsBuilt", "buildings_built", EStatIndex.BUILDINGSBUILT_PER_GENERAL_0),
		new("Earnings", "earnings", EStatIndex.EARNINGS_PER_GENERAL_0),
		new("TechCaptured", "tech_captured", EStatIndex.TECHCAPTURED_PER_GENERAL_0),
		new("Disconnects", "disconnects", EStatIndex.DISCONS_PER_GENERAL_0),
		new("Desyncs", "desyncs", EStatIndex.DESYNCS_PER_GENERAL_0),
		new("Surrenders", "surrenders", EStatIndex.SURRENDERS_PER_GENERAL_0),
		new("GamesOf2p", "games_of_2p", EStatIndex.GAMESOF2P_PER_GENERAL_0),
		new("GamesOf3p", "games_of_3p", EStatIndex.GAMESOF3P_PER_GENERAL_0),
		new("GamesOf4p", "games_of_4p", EStatIndex.GAMESOF4P_PER_GENERAL_0),
		new("GamesOf5p", "games_of_5p", EStatIndex.GAMESOF5P_PER_GENERAL_0),
		new("GamesOf6p", "games_of_6p", EStatIndex.GAMESOF6P_PER_GENERAL_0),
		new("GamesOf7p", "games_of_7p", EStatIndex.GAMESOF7P_PER_GENERAL_0),
		new("GamesOf8p", "games_of_8p", EStatIndex.GAMESOF8P_PER_GENERAL_0),
		new("CustomGames", "custom_games", EStatIndex.CUSTOMGAMES_PER_GENERAL_0),
		new("QuickMatches", "quick_matches", EStatIndex.QUICKMATCHES_PER_GENERAL_0)
	};

	public static readonly StatColumn[] Game =
	{
		new("GamesAsRandom", "games_as_random", EStatIndex.GAMES_AS_RANDOM),
		new("LastGeneral", "last_general", EStatIndex.LASTGENERAL),
		new("GamesInRowWithLastGeneral", "games_in_row_with_last_general", EStatIndex.GAMESINROWWITHLASTGENERAL),
		new("ChallengeMedals", "challenge_medals", EStatIndex.CHALLENGEMEDALS),
		new("BattleHonors", "battle_honors", EStatIndex.BATTLEHONORS),
		new("QmWinsInARow", "qm_wins_in_a_row", EStatIndex.QMWINSINAROW),
		new("MaxQmWinsInARow", "max_qm_wins_in_a_row", EStatIndex.MAXQMWINSINAROW),
		new("WinsInARow", "wins_in_a_row", EStatIndex.WINSINAROW),
		new("MaxWinsInARow", "max_wins_in_a_row", EStatIndex.MAXWINSINAROW),
		new("LossesInARow", "losses_in_a_row", EStatIndex.LOSSESINAROW),
		new("MaxLossesInARow", "max_losses_in_a_row", EStatIndex.MAXLOSSESINAROW),
		new("DisconsInARow", "discons_in_a_row", EStatIndex.DISCONSINAROW),
		new("MaxDisconsInARow", "max_discons_in_a_row", EStatIndex.MAXDISCONSINAROW),
		new("DesyncsInARow", "desyncs_in_a_row", EStatIndex.DESYNCSINAROW),
		new("MaxDesyncsInARow", "max_desyncs_in_a_row", EStatIndex.MAXDESYNCSINAROW),
		new("BuiltParticleCannon", "built_particle_cannon", EStatIndex.BUILTPARTICLECANNON),
		new("BuiltNuke", "built_nuke", EStatIndex.BUILTNUKE),
		new("BuiltScud", "built_scud", EStatIndex.BUILTSCUD)
	};

	// The per general column a stat index belongs to, null for a stat that is not per general
	public static StatColumn? GeneralColumnOf(int statId) =>
		General.FirstOrDefault(c => (int)c.Stat == statId - statId % GeneralsPerBlock);

	// Fills the response model from the stored rows
	public static void Apply(PlayerStats stats, IEnumerable<PlayerGeneralStat> generals, PlayerGameStat? game)
	{
		foreach (PlayerGeneralStat row in generals.Where(r => r.General >= 0 && r.General < GeneralsPerBlock))
		{
			foreach (StatColumn column in General)
			{
				stats.ProcessFromDB((EStatIndex)((int)column.Stat + row.General), column.Get(row));
			}
		}
		if (game != null)
		{
			foreach (StatColumn column in Game)
			{
				stats.ProcessFromDB(column.Stat, column.Get(game));
			}
		}
	}

	// The rows that hold a legacy stats document, leaving out empty rows and the values no row keeps
	public static (List<PlayerGeneralStat> Generals, PlayerGameStat? Game) RowsOf(long userId, string game, IEnumerable<KeyValuePair<int, int>> document)
	{
		Dictionary<short, PlayerGeneralStat> generals = new();
		PlayerGameStat? gameRow = null;
		foreach (var (statId, value) in document)
		{
			if (value == 0)
			{
				continue;
			}
			if (General.Length * GeneralsPerBlock > statId && statId >= 0 && GeneralColumnOf(statId) is StatColumn generalColumn)
			{
				short general = (short)(statId % GeneralsPerBlock);
				if (!generals.TryGetValue(general, out PlayerGeneralStat? row))
				{
					row = new PlayerGeneralStat { UserId = userId, Game = game, General = general };
					generals[general] = row;
				}
				generalColumn.Set(row, value);
			}
			else if (Game.FirstOrDefault(c => (int)c.Stat == statId) is StatColumn gameColumn)
			{
				gameRow ??= new PlayerGameStat { UserId = userId, Game = game };
				gameColumn.Set(gameRow, value);
			}
		}
		return (generals.Values.OrderBy(r => r.General).ToList(), gameRow);
	}

	// Adds the given amounts to one per general row, creating it when missing, in one statement so concurrent matches never lose a count
	public static string AddSql(IReadOnlyList<string> columns)
	{
		string names = String.Join(", ", columns);
		string values = String.Join(", ", columns.Select((_, i) => "{" + (i + 3) + "}"));
		string head = $"INSERT INTO player_general_stats (user_id, game, general, {names}) VALUES ({{0}}, {{1}}, {{2}}, {values})";
		return head + " ON CONFLICT (user_id, game, general) DO UPDATE SET " + String.Join(", ", columns.Select(c => $"{c} = player_general_stats.{c} + EXCLUDED.{c}"));
	}

	// Extends the streak of the outcome and ends the others as the retail score screen did, in one statement so concurrent matches never lose a game
	// Only a quick match moves the quick match win streak
	public static string StreakSql(MatchOutcome outcome, bool quickMatch)
	{
		string own = outcome switch
		{
			MatchOutcome.Win => "wins",
			MatchOutcome.Loss => "losses",
			MatchOutcome.Disconnect => "discons",
			_ => "desyncs"
		};
		List<string> grown = new() { $"{own}_in_a_row" };
		List<string> ended = new[] { "wins", "losses", "discons", "desyncs" }.Where(o => o != own).Select(o => $"{o}_in_a_row").ToList();
		if (quickMatch)
		{
			(outcome == MatchOutcome.Win ? grown : ended).Add("qm_wins_in_a_row");
		}

		List<string> inserted = grown.Concat(grown.Select(c => "max_" + c)).ToList();
		string head = $"INSERT INTO player_game_stats (user_id, game, {String.Join(", ", inserted)}) VALUES ({{0}}, {{1}}, {String.Join(", ", inserted.Select(_ => "1"))})";
		string Old(string column) => $"player_game_stats.{column}";
		// every assignment reads the row as it was before the statement, so their order does not matter
		IEnumerable<string> sets = grown.SelectMany(c => new[] { $"max_{c} = GREATEST({Old("max_" + c)}, {Old(c)} + 1)", $"{c} = {Old(c)} + 1" })
			.Concat(ended.Select(c => $"{c} = 0"));
		return head + " ON CONFLICT (user_id, game) DO UPDATE SET " + String.Join(", ", sets);
	}

	// Copies every player_stats document into Zero Hour rows; the PlayerGameStats migration runs it once, so it must keep reading the same keys
	public static string ConvertDocumentsSql()
	{
		string Value(string key) => $"COALESCE((s.stats ->> ({key})::text)::int, 0)";
		string AnyValue(IEnumerable<StatColumn> columns) => String.Join(" OR ", columns.Select(c => $"t.{c.Column} <> 0"));

		string generalNumbers = "generate_series(0, 14) AS g(n)";
		string generalValues = String.Join(", ", General.Select(c => $"{Value($"{(int)c.Stat} + g.n")} AS {c.Column}"));
		string generalSql =
			$"INSERT INTO player_general_stats (user_id, game, general, {String.Join(", ", General.Select(c => c.Column))}) " +
			$"SELECT * FROM (SELECT s.user_id, '{ClientGames.ZeroHour}' AS game, g.n AS general, {generalValues} FROM player_stats s CROSS JOIN {generalNumbers}) t " +
			$"WHERE {AnyValue(General)};";

		string gameValues = String.Join(", ", Game.Select(c => $"{Value(((int)c.Stat).ToString())} AS {c.Column}"));
		string gameSql =
			$"INSERT INTO player_game_stats (user_id, game, {String.Join(", ", Game.Select(c => c.Column))}) " +
			$"SELECT * FROM (SELECT s.user_id, '{ClientGames.ZeroHour}' AS game, {gameValues} FROM player_stats s) t " +
			$"WHERE {AnyValue(Game)};";

		return generalSql + "\n" + gameSql;
	}
}
