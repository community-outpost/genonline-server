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

using GenOnlineService.Api;
using GenOnlineService.Realtime;
using System.Globalization;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public enum MatchFileType { Unknown, Screenshot, Replay, Stats }

	public enum MatchFileStatus { Issued, Uploaded, Failed, Missing }

	public sealed record MatchFile
	{
		public string Name { get; init; } = "";
		public MatchFileType Type { get; init; }

		// The public address of the file, left out when its storage key was not recorded or its upload has not arrived or its storage has deleted it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Url { get; init; }

		// Where the upload stands, left out for files stored before statuses were recorded
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MatchFileStatus? Status { get; init; }
	}

	public sealed record MatchSlotDevice
	{
		public string Kind { get; init; } = "";
		public string Fingerprint { get; init; } = "";
		public string Key { get; init; } = "";
	}

	// The device and address of the game session that played a slot, only for a caller with players.inspect
	public sealed record MatchSlotSession
	{
		public IReadOnlyList<MatchSlotDevice> Devices { get; init; } = [];
		public string Ip { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Country { get; init; }
	}

	// A module the anti-cheat scan of the player reported in the match, only for a caller with anticheat.review
	public sealed record MatchSlotModule
	{
		public long ReportId { get; init; }
		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public long Size { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ReportedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ReviewedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? CaseId { get; init; }
	}

	// One of the 8 slots of a match in slot order; user_id is null for open, closed and AI slots and for removed accounts.
	// name is the one the player had in the match, tag is the account's current tag
	public sealed record MatchSlot
	{
		public SlotState State { get; init; }
		public long? UserId { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public int Side { get; init; }
		public int Color { get; init; }
		public int? Team { get; init; }
		public int StartPosition { get; init; }
		public bool Won { get; init; }
		public bool Desynced { get; init; }
		public uint? DurationS { get; init; }
		public int BuildingsBuilt { get; init; }
		public int BuildingsKilled { get; init; }
		public int BuildingsLost { get; init; }
		public int UnitsBuilt { get; init; }
		public int UnitsKilled { get; init; }
		public int UnitsLost { get; init; }
		public int TotalMoney { get; init; }
		public IReadOnlyList<MatchFile> Files { get; init; } = [];
		// Left out without players.inspect, and for a slot whose session event is not stored (older than 90 days or never recorded)
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MatchSlotSession? Session { get; init; }

		// The client id, executable CRC and anticheat id the player registered their game session with, left out for AI slots and matches stored before they were recorded.
		// The anticheat id is reported by the client: 0 is the integrated anti-cheat, 9481 Easy Anti-Cheat, -1 none
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? ClientId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public uint? ExeCrc { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? AnticheatId { get; init; }

		// Left out without anticheat.review
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<MatchSlotModule>? Modules { get; init; }
	}

	[ApiFixture("get-matches-item.response")]
	public sealed record MatchResponse
	{
		public long Id { get; init; }
		public long? OwnerId { get; init; }
		public string Name { get; init; } = "";
		public LobbyType Type { get; init; }
		public string RosterType { get; init; } = "";

		// zerohour or generals, left out for a match stored before the game was recorded
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Game { get; init; }

		public MapRef Map { get; init; } = new MapRef();
		public LobbySettings Settings { get; init; } = new LobbySettings();
		public BuildIdentity Build { get; init; } = new BuildIdentity();
		public DateTime StartedAt { get; init; }
		public DateTime? FinishedAt { get; init; }

		// The lobby required Easy Anti-Cheat, left out of the list and for a match stored before the requirement was recorded
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? RequireAnticheat { get; init; }

		public IReadOnlyList<MatchSlot> Slots { get; init; } = [];

		public static IEnumerable<long> UserIdsOf(MatchHistory_Entry entry) =>
			entry.members.Where(member => member != null && member.Value.user_id > 0).Select(member => member!.Value.user_id);

		// tags maps a user id to its stored name_tag; users not in it get no tag
		public static MatchResponse Of(MatchHistory_Entry entry, IReadOnlyDictionary<long, int> tags)
		{
			return new MatchResponse
			{
				Id = entry.match_id,
				OwnerId = entry.owner_user_id > 0 ? entry.owner_user_id : null,
				Name = entry.lobby_name,
				Type = entry.lobby_type == ELobbyType.QuickMatch ? LobbyType.QuickMatch : LobbyType.Custom,
				RosterType = entry.match_roster_type,
				Game = entry.game,
				Map = new MapRef { Name = entry.map_name, Path = entry.map_path, Official = entry.is_official_map },
				Settings = new LobbySettings
				{
					StartingCash = (int)entry.starting_cash,
					LimitSuperweapons = entry.is_limit_superweapons,
					VanillaTeams = entry.vanilla_teams_only,
					TrackStats = entry.is_tracking_stats,
					AllowObservers = entry.allow_observers,
					MaxCameraHeight = entry.max_camera_height
				},
				Build = new BuildIdentity { ExeCrc = entry.exe_crc, IniCrc = entry.ini_crc },
				StartedAt = ParseTime(entry.time_started),
				FinishedAt = entry.is_finished ? ParseTime(entry.time_finished) : null,
				Slots = entry.members.Where(member => member != null).Select(member => SlotOf(member!.Value, tags, ParseTime(entry.time_started))).ToArray()
			};
		}

		internal static MatchFile FileOf(MemberMetadataModel file, DateTime startedAt, IConfigurationSection? section, DateTime now)
		{
			return new MatchFile
			{
				Name = file.file_name ?? "",
				Type = file.file_type switch
				{
					EMetadataFileType.FILE_TYPE_SCREENSHOT => MatchFileType.Screenshot,
					EMetadataFileType.FILE_TYPE_REPLAY => MatchFileType.Replay,
					EMetadataFileType.FILE_TYPE_STATS => MatchFileType.Stats,
					_ => MatchFileType.Unknown
				},
				// a file whose upload never arrived has no object behind its address
				Url = file.file_status is null or EMetadataFileStatus.FILE_STATUS_UPLOADED ? S3CredentialManager.PublicUrl(section, file.file_key, file.file_store, startedAt, now) : null,
				Status = file.file_status switch
				{
					EMetadataFileStatus.FILE_STATUS_ISSUED => MatchFileStatus.Issued,
					EMetadataFileStatus.FILE_STATUS_UPLOADED => MatchFileStatus.Uploaded,
					EMetadataFileStatus.FILE_STATUS_FAILED => MatchFileStatus.Failed,
					EMetadataFileStatus.FILE_STATUS_MISSING => MatchFileStatus.Missing,
					_ => null
				}
			};
		}

		internal static DateTime ParseTime(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

		private static MatchSlot SlotOf(MatchdataMemberModel member, IReadOnlyDictionary<long, int> tags, DateTime startedAt)
		{
			return new MatchSlot
			{
				State = RealtimeLobbies.SlotStateOf(member.slot_state),
				UserId = member.user_id > 0 ? member.user_id : null,
				Name = member.display_name,
				Tag = member.user_id > 0 && tags.TryGetValue(member.user_id, out int tag) ? PlayerTags.Of(tag) : null,
				Side = member.side,
				Color = member.color,
				Team = member.team < 0 ? null : member.team,
				StartPosition = member.startpos,
				Won = member.won,
				Desynced = member.desynced,
				DurationS = member.duration,
				BuildingsBuilt = member.buildings_built,
				BuildingsKilled = member.buildings_killed,
				BuildingsLost = member.buildings_lost,
				UnitsBuilt = member.units_built,
				UnitsKilled = member.units_killed,
				UnitsLost = member.units_lost,
				TotalMoney = member.total_money,
				Files = (member.metadata ?? new List<MemberMetadataModel>()).Select(file => FileOf(file, startedAt, Program.g_Config?.GetSection("MatchData"), DateTime.UtcNow)).ToArray()
			};
		}
	}

	[ApiFixture("get-matches.response")]
	// The cursors and partial are left out of a legacy page, a cursor is left out where no page lies that way
	public sealed record MatchListResponse
	{
		public IReadOnlyList<MatchResponse> Matches { get; init; } = [];

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? NextCursor { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? PrevCursor { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Partial { get; init; }
	}
}
