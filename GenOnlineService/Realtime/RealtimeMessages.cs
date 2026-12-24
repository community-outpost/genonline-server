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

using System.Text.Json.Serialization;

namespace GenOnlineService.Realtime
{
	// Enums travel as snake_case strings

	public enum ClientType { Game, Launcher, Chat }
	public enum MessageType { Chat, Action, Announcement }
	public enum PresenceActivity { Offline, Menu, Channel, Lobby, Matchmaking, InGame }
	public enum PresenceStatus { Online, Idle, DoNotDisturb, Invisible }
	public enum ModerationAction { Kick, Ban, Mute, NameReset, Unmute, Warn }
	public enum SlotState { Open, Closed, Player, AiEasy, AiMedium, AiBrutal }
	public enum LobbyType { Custom, QuickMatch }
	public enum LobbyStage { Setup, Countdown, InGame, Complete }
	public enum LobbyVisibility { Public, Friends }
	public enum AnticheatKind { None, GoIntegrated, EasyAnticheat }
	public enum LatencySource { Geo, Beacon }
	public enum LobbyLeftReason { Left, Kicked, Closed }
	public enum CountdownCancelReason { PlayerNotReady, MeshIncomplete, PlayerLeft, SettingsChanged }
	public enum MatchRequeueReason { PlayerLeft, LobbyGone, MeshIncomplete, JoinTimeout, SetupFailed }
	public enum GroupRemovedReason { Left, Removed }
	public enum GroupInviteRemovedReason { Accepted, Declined, Revoked, Expired }

	public sealed record Member
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";

