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
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

public static class MatchResults
{
	public const string Win = "win";
	public const string Loss = "loss";
}

public class Match
{
	// History columns are narrower than the live lobby limits (255/255/512); stored values are clamped (see TextSanitizer)
	public const int NameMaxLength = 64;
	public const int MapNameMaxLength = 128;
	public const int MapPathMaxLength = 256;

	public long Id { get; set; }

	public long? OwnerUserId { get; set; }

	public string Name { get; set; } = string.Empty;
	public ELobbyType? LobbyType { get; set; }
	public string RosterType { get; set; } = string.Empty;
	public string MapName { get; set; } = string.Empty;
	public string? MapPath { get; set; }
	public bool IsOfficialMap { get; set; }
	public bool VanillaTeams { get; set; }
	public uint StartingCash { get; set; }
	public bool LimitSuperweapons { get; set; }
	public bool TrackStats { get; set; }
	public bool AllowObservers { get; set; }
	public ushort MaxCamHeight { get; set; }

	// zerohour or generals from the client build, null for matches stored before the game was recorded
	public string? Game { get; set; }

	public uint ExeCrc { get; set; }
	public uint IniCrc { get; set; }
	public DateTime StartedAt { get; set; }
	public DateTime? FinishedAt { get; set; }

	// The most active players on one team, a player without a team counting as a team of 1, set when the match finishes
	public short? TeamSize { get; set; }
	public bool Desynced { get; set; }

	// An AI played a slot: such a match is kept for its players, and counts for no ladder, rating or army statistic
	public bool HasAi { get; set; }

	// The lobby required Easy Anti-Cheat, null for matches stored before the requirement was recorded
	public bool? RequireAnticheat { get; set; }

	public List<MatchPlayer> Players { get; set; } = new();
}

// user_id is null for AI slots and users that were not imported
public class MatchPlayer
{
	public long MatchId { get; set; }
	public short Slot { get; set; }
	public long? UserId { get; set; }
	public short? Team { get; set; }
	public int? Side { get; set; }
	public int? Color { get; set; }

	public string? Result { get; set; }

	public string? Details { get; set; }

	// A copy of matches.finished_at so a player's history pages on one index
	public DateTime? FinishedAt { get; set; }

	// The session start event of the game session that played this slot, null for a slot without one and after the event is purged
	public long? SessionEventId { get; set; }

	// The game session registration of the player at match start, null for AI slots, a player without one and older matches
	public string? ClientId { get; set; }
	public uint? ExeCrc { get; set; }
	public int? AnticheatId { get; set; }
}

public sealed class MatchPlayerDetails
{
	public string display_name { get; set; } = string.Empty;
	public EPlayerType slot_state { get; set; } = EPlayerType.SLOT_CLOSED;
	public int startpos { get; set; } = -1;
	public int buildings_built { get; set; }
	public int buildings_killed { get; set; }
	public int buildings_lost { get; set; }
	public int units_built { get; set; }
	public int units_killed { get; set; }
	public int units_lost { get; set; }
	public int total_money { get; set; }
	public bool desynced { get; set; }
	public uint? duration { get; set; }
	public List<MemberMetadataModel> metadata { get; set; } = new();
}

public sealed record MatchSlotBuild(short Slot, long? UserId, string? ClientId, uint? ExeCrc, int? AnticheatId);

public sealed record MatchAnticheatState(bool? RequireAnticheat, IReadOnlyList<MatchSlotBuild> Slots);

public enum MatchFeedSort { FinishedAt, Id }

// Faction and Result apply to the row of the first player
public sealed record MatchFeedFilter
{
	public IReadOnlyList<long> Players { get; init; } = [];
	public string? Map { get; init; }
	public ELobbyType? Type { get; init; }
	public bool? Rated { get; init; }
	public short? TeamSize { get; init; }
	public bool? Desync { get; init; }
	public DateTime? FinishedAfter { get; init; }
	public DateTime? FinishedBefore { get; init; }
	public int? DurationMin { get; init; }
	public int? DurationMax { get; init; }
	public string? Game { get; init; }
	public int? Side { get; init; }
	public string? Result { get; init; }
}

