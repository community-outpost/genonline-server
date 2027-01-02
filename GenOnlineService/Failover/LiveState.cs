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

using System.Text.Json;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Failover
{
	public sealed class LiveStateSettings
	{
		// Each lobby is written at least this often when nothing marked it changed, a write happens only when its state differs
		public int RefreshMs { get; init; } = 2000;

		public int StreamMaxLength { get; init; } = 10000;

		public int PollIntervalMs { get; init; } = 100;

		// Zero by default: compare on write keeps a fenced copy's late write out, a positive value writes every entity again that often anyway
		public int RewriteMs { get; init; }

		public static LiveStateSettings Read(IConfiguration configuration)
		{
			IConfigurationSection section = configuration.GetSection("Realtime:failover:live_state");
			LiveStateSettings settings = new()
			{
				RefreshMs = section.GetValue("refresh_ms", 2000),
				StreamMaxLength = section.GetValue("stream_max_length", 10000),
				PollIntervalMs = section.GetValue("poll_interval_ms", 100),
				RewriteMs = section.GetValue("rewrite_ms", 0),
			};
			if (settings.RefreshMs < 100 || settings.StreamMaxLength < 100 || settings.PollIntervalMs < 10 || (settings.RewriteMs != 0 && settings.RewriteMs < settings.RefreshMs))
			{
				throw new InvalidOperationException("Realtime:failover:live_state needs refresh_ms of at least 100, stream_max_length of at least 100, poll_interval_ms of at least 10 and rewrite_ms of 0 or at least refresh_ms.");
			}
			return settings;
		}
	}

	public static class LiveKeys
	{
		public const string Queue = "queue";
		public const string LobbyPrefix = "lobby:";

		public static string Lobby(long lobbyID) => LobbyPrefix + lobbyID;

		public static bool IsLobby(string key) => key.StartsWith(LobbyPrefix, StringComparison.Ordinal);

		public const string TicketPrefix = "ticket:";

		public static string Ticket(long userID) => TicketPrefix + userID;

		public static bool IsTicket(string key) => key.StartsWith(TicketPrefix, StringComparison.Ordinal);

		public const string LeavePrefix = "leave:";

		public static string Leave(long lobbyID, long userID) => LeavePrefix + lobbyID + ":" + userID;

		public static bool IsLeave(string key) => key.StartsWith(LeavePrefix, StringComparison.Ordinal);

		// A lobby is written new at epoch 1, a ticket or a leave is only ever transferred new at epoch 1
		public static bool IsNew(string key, bool transfer) => transfer ? IsTicket(key) || IsLeave(key) : IsLobby(key);
	}

	public sealed record LiveEnvelope
	{
		public const int CurrentVersion = 1;

		// zero when the field is missing, which makes the entity unreadable
		public int V { get; init; }
		public string Key { get; init; } = String.Empty;
		public string Owner { get; init; } = String.Empty;
		public long Epoch { get; init; }
		public long Version { get; init; }
		public long WrittenAtMs { get; init; }

		public string WrittenBy { get; init; } = String.Empty;
		public JsonElement Data { get; init; }
	}

	public enum LiveOp
	{
		Set,
		Delete,
		Transfer
	}

	public sealed record LiveStreamEntry(string ID, LiveOp Op, string Key, string Copy, long Seq, long Epoch, string Owner, long Version, string? Body);

	public sealed record LiveSnapshot(IReadOnlyDictionary<string, string> Entities, IReadOnlyDictionary<string, long> Seqs, string Position);

	public static class LiveJson
	{
		public static readonly JsonSerializerOptions Options = new()
		{
			PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
			DictionaryKeyPolicy = null,
			DefaultIgnoreCondition = JsonIgnoreCondition.Never,
			NumberHandling = JsonNumberHandling.AllowReadingFromString,
			WriteIndented = false
		};

		// The envelope around data that is already JSON, so a lobby is serialized once
		public static string Envelope(string key, string owner, long epoch, long version, string dataJson, string? writtenBy = null)
		{
			System.Buffers.ArrayBufferWriter<byte> buffer = new(dataJson.Length + 256);
			using (Utf8JsonWriter writer = new(buffer))
			{
				writer.WriteStartObject();
				writer.WriteNumber("v", LiveEnvelope.CurrentVersion);
				writer.WriteString("key", key);
				writer.WriteString("owner", owner);
				writer.WriteNumber("epoch", epoch);
				writer.WriteNumber("version", version);
				writer.WriteNumber("written_at_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
				writer.WriteString("written_by", writtenBy ?? owner);
				writer.WritePropertyName("data");
				writer.WriteRawValue(dataJson, skipInputValidation: true);
				writer.WriteEndObject();
			}
			return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
		}

		public static string Data(object data) => JsonSerializer.Serialize(data, data.GetType(), Options);

		public static LiveEnvelope? ReadEnvelope(string json)
		{
			try
			{
				LiveEnvelope? envelope = JsonSerializer.Deserialize<LiveEnvelope>(json, Options);
				if (envelope == null || envelope.V < 1 || envelope.Key.Length == 0 || envelope.Data.ValueKind != JsonValueKind.Object)
				{
					return null;
				}
				return envelope;
			}
			catch (JsonException)
			{
				return null;
			}
		}

		public static T? ReadData<T>(LiveEnvelope envelope) where T : class
		{
			try
			{
				return envelope.Data.Deserialize<T>(Options);
			}
			catch (JsonException)
			{
				return null;
			}
		}
	}

	public sealed record LiveBuild
	{
		public string Game { get; init; } = String.Empty;
		public uint ExeCrc { get; init; }
		public uint IniCrc { get; init; }
		public int AnticheatId { get; init; } = -1;
	}

	// One lobby, version 1. Lobby chat lives in the database and is not part of it.
	public sealed record LobbyLive
	{
		public long Id { get; init; }
		public int Type { get; init; }
		public int State { get; init; }
		public long Owner { get; init; }
		public string Name { get; init; } = String.Empty;
		public string MapName { get; init; } = String.Empty;
		public string MapPath { get; init; } = String.Empty;
		public bool MapOfficial { get; init; }
		public ulong MatchId { get; init; }
		public DateTime CreatedAt { get; init; }

		// absent in a capture of an older copy, which did not record it
		public DateTime? StartedAt { get; init; }
		public bool VanillaTeams { get; init; }
		public uint StartingCash { get; init; }
		public bool LimitSuperweapons { get; init; }
		public bool TrackStats { get; init; }
		public bool Passworded { get; init; }
		public string Password { get; init; } = String.Empty;
		public bool AllowObservers { get; init; }

		// absent in a capture of an older copy, which did not record it
		public bool TwelveSlots { get; init; }

		// absent in a capture of an older copy
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public JsonElement? GameplayFixes { get; init; }

		// absent in a capture of an older copy, which never limited the side
		public bool AllowArmySelection { get; init; } = true;
		public bool BotOpponent { get; init; }
		public int PlaylistId { get; init; }
		public LiveBuild Build { get; init; } = new();
		public short NetworkRoomId { get; init; } = -1;
		public int RngSeed { get; init; }
		public string Region { get; init; } = String.Empty;
		public double Latitude { get; init; }
		public double Longitude { get; init; }
		public ushort MaxCameraHeight { get; init; }
		public int Joinability { get; init; }
		public List<LobbyMemberLive> Slots { get; init; } = new();

		// every player who was ever a member, connection reports may name a former member
		public List<long> EverMembers { get; init; } = new();
		public Dictionary<string, DateTime> MemberLeftAt { get; init; } = new();
		public List<long> MatchedUserIds { get; init; } = new();
		public List<long> BannedUserIds { get; init; } = new();

		public List<LobbyInviteLive> Invites { get; init; } = new();

		public string StartPhase { get; init; } = "none";
		public long? CountdownEndsAtMs { get; init; }
		public LobbyStartLive? Start { get; init; }
		public LobbyMeshLive Mesh { get; init; } = new();

		public List<long[]> ReportedConnections { get; init; } = new();
		public List<PeerPairLive> PeerPairs { get; init; } = new();
		public LobbyCountsLive? AtStart { get; init; }
		public Dictionary<string, DateTime> AbandonedInGame { get; init; } = new();
		public Dictionary<string, bool> ReportedOutcomes { get; init; } = new();
		public bool ProbesEnabled { get; init; }

		// absent in a capture of an older copy or before the match referee started
		public MatchRefereeLive? Referee { get; init; }
	}

	// The service referee and bridge table of the running match, times in UTC milliseconds
	public sealed record MatchRefereeLive
	{
		public long MatchId { get; init; }
		public long Seed { get; init; }
		public List<long> Roster { get; init; } = new();
		public Dictionary<string, int> Versions { get; init; } = new();
		// base64 match public keys taken at the start, absent in a capture of an older copy
		public Dictionary<string, string>? Keys { get; init; }
		// game slots of the roster at the start
		public Dictionary<string, int>? Slots { get; init; }
		public List<long> Removed { get; init; } = new();
		public List<RefereeTimerLive> Timers { get; init; } = new();
		// the highest signed frame each sender delivered over a bridge to each peer
		public List<VerifiedFrameLive> Verified { get; init; } = new();
		public List<MatchBridgeLive> Bridges { get; init; } = new();
		public int NextAttempt { get; init; }
		public long Revision { get; init; }
		// the open confirmations, clears and reported frames of the board, absent in a capture of an older copy
		public RefereeBoardLive? Board { get; init; }
	}

	public sealed record RefereeBoardLive
	{
		public List<RefereeReportLive> Reports { get; init; } = new();
		public List<RefereeFrameLive> Highest { get; init; } = new();
		public List<RefereeClearLive> Cleared { get; init; } = new();
		public List<RefereeConfirmationLive> Confirmations { get; init; } = new();
	}

	public sealed record RefereeReportLive
	{
		public long Reporter { get; init; }
		public uint Frame { get; init; }
		public long AtMs { get; init; }
		public List<GenOnlineService.Contracts.MatchPeerHealth> Peers { get; init; } = new();
		public List<long> Refuted { get; init; } = new();
		public long? PreviousMs { get; init; }
	}

	public sealed record RefereeFrameLive
	{
		public long User { get; init; }
		public uint Frame { get; init; }
	}

	public sealed record RefereeClearLive
	{
		public long Accused { get; init; }
		// present for a clear won by a relayed frame
		public long? Accuser { get; init; }
		public long AtMs { get; init; }
	}

	public sealed record RefereeConfirmationLive
	{
		public long Accused { get; init; }
		public long? OpenedMs { get; init; }
		public long? StartMs { get; init; }
		public List<long> Accusers { get; init; } = new();
		public List<RefereeFrameLive> StartFrames { get; init; } = new();
		public List<RefereeDeliveredLive> Delivered { get; init; } = new();
		public long? RequestedAccuser { get; init; }
		public uint RequestedFrame { get; init; }
		public long? RelayedMs { get; init; }
		public long? SentMs { get; init; }
		public long? BehindMs { get; init; }
		public List<long> Discredited { get; init; } = new();
		public int Rounds { get; init; }
		public RefereeCounterLive? Counter { get; init; }
	}

	public sealed record RefereeDeliveredLive
	{
		public long Accuser { get; init; }
		public uint First { get; init; }
		public uint Last { get; init; }
	}

	public sealed record RefereeCounterLive
	{
		public uint Frame { get; init; }
		public long AtMs { get; init; }
		public int Below { get; init; }
		public long? LastBelowMs { get; init; }
	}

	public sealed record VerifiedFrameLive
	{
		public long From { get; init; }
		public long To { get; init; }
		public uint Frame { get; init; }
	}

	public sealed record RefereeTimerLive
	{
		public long A { get; init; }
		// absent for a timer on one silent player instead of a pair
		public long? B { get; init; }
		public long SinceMs { get; init; }
		public long UntilMs { get; init; }
		// true while the condition still held at the capture
		public bool Open { get; init; }
	}

	public sealed record MatchBridgeLive
	{
		public long Low { get; init; }
		public long High { get; init; }
		public int Attempt { get; init; }
	}

	public sealed record LobbyMemberLive
	{
		public int SlotIndex { get; init; }
		public int SlotState { get; init; }
		public long UserId { get; init; } = -1;
		public string DisplayName { get; init; } = String.Empty;
		public string NameNotDeduped { get; init; } = String.Empty;
		public int NameTag { get; init; }
		public bool Ready { get; init; }
		public ushort Port { get; init; }
		public int Side { get; init; }
		public int Team { get; init; } = -1;
		public int Color { get; init; }
		public int StartPosition { get; init; }
		public bool HasMap { get; init; }
		public string Region { get; init; } = String.Empty;
		public long JoinSequence { get; init; }
	}

	public sealed record LobbyStartLive
	{
		public long MatchId { get; init; }
		public int RngSeed { get; init; }
		public List<long>? RefereeOrder { get; init; }
		public Dictionary<string, string?> ScreenshotUrls { get; init; } = new();
		public Dictionary<string, string>? MatchKeys { get; init; }
	}

	public sealed record LobbyMeshLive
	{
		public long CheckId { get; init; }
		public int Attempt { get; init; }
		public bool? LastOutcome { get; init; }
		public string? LastFailureReason { get; init; }
		public bool Pending { get; init; }
	}

	public sealed record LobbyInviteLive
	{
		public long UserId { get; init; }
		public string Id { get; init; } = String.Empty;
		public DateTime ExpiresAt { get; init; }
	}

	public sealed record PeerPairLive
	{
		public long Low { get; init; }
		public long High { get; init; }
		// 0 when the pair has a winner and no connection order yet, attempts start at 1
		public int Attempt { get; init; }
		public int Step { get; init; }
		public string? Winner { get; init; }
	}

	public sealed record LobbyCountsLive
	{
		public int Humans { get; init; }
		public int Ai { get; init; }
		public int Open { get; init; }
		public int Closed { get; init; }
	}

	public sealed record QueueLive
	{
		public List<QueueTicketLive> Tickets { get; init; } = new();
		public List<QueueBucketLive> Buckets { get; init; } = new();
	}

	public sealed record LobbyLeaveLive
	{
		public long LobbyId { get; init; }
		public long UserId { get; init; }

		// absent from an older copy, which counts the leave as the end of a reconnect grace
		public bool Voluntary { get; init; }
	}

	public sealed record QueueTicketLive
	{
		public long UserId { get; init; }
		public int PlaylistId { get; init; }
		public List<int> MapIndexes { get; init; } = new();
		public LiveBuild Build { get; init; } = new();
		public long QueuedAtMs { get; init; }

		// the index into buckets, -1 while the ticket waits to be sorted into one
		public int Bucket { get; init; } = -1;
	}

	public sealed record QueueBucketLive
	{
		public int Index { get; init; }
		public int PlaylistId { get; init; }
		public List<int> MapIndexes { get; init; } = new();
		public LiveBuild Build { get; init; } = new();
		public int EloExpansionIteration { get; init; } = 1;

		public string Phase { get; init; } = "searching";
		public long LobbyId { get; init; } = -1;
		public List<long> Members { get; init; } = new();
	}
}