		// "0042": Name#tag is unique, the name alone is not
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public IReadOnlyList<string> Badges { get; init; } = [];
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public ClientType? Client { get; init; }
		// Never invisible: an invisible user is only in their own list, where it is left out
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public PresenceStatus? Status { get; init; }
		// The clan the player is in, left out when none
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public ClanRef? Clan { get; init; }
	}

	public sealed record ClanRef
	{
		public long Id { get; init; }
		public string Tag { get; init; } = "";
	}

	// a tombstone has only id, channel_id, created_at and deleted
	public sealed record Message
	{
		public string Id { get; init; } = "";
		public string ChannelId { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MessageType? Type { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Author { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Content { get; init; }

		// The mentioned user ids in order of appearance (ChatMentions), null and absent on the wire when there is none
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<long>? Mentions { get; init; }
		public DateTime CreatedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Deleted { get; init; }
	}

	public sealed record FriendMember
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public IReadOnlyList<string> Badges { get; init; } = [];
		public bool Online { get; init; }
		public PresenceActivity Activity { get; init; }
		public long? ChannelId { get; init; }
		public PresenceStatus Status { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public ClanRef? Clan { get; init; }
	}

	public sealed record BadgeDefinition
	{
		public string Text { get; init; } = "";
		public string Color { get; init; } = "";
	}

	public sealed record TurnCredentials
	{
		public string Username { get; init; } = "";
		public string Token { get; init; } = "";
	}

	public sealed record MapRef
	{
		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public bool Official { get; init; }
	}

	public sealed record LobbySettings
	{
		public int StartingCash { get; init; }
		public bool LimitSuperweapons { get; init; }
		public bool VanillaTeams { get; init; }
		public bool TrackStats { get; init; }
		public bool AllowObservers { get; init; }
		public int MaxCameraHeight { get; init; }
	}

	public sealed record Slot
	{
		public int Index { get; init; }
		public SlotState State { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Member { get; init; }

		// The name this lobby shows for the player: the member's name, or Name#tag while another member has the same name
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Name { get; init; }
		public bool Ready { get; init; }
		public bool HasMap { get; init; }
		public int Side { get; init; }
		public int Color { get; init; }
		public int? Team { get; init; }
		public int StartPosition { get; init; }

		// While the member is muted, until when
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? MutedUntil { get; init; }

		// Set only for a member whose observer chat reaches everyone, so the peers accept it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? ObserverChatEveryone { get; init; }
	}

	public sealed record LobbySummaryMap
	{
		public string Name { get; init; } = "";
		public bool Official { get; init; }

		// the map path of the lobby's LobbyState, so a joiner can tell JoinLobby whether it has the map; optional on the wire
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Path { get; init; }
	}

	public sealed record LobbySummarySettings
	{
		public int StartingCash { get; init; }
		public bool LimitSuperweapons { get; init; }
		public bool VanillaTeams { get; init; }
		public bool TrackStats { get; init; }
		public bool AllowObservers { get; init; }
		public int MaxCameraHeight { get; init; }
	}

	public sealed record BuildIdentity
	{
		public uint ExeCrc { get; init; }
		public uint IniCrc { get; init; }
	}

	public sealed record LobbySummarySlot
	{
		public int Index { get; init; }
		public SlotState State { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Member { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Name { get; init; }
	}

	public sealed record LobbySummary
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public Member Host { get; init; } = new Member();
		public LobbyStage State { get; init; }
		public LobbySummaryMap Map { get; init; } = new LobbySummaryMap();
		public int Players { get; init; }
		public int MaxPlayers { get; init; }
		public LobbyVisibility Visibility { get; init; }
		public bool HasPassword { get; init; }
		public string Region { get; init; } = "";
		public int LatencyMs { get; init; }
		public LatencySource LatencySource { get; init; }
		public AnticheatKind Anticheat { get; init; }
		public LobbySummarySettings Settings { get; init; } = new LobbySummarySettings();
		public BuildIdentity Build { get; init; } = new BuildIdentity();
		// The game of the host client, a ClientGames id
		public string Game { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public LobbySummarySlot[] Slots { get; init; } = [];
	}

	public sealed record LobbyInfo
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long HostId { get; init; }
		public LobbyType Type { get; init; }
		public LobbyStage State { get; init; }
		public LobbyVisibility Visibility { get; init; }
		public bool HasPassword { get; init; }
		// Whether the user who made the lobby held lobby.twelve_slots, so every client shows or hides the slots above eight alike
		public bool TwelveSlots { get; init; }
		public MapRef Map { get; init; } = new MapRef();
		public string Region { get; init; } = "";
		public AnticheatKind Anticheat { get; init; }
		public LobbySettings Settings { get; init; } = new LobbySettings();
		public long? MatchId { get; init; }
		public LobbyStart? Start { get; init; }
		// The game of the host client, a ClientGames id
		public string Game { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public IReadOnlyList<Slot> Slots { get; init; } = [];
	}

	public sealed record PlaylistMap
	{
		public int Index { get; init; }
		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public bool Custom { get; init; }
		public int MaxPlayers { get; init; }
	}

	public sealed record Playlist
	{
		public int Id { get; init; }
		public string Name { get; init; } = "";
		public int MinPlayers { get; init; }
		public int DesiredPlayers { get; init; }
		public int MinSelectedMaps { get; init; }
		public bool AllowTeams { get; init; }
		public int? TeamSize { get; init; }
		public bool AllowArmySelection { get; init; }
		public bool RequireEasyAnticheat { get; init; }
		public long GracePeriodS { get; init; }
		public IReadOnlyList<PlaylistMap> Maps { get; init; } = [];
	}

	public sealed record ChannelInfo
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public bool ShowAllMatches { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public int SlowModeS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Locked { get; init; }
		// Absent for a room of both games
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Game { get; init; }
	}

	public sealed record ChatRate
	{
		public int Messages { get; init; }
		public long WindowS { get; init; }
	}

	public sealed record Limits
	{
		public int ChatMaxLength { get; init; }
		public ChatRate ChatRate { get; init; } = new ChatRate();
		public int NameMinLength { get; init; }
		public int NameMaxLength { get; init; }
		public int GroupMaxMembers { get; init; }
		public int MentionMax { get; init; }
	}

	// A friend group chat, a clan or a staff group. Members are in join order with the owner included, a staff group lists its explicit members only.
	public sealed record Group
	{
		public long Id { get; init; }
		public GroupKind Kind { get; init; }
		public string? Name { get; init; }
		public long OwnerId { get; init; }

		// Clans only
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Description { get; init; }

		// The user ids of the officers, left out when there is none
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<long>? Officers { get; init; }
		public int MemberLimit { get; init; }

		// Staff groups only: the names of the roles whose holders are part of the audience
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<string>? Roles { get; init; }
		public IReadOnlyList<Member> Members { get; init; } = [];
		public DateTime CreatedAt { get; init; }
	}

	public sealed record GroupInvite
	{
		public long GroupId { get; init; }
		public string Name { get; init; } = "";
		public string Tag { get; init; } = "";
		public Member InvitedBy { get; init; } = new Member();
		public DateTime ExpiresAt { get; init; }
	}

	public sealed record MeshPair
	{
		public long SourceUserId { get; init; }
		public long TargetUserId { get; init; }
	}

	public sealed record UserRequest
	{
		public long UserId { get; init; }
	}

	public sealed record JoinChannelRequest
	{
		public long ChannelId { get; init; }
	}

	public sealed record SendMessageRequest
	{
		public string ChannelId { get; init; } = "";
		public MessageType Type { get; init; }
		public string Content { get; init; } = "";
	}

	public sealed record GetHistoryRequest
	{
		public string ChannelId { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Before { get; init; }
		public int Limit { get; init; }
	}

	public sealed record AcknowledgeWarningRequest
	{
		public long SanctionId { get; init; }
	}

	public sealed record MarkReadRequest
	{
		public string ChannelId { get; init; } = "";
	}

	public sealed record CreateLobbyRequest
	{
		public string Name { get; init; } = "";
		public MapRef Map { get; init; } = new MapRef();
		public int MaxPlayers { get; init; }
		public LobbyVisibility Visibility { get; init; }
		public string? Password { get; init; }
		public int PreferredPort { get; init; }
		public LobbySettings Settings { get; init; } = new LobbySettings();
		public bool RequireAnticheat { get; init; }
	}

	public sealed record JoinLobbyRequest
	{
		public long LobbyId { get; init; }
		public string? Password { get; init; }
		public int PreferredPort { get; init; }
		public bool HasMap { get; init; }
	}

	public sealed record UpdateLobbyMap
	{
		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public bool Official { get; init; }
		public int MaxPlayers { get; init; }
	}

	public sealed record UpdateLobbySettings
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? StartingCash { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? LimitSuperweapons { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? VanillaTeams { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? AllowObservers { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? MaxCameraHeight { get; init; }
	}

	public sealed record UpdateLobbyRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public UpdateLobbyMap? Map { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public UpdateLobbySettings? Settings { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public LobbyVisibility? Visibility { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Name { get; init; }
	}

	public sealed record SetLobbyPasswordRequest
	{
		public string? Password { get; init; }
	}

	public sealed record UpdateMySlotRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Side { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Color { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public Optional<int?> Team { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? StartPosition { get; init; }
	}

	public sealed record ReportAnticheatEventRequest
	{
		public string? Kind { get; init; }
		public long? TargetUserId { get; init; }
		public long? LobbyId { get; init; }
		public string? MatchId { get; init; }
		public int? Action { get; init; }
		public int? ReasonCode { get; init; }
		public int? ViolationType { get; init; }
		public string? Details { get; init; }
	}

	public sealed record SetPresenceStatusRequest
	{
		public string? Status { get; init; }
	}

	// Undercover hides the clan tag and the role badges of the player from everyone, themself included
	public sealed record SetUndercoverRequest
	{
		public bool Enabled { get; init; }
	}

	public sealed record UndercoverState
	{
		public bool Enabled { get; init; }
	}

	public sealed record SetHasMapRequest
	{
		public bool HasMap { get; init; }
	}

	public sealed record MatchLoadedRequest
	{
		public string MatchId { get; init; } = "";
	}

	// The display name of the map a lobby member suggests in the lobby chat.
	public sealed record SuggestMapRequest
	{
		public string Name { get; init; } = "";
	}

	public sealed record SetReadyRequest
	{
		public bool Ready { get; init; }
	}

	public sealed record SetSlotStateRequest
	{
		public int Index { get; init; }
		public SlotState State { get; init; }
	}

	public sealed record SlotPatch
	{
		public int Index { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Side { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Color { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public Optional<int?> Team { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? StartPosition { get; init; }
	}

	public sealed record UpdateSlotsRequest
	{
		public IReadOnlyList<SlotPatch> Slots { get; init; } = [];
	}

	public sealed record MatchStats
	{
		public int BuildingsBuilt { get; init; }
		public int BuildingsKilled { get; init; }
		public int BuildingsLost { get; init; }
		public int UnitsBuilt { get; init; }
		public int UnitsKilled { get; init; }
		public int UnitsLost { get; init; }
		public long TotalMoney { get; init; }
	}

	public sealed record JoinQueueRequest
	{
		public int PlaylistId { get; init; }
		public IReadOnlyList<int> MapIndexes { get; init; } = [];
	}

	public sealed record RequestSignallingRequest
	{
		public long TargetUserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? FailedAttempt { get; init; }
	}

	public sealed record ReportPeerTransportRequest
	{
		public long TargetUserId { get; init; }
		public string Transport { get; init; } = "";
	}

	public sealed record ReportMatchHealthRequest
	{
		[System.Text.Json.Serialization.JsonPropertyName("matchId")]
		public long MatchId { get; init; }
		[System.Text.Json.Serialization.JsonPropertyName("frame")]
		public uint Frame { get; init; }
		[System.Text.Json.Serialization.JsonPropertyName("peers")]
		public IReadOnlyList<MatchPeerHealth>? Peers { get; init; } = [];
	}

	public sealed record MatchRefereeEvent
	{
		[System.Text.Json.Serialization.JsonPropertyName("matchId")]
		public long MatchId { get; init; }
		[System.Text.Json.Serialization.JsonPropertyName("removed")]
		public IReadOnlyList<long> Removed { get; init; } = [];
		[System.Text.Json.Serialization.JsonPropertyName("bridges")]
		public IReadOnlyList<MatchBridgePeer> Bridges { get; init; } = [];
		[System.Text.Json.Serialization.JsonPropertyName("bridgeRevision")]
		public long BridgeRevision { get; init; }
		// the frame this player must sign and send to the accuser over their bridge
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[System.Text.Json.Serialization.JsonPropertyName("proveFrame")]
		public MatchProveFrame? ProveFrame { get; init; }
	}

	public sealed record MatchProveFrame
	{
		[JsonPropertyName("accuser")]
		public long Accuser { get; init; }
		[JsonPropertyName("frame")]
		public uint Frame { get; init; }
	}

	public sealed record BridgePacketRequest
	{
		[JsonPropertyName("matchId")]
		public long MatchId { get; init; }
		[JsonPropertyName("to")]
		public long To { get; init; }
		[JsonPropertyName("attempt")]
		public int Attempt { get; init; }
		[JsonPropertyName("payload")]
		public byte[]? Payload { get; init; }
		// present when the packet completes a frame the sender signed
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("frameProof")]
		public MatchFrameProofRequest? FrameProof { get; init; }
		// the newest signed frame of the accuser that the sender holds, it shows how far the accuser really got
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("counterProof")]
		public MatchFrameProofRequest? CounterProof { get; init; }
	}

	public sealed record MatchFrameProofRequest
	{
		[JsonPropertyName("frame")]
		public uint Frame { get; init; }
		// the exact signed bytes of the frame and the 64 byte Ed25519 signature, both base64
		[JsonPropertyName("signed")]
		public byte[]? Signed { get; init; }
		[JsonPropertyName("signature")]
		public byte[]? Signature { get; init; }
	}

	public sealed record BridgePacketEvent
	{
		[JsonPropertyName("matchId")]
		public long MatchId { get; init; }
		[JsonPropertyName("from")]
		public long From { get; init; }
		[JsonPropertyName("attempt")]
		public int Attempt { get; init; }
		[JsonPropertyName("payload")]
		public byte[] Payload { get; init; } = [];
		// present when the packet answers a proveFrame request, the receiver ingests the frame from the signed bytes
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("frameProof")]
		public MatchFrameProofRequest? FrameProof { get; init; }
		// the newest signed frame of the accuser that the sender holds, it shows how far the accuser really got
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("counterProof")]
		public MatchFrameProofRequest? CounterProof { get; init; }
	}

	public sealed record SetPeerTransportsRequest
	{
		public IReadOnlyList<string> Transports { get; init; } = [];
		[System.Text.Json.Serialization.JsonPropertyName("refereeVersion")]
		public int RefereeVersion { get; init; }
		// the 32 byte Ed25519 public match key of the lobby in base64
		[JsonPropertyName("matchPublicKey")]
		public string? MatchPublicKey { get; init; }
	}

	public sealed record RelayRequest
	{
		public long To { get; init; }
		public byte[] Payload { get; init; } = [];
	}

	public sealed record MeshCheckResponseRequest
	{
		public long MeshCheckId { get; init; }
		public int Attempt { get; init; }
		public IReadOnlyList<long> Connected { get; init; } = [];
		public IReadOnlyList<long> Connecting { get; init; } = [];
		// the peers whose match key the reporter holds and who reported holding the reporter's key, null from clients without match keys
		public IReadOnlyList<long>? Keyed { get; init; }
	}

	public sealed record LinkReport
	{
		public long UserId { get; init; }
		public int RttMs { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public double? LossPercent { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? JitterMs { get; init; }
		public string Transport { get; init; } = "";
		public bool Connected { get; init; }
	}

	public sealed record ReportLinkHealthRequest
	{
		public IReadOnlyList<LinkReport> Links { get; init; } = [];
	}

	public sealed record PlayerLink
	{
		public long UserId { get; init; }
		public int Bars { get; init; }
		public int RttMs { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public double? LossPercent { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? JitterMs { get; init; }
		public string Transport { get; init; } = "";
		public bool Connected { get; init; }
	}

	// Bars is 0 when the player has a link that is not connected, else 1..5 for the worst link
	public sealed record PlayerHealth
	{
		public long UserId { get; init; }
		public int Bars { get; init; }
		public bool Relayed { get; init; }
		public IReadOnlyList<PlayerLink> Links { get; init; } = [];
	}

	// Sent to the lobby group when a bucket changes and at most every 15 s otherwise
	public sealed record LobbyHealthEvent
	{
		public long LobbyId { get; init; }
		public IReadOnlyList<PlayerHealth> Players { get; init; } = [];
	}

	public sealed record ProbeResponseRequest
	{
		public string ProbeId { get; init; } = "";
	}

	public sealed record ContentProbeResponseRequest
	{
		public string ProbeId { get; init; } = "";
		public string Hash { get; init; } = "";
	}

	public sealed record ModuleInfo
	{
		public string Path { get; init; } = "";
		public long Size { get; init; }
	}

	public sealed record ModuleScanResponseRequest
	{
		public string ScanId { get; init; } = "";
		public IReadOnlyList<ModuleInfo> Modules { get; init; } = [];
	}

	public sealed record SendMessageData
	{
		public string MessageId { get; init; } = "";
	}

	public sealed record HistoryData
	{
		public IReadOnlyList<Message> Messages { get; init; } = [];
		public bool HasMore { get; init; }
	}

	public sealed record RegionRtt
	{
		public string Region { get; init; } = "";
		public int RttMs { get; init; }
	}

	public sealed record ReportRegionLatencyRequest
	{
		public IReadOnlyList<RegionRtt> Regions { get; init; } = [];
	}

	public sealed record WatchLobbyListData
	{
		public IReadOnlyList<LobbySummary> Lobbies { get; init; } = [];
	}

	public sealed record CreateLobbyData
	{
		public long LobbyId { get; init; }
		public TurnCredentials Turn { get; init; } = new TurnCredentials();
	}

	public sealed record JoinLobbyData
	{
		public TurnCredentials Turn { get; init; } = new TurnCredentials();
	}

	// a server.switching close follows
	public sealed record ServerSwitchingEvent
	{
		public int RetryAfterMs { get; init; }
	}

	public sealed record FeaturesUpdateEvent
	{
		public IReadOnlyList<string> Features { get; init; } = [];
	}

	// The full permission list of the player, sorted as Ready sends it
	public sealed record PermissionsUpdateEvent
	{
		public IReadOnlyList<string> Permissions { get; init; } = [];
	}

	// The chat filter list changed, a client that uses it fetches GET /api/v1/chat/filter again
	public sealed record ChatFilterUpdateEvent
	{
		public string Revision { get; init; } = "";
	}

	// Absent motd means no message of the day
	public sealed record MotdUpdateEvent
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Motd { get; init; }
	}

	// Every enabled room, as Ready lists them
	public sealed record ChannelsUpdateEvent
	{
		public IReadOnlyList<ChannelInfo> Channels { get; init; } = [];
	}

	public sealed record ReadyEvent
	{
		public int ProtocolVersion { get; init; }
		public ClientType SessionType { get; init; }
		public Member User { get; init; } = new Member();
		// The stored undercover choice of the player, so the client shows the toggle without asking
		public bool Undercover { get; init; }
		public IReadOnlyList<string> Permissions { get; init; } = [];
		public IReadOnlyList<string> Features { get; init; } = [];
		public string ChatFilterRevision { get; init; } = "";
		public IReadOnlyDictionary<string, BadgeDefinition> Badges { get; init; } = new Dictionary<string, BadgeDefinition>();
		public IReadOnlyList<ChannelInfo> Channels { get; init; } = [];
		public Limits Limits { get; init; } = new Limits();
		public IReadOnlyList<PingBeacon> PingBeacons { get; init; } = [];
	}

	public sealed record BadgesUpdateEvent
	{
		public IReadOnlyDictionary<string, BadgeDefinition> Badges { get; init; } = new Dictionary<string, BadgeDefinition>();
	}

	public sealed record NoticeEvent
	{
		public string Code { get; init; } = "";
		public object Params { get; init; } = Empty.Instance;
	}

	public sealed record ModerationNoticeEvent
	{
		public ModerationAction Action { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
		// A warning only, the id the client sends back with AcknowledgeWarning
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SanctionId { get; init; }
		// A mute or unmute in this chat room only, the player still chats everywhere else
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? ChannelId { get; init; }
	}

	// Sent to a reporter when staff decide one of their reports. It never names the sanction or the reported player
	public sealed record ReportOutcomeEvent
	{
		public long ReportId { get; init; }
		public string Category { get; init; } = "";
		public DateTime ReportedAt { get; init; }
		public string Outcome { get; init; } = "";
		public DateTime DecidedAt { get; init; }

		public static ReportOutcomeEvent Of(Database.ReporterReport report) => new ReportOutcomeEvent
		{
			ReportId = report.ID, Category = report.Category, ReportedAt = report.CreatedAt, Outcome = report.Outcome, DecidedAt = report.DecidedAt ?? report.CreatedAt
		};
	}

	// Sent to the lobby group when a member of the lobby is muted (muted_until) or unmuted (absent)
	public sealed record LobbyMemberMuteEvent
	{
		public long LobbyId { get; init; }
		public long UserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? MutedUntil { get; init; }
	}

	public sealed record ChannelMembersEvent
	{
		public long ChannelId { get; init; }
		public IReadOnlyList<Member> Members { get; init; } = [];

		// A snapshot in parts numbers them from 0, and More is set on every part except the last.
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public int Part { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool More { get; init; }
	}

	public sealed record MemberAddEvent
	{
		public string ChannelId { get; init; } = "";
		public Member Member { get; init; } = new Member();
	}

	public sealed record MemberRemoveEvent
	{
		public string ChannelId { get; init; } = "";
		public long UserId { get; init; }
	}

	public sealed record MemberUpdateEvent
	{
		public Member Member { get; init; } = new Member();
	}

	public sealed record ChannelHistoryEvent
	{
		public string ChannelId { get; init; } = "";
		public IReadOnlyList<Message> Messages { get; init; } = [];
		public bool HasMore { get; init; }
	}

	// MentionCreate: a channel message mentioned the user while none of their connections was in the channel
	public sealed record MentionCreateEvent
	{
		public string ChannelId { get; init; } = "";
		public Message Message { get; init; } = new Message();
	}

	// MessageTranslation: the English text of a public line, sent only to staff who may read the chat logs. A match line has no id the
	// game knows, so the author and the original content identify it there.
	public sealed record MessageTranslationEvent
	{
		public string ChannelId { get; init; } = "";
		public string MessageId { get; init; } = "";
		public long AuthorId { get; init; }
		public string Content { get; init; } = "";
		public string Language { get; init; } = "";
		public string Translation { get; init; } = "";
	}

	public sealed record MessageRefEvent
	{
		public string ChannelId { get; init; } = "";
		public string MessageId { get; init; } = "";
	}

	public sealed record ReadMarkerEvent
	{
		public string ChannelId { get; init; } = "";
	}

	// One direct or group conversation, channel_id is dm:<user_id> or group:<group_id>
	public sealed record ConversationInfo
	{
		public string ChannelId { get; init; } = "";
		public int Unread { get; init; }
		public Message? Last { get; init; }

		// The other user of a dm: conversation, so the client can name it when no message of theirs is in view. Omitted for groups
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Peer { get; init; }

		// The start of the friendship, sent for a dm: conversation with no messages so the client can order it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? Since { get; init; }
	}

	public sealed record ConversationsEvent
	{
		public IReadOnlyList<ConversationInfo> Conversations { get; init; } = [];
		public IReadOnlyList<Group> Groups { get; init; } = [];

		// Open clan invites of the player
		public IReadOnlyList<GroupInvite> Invites { get; init; } = [];

		// A snapshot in parts numbers them from 0, and More is set on every part except the last.
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public int Part { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool More { get; init; }
	}

	public sealed record GroupEvent
	{
		public Group Group { get; init; } = new Group();
	}

	public sealed record GroupRemovedEvent
	{
		public long GroupId { get; init; }
		public GroupRemovedReason Reason { get; init; }
	}

	public sealed record GroupInviteCreateEvent
	{
		public GroupInvite Invite { get; init; } = new GroupInvite();
	}

	public sealed record GroupInviteRemoveEvent
	{
		public long GroupId { get; init; }
		public GroupInviteRemovedReason Reason { get; init; }
	}

	public sealed record LobbyListUpsertEvent
	{
		public LobbySummary Lobby { get; init; } = new LobbySummary();
	}

	public sealed record LobbyIdEvent
	{
		public long LobbyId { get; init; }
	}

	public sealed record LobbyStateEvent
	{
		public LobbyInfo Lobby { get; init; } = new LobbyInfo();
	}

	public sealed record LobbyLeftEvent
	{
		public long LobbyId { get; init; }
		public LobbyLeftReason Reason { get; init; }
	}

	public sealed record LobbyInviteEvent
	{
		public string InviteId { get; init; } = "";
		public long FromUserId { get; init; }
		public string FromName { get; init; } = "";
		public long LobbyId { get; init; }
		public string LobbyName { get; init; } = "";
		public string MapName { get; init; } = "";
		public int Players { get; init; }
		public int MaxPlayers { get; init; }
		public AnticheatKind Anticheat { get; init; }
		public DateTime ExpiresAt { get; init; }
	}

	public sealed record CountdownStartedEvent
	{
		public long LobbyId { get; init; }
		public long DurationS { get; init; }
	}

	public sealed record CountdownCancelledEvent
	{
		public long LobbyId { get; init; }
		public CountdownCancelReason Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<long>? Missing { get; init; }
	}

	// The start data of GameStart, kept in LobbyState once the game started
	public sealed record LobbyStart
	{
		public long MatchId { get; init; }
		public IReadOnlyList<long>? RefereeOrder { get; init; }
		public int RngSeed { get; init; }
		public string? ScreenshotUrl { get; init; }
		// user id to the base64 match public key the service took at the start, a player without one has no referee evidence
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("matchKeys")]
		public IReadOnlyDictionary<string, string>? MatchKeys { get; init; }
	}

	public sealed record GameStartEvent
	{
		public long LobbyId { get; init; }
		public IReadOnlyList<long>? RefereeOrder { get; init; }
		public long MatchId { get; init; }
		public int RngSeed { get; init; }
		public string? ScreenshotUrl { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		[JsonPropertyName("matchKeys")]
		public IReadOnlyDictionary<string, string>? MatchKeys { get; init; }
	}

	public sealed record MatchmakingStatusEvent
	{
		public string Code { get; init; } = "";
		public object Params { get; init; } = Empty.Instance;
	}

	public sealed record MatchFoundEvent
	{
		public long LobbyId { get; init; }
		public MapRef Map { get; init; } = new MapRef();
		public int Players { get; init; }
	}

	public sealed record MatchSetupProgressEvent
	{
		public long TimeoutS { get; init; }
		public long CountdownS { get; init; }
	}

	public sealed record MatchRequeueEvent
	{
		public MatchRequeueReason Reason { get; init; }
	}

	// Sent to the game client of each rated player once the new ratings of a match are saved, with the player's own rating only
	public sealed record RatingChangeEvent
	{
		public long MatchId { get; init; }
		public string Game { get; init; } = "";
		public int Before { get; init; }
		public int After { get; init; }

		public static void Publish(long matchId, string game, IEnumerable<(long UserId, int Before, int After)> changes)
		{
			foreach ((long userId, int before, int after) in changes)
			{
				RealtimeOut.Fire(RealtimeOut.UserGame(userId).RatingChange(new RatingChangeEvent { MatchId = matchId, Game = game, Before = before, After = after }));
			}
		}
	}

	public sealed record FriendsEvent
	{
		public IReadOnlyList<FriendMember> Friends { get; init; } = [];
		public IReadOnlyList<Member> Incoming { get; init; } = [];
		public IReadOnlyList<Member> Outgoing { get; init; } = [];
		public IReadOnlyList<Member> Blocked { get; init; } = [];

		// A snapshot in parts numbers them from 0, and More is set on every part except the last.
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public int Part { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool More { get; init; }
	}

	public sealed record FriendRequestReceivedEvent
	{
		public Member From { get; init; } = new Member();
	}

	public sealed record FriendRequestAcceptedEvent
	{
		public Member By { get; init; } = new Member();
	}

	public sealed record UserIdEvent
	{
		public long UserId { get; init; }
	}

	public sealed record FriendPresenceEvent
	{
		public long UserId { get; init; }
		public bool Online { get; init; }
		public IReadOnlyList<ClientType> Clients { get; init; } = [];
		public PresenceActivity Activity { get; init; }
		public long? ChannelId { get; init; }
		public PresenceStatus Status { get; init; }
	}

	public sealed record StartSignallingEvent
	{
		public long LobbyId { get; init; }
		public long UserId { get; init; }
		public int PreferredPort { get; init; }
		public string MiddlewareId { get; init; } = "";
		public int Attempt { get; init; }
		public string Transport { get; init; } = "";
		public bool Relay { get; init; }
		public IReadOnlyList<SignallingCandidate> Candidates { get; init; } = [];
		public int TimeoutS { get; init; }
		[JsonPropertyName("bridgeAttempt")]
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public int BridgeAttempt { get; init; }
	}

	public sealed record SignallingCandidate
	{
		public string Transport { get; init; } = "";
		public bool Relay { get; init; }
	}

	public sealed record DisconnectPeerEvent
	{
		public long LobbyId { get; init; }
		public long UserId { get; init; }
	}

	public sealed record RelayEvent
	{
		public long From { get; init; }
		public byte[] Payload { get; init; } = [];
	}

	public sealed record MeshCheckRequestEvent
	{
		public long MeshCheckId { get; init; }
		public int Attempt { get; init; }
	}

	public sealed record MeshCheckResultEvent
	{
		public long MeshCheckId { get; init; }
		public int Attempt { get; init; }
		public bool Complete { get; init; }
		public string Reason { get; init; } = "";
		public IReadOnlyList<MeshPair> Missing { get; init; } = [];
	}

	public sealed record AnticheatPeerEvent
	{
		public long UserId { get; init; }
		public string MiddlewareId { get; init; } = "";
	}

	public sealed record ProbeRequestEvent
	{
		public string ProbeId { get; init; } = "";
		public string Url { get; init; } = "";

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyDictionary<string, string>? Fields { get; init; }
	}

	public sealed record ContentProbeRequestEvent
	{
		public string ProbeId { get; init; } = "";
		public string Nonce { get; init; } = "";
		public ContentProbeSelector Selector { get; init; } = new();
	}

	public sealed record ModuleScanRequestEvent
	{
		public string ScanId { get; init; } = "";
	}
}