// FinishedAt is not used by the id sort
public readonly record struct MatchFeedKey(DateTime FinishedAt, long Id);

// Boundary is the key of the row the page continues from, Backward reads the page before it
public sealed record MatchFeedQuery(MatchFeedFilter Filter, MatchFeedSort Sort, bool Descending, int PerPage, MatchFeedKey? Boundary = null, bool Backward = false);

// Next continues after the page and Prev reads the page before it, Partial means the scan budget ended the page early
public sealed record MatchFeedPage(List<MatchHistory_Entry> Matches, MatchFeedKey? Next, MatchFeedKey? Prev, bool Partial);

public sealed class MatchFeedRow
{
	public long Id { get; set; }
	public DateTime? FinishedAt { get; set; }
	public DateTime StartedAt { get; set; }
	public string MapName { get; set; } = string.Empty;
	public ELobbyType? LobbyType { get; set; }
	public bool TrackStats { get; set; }
	public short? TeamSize { get; set; }
	public bool Desynced { get; set; }
	public string? Game { get; set; }
}

public class MatchPublication
{
	public long MatchId { get; set; }
	public DateTime? NextAttemptAt { get; set; }
	public DateTime? PublishedAt { get; set; }
	public int Attempts { get; set; }
	public string? LastError { get; set; }
}

public sealed class LobbyTypeConverter : ValueConverter<ELobbyType, string>
{
	public LobbyTypeConverter()
		: base(v => ToStore(v), v => FromStore(v))
	{
	}

	public static string ToStore(ELobbyType value) => value switch
	{
		ELobbyType.CustomGame => "custom_game",
		ELobbyType.QuickMatch => "quick_match",
		_ => throw new ArgumentOutOfRangeException(nameof(value))
	};

	public static ELobbyType FromStore(string value) => value switch
	{
		"custom_game" => ELobbyType.CustomGame,
		"quick_match" => ELobbyType.QuickMatch,
		_ => throw new InvalidOperationException($"Unknown lobby type \"{value}\".")
	};
}

public class MatchConfiguration : IEntityTypeConfiguration<Match>
{
	public void Configure(EntityTypeBuilder<Match> entity)
	{
		entity.ToTable("matches");

		entity.HasKey(e => e.Id);

		entity.HasIndex(e => new { e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_finished_at");
		entity.HasIndex(e => e.StartedAt).HasDatabaseName("ix_matches_started_at");
		entity.HasIndex(e => new { e.MapName, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_map_finished");
		entity.HasIndex(e => new { e.LobbyType, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_type_finished");
		entity.HasIndex(e => new { e.TrackStats, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_rated_finished");
		entity.HasIndex(e => new { e.TeamSize, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_team_size_finished");
		entity.HasIndex(e => new { e.Game, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_game_finished");
		// partial: only the desynced matches are listed by it
		entity.HasIndex(e => new { e.Desynced, e.FinishedAt, e.Id }).HasDatabaseName("ix_matches_desync_finished").HasFilter("desynced");

		entity.HasMany(e => e.Players).WithOne().HasForeignKey(p => p.MatchId).OnDelete(DeleteBehavior.Cascade);

		// The service sets every new id itself (snowflake ids from MatchIdGenerator), older matches keep their sequential ids.
		// The column has no identity: an insert without an id fails instead of taking a value next to a snowflake.
		entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
		entity.Property(e => e.OwnerUserId).HasColumnName("owner_user_id");
		entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(Match.NameMaxLength);
		entity.Property(e => e.LobbyType).HasColumnName("lobby_type").HasMaxLength(16).HasConversion(new LobbyTypeConverter());
		entity.Property(e => e.RosterType).HasColumnName("roster_type").HasMaxLength(32);
		entity.Property(e => e.MapName).HasColumnName("map_name").HasMaxLength(Match.MapNameMaxLength);
		entity.Property(e => e.MapPath).HasColumnName("map_path").HasMaxLength(Match.MapPathMaxLength);
		entity.Property(e => e.IsOfficialMap).HasColumnName("is_official_map");
		entity.Property(e => e.VanillaTeams).HasColumnName("vanilla_teams");
		entity.Property(e => e.StartingCash).HasColumnName("starting_cash");
		entity.Property(e => e.LimitSuperweapons).HasColumnName("limit_superweapons");
		entity.Property(e => e.TrackStats).HasColumnName("track_stats");
		entity.Property(e => e.AllowObservers).HasColumnName("allow_observers");
		entity.Property(e => e.MaxCamHeight).HasColumnName("max_cam_height");
		entity.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		entity.Property(e => e.ExeCrc).HasColumnName("exe_crc");
		entity.Property(e => e.IniCrc).HasColumnName("ini_crc");
		entity.Property(e => e.StartedAt).HasColumnName("started_at");
		entity.Property(e => e.FinishedAt).HasColumnName("finished_at");
		entity.Property(e => e.TeamSize).HasColumnName("team_size");
		entity.Property(e => e.Desynced).HasColumnName("desynced");
		entity.Property(e => e.HasAi).HasColumnName("has_ai");
		entity.Property(e => e.RequireAnticheat).HasColumnName("require_anticheat");
	}
}

public class MatchPlayerConfiguration : IEntityTypeConfiguration<MatchPlayer>
{
	public void Configure(EntityTypeBuilder<MatchPlayer> entity)
	{
		entity.ToTable("match_players");

		entity.HasKey(e => new { e.MatchId, e.Slot });
		entity.HasIndex(e => new { e.UserId, e.MatchId }).HasDatabaseName("ix_match_players_user_match");
		entity.HasIndex(e => new { e.UserId, e.FinishedAt, e.MatchId }).HasDatabaseName("ix_match_players_user_finished");
		entity.HasIndex(e => e.SessionEventId).HasDatabaseName("ix_match_players_session_event_id");
		entity.HasOne<SessionEvent>().WithMany().HasForeignKey(e => e.SessionEventId).OnDelete(DeleteBehavior.SetNull);

		entity.Property(e => e.MatchId).HasColumnName("match_id");
		entity.Property(e => e.Slot).HasColumnName("slot");
		entity.Property(e => e.UserId).HasColumnName("user_id");
		entity.Property(e => e.Team).HasColumnName("team");
		entity.Property(e => e.Side).HasColumnName("side");
		entity.Property(e => e.Color).HasColumnName("color");
		entity.Property(e => e.Result).HasColumnName("result").HasMaxLength(16);
		entity.Property(e => e.Details).HasColumnName("details");
		entity.Property(e => e.FinishedAt).HasColumnName("finished_at");
		entity.Property(e => e.SessionEventId).HasColumnName("session_event_id");
		entity.Property(e => e.ClientId).HasColumnName("client_id").HasMaxLength(Client.ClientIDMaxLength);
		entity.Property(e => e.ExeCrc).HasColumnName("exe_crc");
		entity.Property(e => e.AnticheatId).HasColumnName("anticheat_id");
	}
}

public class MatchPublicationConfiguration : IEntityTypeConfiguration<MatchPublication>
{
	public void Configure(EntityTypeBuilder<MatchPublication> entity)
	{
		entity.ToTable("match_publications");

		entity.HasKey(e => e.MatchId);
		entity.HasIndex(e => new { e.PublishedAt, e.NextAttemptAt }).HasDatabaseName("ix_match_publications_pending");
		entity.HasOne<Match>().WithOne().HasForeignKey<MatchPublication>(e => e.MatchId).OnDelete(DeleteBehavior.Cascade);

		entity.Property(e => e.MatchId).HasColumnName("match_id").ValueGeneratedNever();
		entity.Property(e => e.NextAttemptAt).HasColumnName("next_attempt_at");
		entity.Property(e => e.PublishedAt).HasColumnName("published_at");
		entity.Property(e => e.Attempts).HasColumnName("attempts");
		entity.Property(e => e.LastError).HasColumnName("last_error").HasMaxLength(512);
	}
}

// Matches and wins per playable side; index is side - 2
public class FactionStatsStructure
{
	public const int numSides = 12;
	public int[] matches { get; set; } = new int[numSides];
	public int[] wins { get; set; } = new int[numSides];
}

namespace GenOnlineService
{

	public enum EScreenshotType
	{
		NONE = -1,
		SCREENSHOT_TYPE_LOADSCREEN = 0,
		SCREENSHOT_TYPE_GAMEPLAY = 1,
		SCREENSHOT_TYPE_SCORESCREEN = 2
	}


	public enum EMetadataFileType
	{
		UNKNOWN = -1,
		FILE_TYPE_SCREENSHOT = 0,
		FILE_TYPE_REPLAY = 1,
		FILE_TYPE_STATS = 2
	};

	public enum EMetadataFileStatus
	{
		FILE_STATUS_ISSUED = 0,
		FILE_STATUS_UPLOADED = 1,
		FILE_STATUS_FAILED = 2,
		FILE_STATUS_MISSING = 3
	};

	public struct MemberMetadataModel
	{
		public string file_name { get; set; }

		// The object key in the storage bucket, absent for files stored before keys were recorded
		public string? file_key { get; set; }

		// The storage the file lives in, absent for the bucket the service uploads to
		public string? file_store { get; set; }

		// Absent for files stored before statuses were recorded
		public EMetadataFileStatus? file_status { get; set; }

		public DateTime? file_expires_at { get; set; }

		public long? file_size { get; set; }
		public string? file_etag { get; set; }
		public DateTime? file_verified_at { get; set; }

		public string? file_failure_reason { get; set; }
		public int? file_failure_http_status { get; set; }
		public string? file_failure_detail { get; set; }
		public EMetadataFileType file_type { get; set; }
	}

	// Handles JSON booleans stored as integers (0/1) by older versions of the service.
	public sealed class BoolFromIntConverter : JsonConverter<bool>
	{
		public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		{
			if (reader.TokenType == JsonTokenType.Number)
				return reader.GetInt32() != 0;
			return reader.GetBoolean();
		}

		public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
			=> writer.WriteBooleanValue(value);
	}

	public struct MatchdataMemberModel
	{
		public Int64 user_id { get; set; } = -1;            // bigint(20) NOT NULL
		public string display_name { get; set; } = String.Empty;    // varchar(32) NOT NULL
		public EPlayerType slot_state { get; set; } = EPlayerType.SLOT_CLOSED;        // smallint(6) unsigned NOT NULL
		public int side { get; set; } = -1;                 // int(2) NOT NULL
		public int color { get; set; } = -1;                // int(2) NOT NULL
		public int team { get; set; } = -1;                 // int(1) NOT NULL
		public int startpos { get; set; } = -1;             // int(1) NOT NULL
		public int buildings_built { get; set; } = 0;     // int(11) DEFAULT NULL
		public int buildings_killed { get; set; } = 0;     // int(11) DEFAULT NULL
		public int buildings_lost { get; set; } = 0;       // int(11) DEFAULT NULL
		public int units_built { get; set; } = 0;          // int(11) DEFAULT NULL
		public int units_killed { get; set; } = 0;         // int(11) DEFAULT NULL
		public int units_lost { get; set; } = 0;           // int(11) DEFAULT NULL
		public int total_money { get; set; } = 0;          // int(11) DEFAULT NULL

		[JsonConverter(typeof(BoolFromIntConverter))]
		public bool won { get; set; } = false;                // tinyint(4) DEFAULT NULL

		// The stored result, null while a match has none: won reads such a match as lost
		public string? result { get; set; } = null;
		
        [JsonConverter(typeof(BoolFromIntConverter))]
		public bool desynced {get; set; } = false;

		public uint? duration { get; set; } = null;

		public List<MemberMetadataModel> metadata { get; set; } = new List<MemberMetadataModel>();

		public MatchdataMemberModel()
		{
		}
	}
}

namespace Database
{
	public readonly record struct ExternalPublicationWorkItem(long MatchId, int Attempt);

	// TODO_EFCORE: Consider moving to zero-serialization model
	public static class MatchHistory
	{
		// shortcut: the rows live on the match repositories; these use one shared instance of each for the lobbies, the
		// match pages, the match actions and the uploads, delete a line when its last caller takes the repository by constructor
		private static readonly MatchRepository s_matches = new();
		private static readonly MatchFileRepository s_files = new();

		public static Task<ulong> CreatePlaceholderMatchHistory(AppDbContext db, GenOnlineService.Lobby lobby, MatchIdGenerator matchIds) => s_matches.CreatePlaceholderMatchHistory(db, lobby, matchIds);
		public static Task<bool> CommitPlayerOutcome(AppDbContext db, int slotIndex, ulong matchId, int side, int buildingsBuilt, int buildingsKilled, int buildingsLost, int unitsBuilt, int unitsKilled, int unitsLost, int totalMoney, bool won, bool desynced, uint duration) =>
			s_matches.CommitPlayerOutcome(db, slotIndex, matchId, side, buildingsBuilt, buildingsKilled, buildingsLost, unitsBuilt, unitsKilled, unitsLost, totalMoney, won, desynced, duration);
		public static Task<MatchFeedPage> GetMatchFeed(AppDbContext db, MatchFeedQuery query, CancellationToken cancellationToken = default) => s_matches.GetMatchFeed(db, query, cancellationToken);
		public static Task<MatchHistory_Entry?> LoadMatchHistoryEntryAsync(AppDbContext db, long matchId, CancellationToken cancellationToken = default) => s_matches.LoadMatchHistoryEntryAsync(db, matchId, cancellationToken);
		public static Task<MatchAnticheatState> LoadAnticheatStateAsync(AppDbContext db, long matchId, CancellationToken cancellationToken = default) => s_matches.LoadAnticheatStateAsync(db, matchId, cancellationToken);
		public static Task AttachMatchHistoryMetadata(AppDbContext db, ulong matchId, int slotIndex, string fileName, string fileKey, EMetadataFileType fileType, DateTime expiresAt) => s_files.AttachMatchHistoryMetadata(db, matchId, slotIndex, fileName, fileKey, fileType, expiresAt);
		public static Task<MemberMetadataModel?> GetFile(AppDbContext db, long matchId, int slotIndex, string fileKey, CancellationToken cancellationToken = default) => s_files.GetFile(db, matchId, slotIndex, fileKey, cancellationToken);
		public static Task SetFile(AppDbContext db, long matchId, int slotIndex, MemberMetadataModel updated, CancellationToken cancellationToken = default) => s_files.SetFile(db, matchId, slotIndex, updated, cancellationToken);
		public static Task<bool> IsLoadScreenUploaded(AppDbContext db, long matchId, int slotIndex, CancellationToken cancellationToken = default) => s_files.IsLoadScreenUploaded(db, matchId, slotIndex, cancellationToken);
		public static Task<List<MemberMetadataModel>> GetLoadScreensToCheck(AppDbContext db, long matchId, int slotIndex, CancellationToken cancellationToken = default) => s_files.GetLoadScreensToCheck(db, matchId, slotIndex, cancellationToken);
		public static Task<List<(long MatchId, int Slot, MemberMetadataModel File)>> ListFilesToCheck(AppDbContext db, DateTime startedAfter, CancellationToken cancellationToken = default) => s_files.ListFilesToCheck(db, startedAfter, cancellationToken);

		internal const int SlotCount = 8;

		public static MatchPlayerDetails ReadDetails(string? json)
		{
			if (string.IsNullOrEmpty(json))
				return new MatchPlayerDetails();

			return JsonSerializer.Deserialize<MatchPlayerDetails>(json) ?? new MatchPlayerDetails();
		}

		public static string WriteDetails(MatchPlayerDetails details)
		{
			return JsonSerializer.Serialize(details);
		}

		// The API shape of a slot; slots without a user report user_id -1
		public static MatchdataMemberModel ToMemberModel(MatchPlayer player)
		{
			MatchPlayerDetails details = ReadDetails(player.Details);

			return new MatchdataMemberModel
			{
				user_id = player.UserId ?? -1,
				display_name = details.display_name,
				slot_state = details.slot_state,
				side = player.Side ?? -1,
				color = player.Color ?? -1,
				team = player.Team ?? -1,
				startpos = details.startpos,
				buildings_built = details.buildings_built,
				buildings_killed = details.buildings_killed,
				buildings_lost = details.buildings_lost,
				units_built = details.units_built,
				units_killed = details.units_killed,
				units_lost = details.units_lost,
				total_money = details.total_money,
				won = player.Result == MatchResults.Win,
				result = player.Result,
				desynced = details.desynced,
				duration = details.duration,
				metadata = details.metadata ?? new List<MemberMetadataModel>()
			};
		}

		// The duration is stored only by a player report, so a missing one marks the first report even after the server decided the winner
		internal static bool OutcomeChanged(MatchPlayerDetails stored, string? storedResult, bool won, bool desynced, uint duration)
		{
			return stored.duration != duration || stored.desynced != desynced || storedResult != (won ? MatchResults.Win : MatchResults.Loss);
		}

		// Observers keep the random side (-2), and a player without a team counts as a team of 1
		public static short? TeamSizeOf(IEnumerable<MatchPlayer> players)
		{
			int[] sizes = players.Where(p => p.Side != -2)
				.GroupBy(p => p.Team is short team && team >= 0 ? team : -1 - p.Slot)
				.Select(team => team.Count())
				.ToArray();
			return sizes.Length == 0 ? null : (short)sizes.Max();
		}

		public static string? StoredGameOf(string game) => game is ClientGames.ZeroHour or ClientGames.Generals ? game : null;

		public static bool IsAi(EPlayerType slotState) => slotState is EPlayerType.SLOT_EASY_AI or EPlayerType.SLOT_MED_AI or EPlayerType.SLOT_BRUTAL_AI;

		// The lobby keeps no name for an AI, so the match names it after its difficulty
		public static string AiName(EPlayerType slotState) => slotState switch
		{
			EPlayerType.SLOT_EASY_AI => "Easy AI",
			EPlayerType.SLOT_MED_AI => "Medium AI",
			EPlayerType.SLOT_BRUTAL_AI => "Brutal AI",
			_ => String.Empty
		};

		// Only a stored load screen counts, an issued one may never arrive and every issue has its own name
		internal static bool LoadScreenUploaded(MatchPlayerDetails details)
		{
			return (details.metadata ?? new List<MemberMetadataModel>()).Any(file => file.file_type == EMetadataFileType.FILE_TYPE_SCREENSHOT
				&& file.file_status == EMetadataFileStatus.FILE_STATUS_UPLOADED
				&& file.file_name != null && file.file_name.Contains("_loadscreen_", StringComparison.Ordinal));
		}

		// An uploaded load screen whose report has not arrived yet is still waiting, so the storage may already hold it
		internal static IEnumerable<MemberMetadataModel> LoadScreensToCheck(MatchPlayerDetails details)
		{
			return (details.metadata ?? new List<MemberMetadataModel>()).Where(file => file.file_type == EMetadataFileType.FILE_TYPE_SCREENSHOT
				&& file.file_key != null && file.file_name != null && file.file_name.Contains("_loadscreen_", StringComparison.Ordinal)
				&& (file.file_status == EMetadataFileStatus.FILE_STATUS_ISSUED || file.file_status == EMetadataFileStatus.FILE_STATUS_FAILED));
		}

		// A failure report can come from an upload that reached the storage anyway, so failed files are checked like waiting ones
		internal static IEnumerable<MemberMetadataModel> FilesToCheck(MatchPlayerDetails details)
		{
			return (details.metadata ?? new List<MemberMetadataModel>()).Where(file => file.file_key != null
				&& (file.file_status == EMetadataFileStatus.FILE_STATUS_ISSUED || file.file_status == EMetadataFileStatus.FILE_STATUS_FAILED));
		}
	}

	public static class FactionStats
	{
		private static readonly ILogger s_log = AppLog.For(typeof(FactionStats));

		public const int FirstSide = 2;

		private static IReadOnlyDictionary<string, FactionStatsStructure> s_current = new Dictionary<string, FactionStatsStructure>();

		public static FactionStatsStructure Current(string game) => Volatile.Read(ref s_current).GetValueOrDefault(game) ?? new FactionStatsStructure();

		private static IReadOnlyDictionary<string, int> s_matchesToday = new Dictionary<string, int>();

		// As of the last refresh, so a request never counts
		public static int MatchesToday(string game) => Volatile.Read(ref s_matchesToday).GetValueOrDefault(game);

		public static async Task Refresh(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			try
			{
				Dictionary<string, FactionStatsStructure> byGame = new();
				Dictionary<string, int> matchesToday = new();
				foreach (string game in ClientGames.Rated)
				{
					byGame[game] = await Compute(db, utcNow, game, cancellationToken);
					matchesToday[game] = await CountToday(db, utcNow, game, cancellationToken);
				}
				Volatile.Write(ref s_current, byGame);
				Volatile.Write(ref s_matchesToday, matchesToday);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "FactionStats.Refresh failed");
				throw;
			}
		}

		// Every recorded match that finished since 00:00 UTC, the ones with AI included; counted on ix_matches_game_finished
		public static Task<int> CountToday(AppDbContext db, DateTime utcNow, string game, CancellationToken cancellationToken = default)
		{
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			bool zeroHour = game == ClientGames.ZeroHour;
			return db.Matches.AsNoTracking().CountAsync(match => match.FinishedAt != null && match.FinishedAt >= dayStart
				&& (match.Game == game || (zeroHour && match.Game == null)), cancellationToken);
		}

		// The UTC day of utcNow. A match stored before its game was recorded counts as Zero Hour, the only game then
		public static async Task<FactionStatsStructure> Compute(AppDbContext db, DateTime utcNow, string game, CancellationToken cancellationToken = default)
		{
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			DateTime dayEnd = dayStart.AddDays(1);
			int lastSide = FirstSide + FactionStatsStructure.numSides - 1;
			bool zeroHour = game == ClientGames.ZeroHour;

			var rows = await (
				from player in db.MatchPlayers.AsNoTracking()
				join match in db.Matches.AsNoTracking() on player.MatchId equals match.Id
				where match.FinishedAt != null && match.FinishedAt >= dayStart && match.FinishedAt < dayEnd && !match.HasAi
					&& (match.Game == game || (zeroHour && match.Game == null))
					&& player.UserId != null && player.Result != null
					&& player.Side >= FirstSide && player.Side <= lastSide
				group player by player.Side into bySide
				select new
				{
					Side = bySide.Key!.Value,
					Matches = bySide.Count(),
					Wins = bySide.Count(p => p.Result == MatchResults.Win)
				})
				.ToListAsync(cancellationToken);

			var stats = new FactionStatsStructure();
			foreach (var row in rows)
			{
				stats.matches[row.Side - FirstSide] = row.Matches;
				stats.wins[row.Side - FirstSide] = row.Wins;
			}

			return stats;
		}
	}
}
