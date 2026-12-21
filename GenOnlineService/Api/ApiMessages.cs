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

namespace GenOnlineService.Api
{
	using GenOnlineService.Contracts;

	[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
	public sealed class ApiFixtureAttribute : Attribute
	{
		public ApiFixtureAttribute(string name)
		{
			Name = name;
		}

		public string Name { get; }
	}

	public enum SanctionType { Kick, Mute, Ban, Warn, RoomMute }

	[ApiFixture("error.response")]
	public sealed record ApiError
	{
		public string Error { get; init; } = "";
		public object Params { get; init; } = Empty.Instance;
	}

	[ApiFixture("post-me-friend_requests.request")]
	public sealed record FriendRequestRequest
	{
		public long UserId { get; init; }
	}

	[ApiFixture("get-me-friends.response")]
	public sealed record FriendsResponse
	{
		public IReadOnlyList<FriendMember> Friends { get; init; } = [];
		public IReadOnlyList<Member> Incoming { get; init; } = [];
		public IReadOnlyList<Member> Outgoing { get; init; } = [];
	}

	[ApiFixture("get-me-blocks.response")]
	public sealed record BlocksResponse
	{
		public IReadOnlyList<Member> Blocked { get; init; } = [];
	}

	[ApiFixture("post-groups.request")]
	public sealed record CreateGroupRequest
	{
		// Left out is a friend group chat
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public GroupKind? Kind { get; init; }
		public IReadOnlyList<long> UserIds { get; init; } = [];
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Name { get; init; }

		// Clans only
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Description { get; init; }

		// Staff groups only: the roles whose holders are part of the audience
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<string>? Roles { get; init; }
	}

	[ApiFixture("post-groups.response")]
	public sealed record CreateGroupResponse
	{
		public long GroupId { get; init; }
	}

	[ApiFixture("post-groups-members.request")]
	[ApiFixture("post-groups-invites.request")]
	public sealed record AddGroupMembersRequest
	{
		public IReadOnlyList<long> UserIds { get; init; } = [];
	}

	// The name is required, null clears it
	[ApiFixture("patch-groups.request")]
	public sealed record RenameGroupRequest
	{
		public Optional<string?> Name { get; init; }
	}

	// A missing field keeps the stored value, an empty or null description clears it
	[ApiFixture("patch-groups-clan.request")]
	public sealed record UpdateClanRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Name { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public Optional<string?> Description { get; init; }
	}

	// Only member and officer are accepted, the owner changes through a transfer
	[ApiFixture("put-groups-members-rank.request")]
	public sealed record SetRankRequest
	{
		public GroupRank? Rank { get; init; }
	}

	[ApiFixture("put-groups-owner.request")]
	public sealed record TransferOwnerRequest
	{
		public long UserId { get; init; }
	}

	[ApiFixture("put-groups-member-limit.request")]
	public sealed record MemberLimitRequest
	{
		public int? MemberLimit { get; init; }
	}

	[ApiFixture("put-groups-roles.request")]
	public sealed record SetGroupRolesRequest
	{
		public IReadOnlyList<string> Roles { get; init; } = [];
	}

	[ApiFixture("post-players-sanctions.request")]
	public sealed record CreateSanctionRequest
	{
		public SanctionType? Type { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? DurationS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		// A ban only. Device keys as the staff inspection shows them, of this player or another: a new account with one of them is banned at sign-in
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string[]? Devices { get; init; }
		// A ban only: these addresses refuse the game sign-in of an account made after the block started, for AddressBlockS (at most 7 days)
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string[]? BlockedAddresses { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? AddressBlockS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public SanctionContext? Context { get; init; }

		// The offence picked from the list, whose text is the reason when none is given, and the step of its ladder the staff member saw
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? OffenceId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Suggested { get; init; }

		// The chat room of a room mute, refused with any other type
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? RoomId { get; init; }
	}

	// Where the staff member took a kick, mute or ban, with at most one of the three set, and the public line goes there while the staff member is still there
	public sealed record SanctionContext
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? ChannelId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? LobbyId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? MatchId { get; init; }
	}

	[ApiFixture("post-players-sanctions.response")]
	public sealed record CreateSanctionResponse
	{
		public long SanctionId { get; init; }
	}

	public sealed record HoldEvidenceRequest
	{
		public long? MatchId { get; init; }
	}

	// Screenshots past their 90 days are already gone
	public sealed record HoldEvidenceResponse
	{
		public IReadOnlyList<string> Held { get; init; } = [];
		public int Missing { get; init; }
	}

	// created_by is null when a tool or a sign-in provider created the sanction
	public sealed record SanctionInfo
	{
		public long Id { get; init; }
		public SanctionType Type { get; init; }
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime? LiftedAt { get; init; }
		public Member? CreatedBy { get; init; }
		// The mute this ban replaced when a mute was escalated
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? ReplacesId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? OffenceId { get; init; }
		// A room mute only, the chat room it holds in
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? RoomId { get; init; }
		// A warning only, when the player closed it in the game
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? AcknowledgedAt { get; init; }
		// A ban with device targets
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Hardware { get; init; }
		// A ban with an address block that has not ended
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool AddressBlock { get; init; }
	}

	[ApiFixture("get-players-sanctions.response")]
	public sealed record SanctionsResponse
	{
		public IReadOnlyList<SanctionInfo> Sanctions { get; init; } = [];
	}

	// A device (kind, fingerprint and key as the devices tab shows them) or an address a ban covers
	public sealed record SanctionTargetInfo
	{
		public long Id { get; init; }
		public long SanctionId { get; init; }
		public string Kind { get; init; } = String.Empty;
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Fingerprint { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Key { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Ip { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
		public DateTime CreatedAt { get; init; }
		// The banned player, in the device lookup only
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Player { get; init; }
	}

	public sealed record SanctionTargetsResponse
	{
		public IReadOnlyList<SanctionTargetInfo> Targets { get; init; } = [];
	}

	// Changes the end, the reason the player reads, or both. Permanent removes the end of a ban and excludes expires_at.
	public sealed record EditSanctionRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? Permanent { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		public string? ChangeReason { get; init; }
	}

	// Replaces an active mute with a ban. Permanent gives the ban no end and excludes duration_s.
	public sealed record EscalateSanctionRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? DurationS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? Permanent { get; init; }
		public string? Reason { get; init; }
		public string? ChangeReason { get; init; }
	}

	// A warning, mute or ban of the player and linked accounts in one step, user_ids naming each account, the player included when chosen
	public sealed record CreateLinkedSanctionsRequest
	{
		public long[]? UserIds { get; init; }
		public SanctionType? Type { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? DurationS { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? OffenceId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? Suggested { get; init; }
	}

	public sealed record CreateLinkedSanctionsResponse
	{
		public Guid GroupId { get; init; }
		public LinkedSanctionResult[] Results { get; init; } = [];
	}

	// The sanction of one account, or the error code that stopped it after the group was checked
	public sealed record LinkedSanctionResult
	{
		public long UserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SanctionId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Error { get; init; }
	}

	[ApiFixture("delete-sanctions.request")]
	[ApiFixture("delete-messages.request")]
	public sealed record ReasonRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
	}

	// remove_hardware only for a ban: the player's own machine ids, volume serials and MACs leave every active ban of another
	// account too, so a ban that evasion carried onto an alt no longer bans the player at the next sign-in. Those bans stay, and
	// the player's other active bans keep their devices. It needs a reason, like removing a device from a ban.
	public sealed record LiftSanctionRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? RemoveHardware { get; init; }
	}

	// Exactly one of message_id and user_id
	[ApiFixture("post-reports.request")]
	public sealed record CreateReportRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? MessageId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? UserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }

		// A message report is chat, a player report defaults to other (PlayerReportCategories)
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Category { get; init; }

		// A player report may name a match both players played or a lobby both were in; a message report takes both from the message
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? MatchId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? LobbyId { get; init; }
	}

	[ApiFixture("post-reports.response")]
	public sealed record CreateReportResponse
	{
		public long ReportId { get; init; }
	}

	[ApiFixture("post-players-account_support.request")]
	public sealed record AccountSupportRequest
	{
		public string? Reason { get; init; }
	}

	// Shown only in this answer
	[ApiFixture("post-players-password_reset.response")]
	public sealed record PasswordResetResponse
	{
		public string Password { get; init; } = String.Empty;
	}

	public sealed record ResetNameRequest
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
	}

	[ApiFixture("patch-players.request")]
	public sealed record RenamePlayerRequest
	{
		public string? Name { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
	}

	[ApiFixture("patch-me.request")]
	public sealed record UpdateMeRequest
	{
		public string? Name { get; init; }
	}

	[ApiFixture("put-matches-results-me.request")]
	public sealed record MatchResultRequest
	{
		public bool Won { get; init; }
		public bool Desynced { get; init; }
		public int Side { get; init; }
		public int DurationS { get; init; }
		public MatchStats? Stats { get; init; }

		// Absent means true, so clients that never send it still get a stats URL
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? StatsFile { get; init; }
	}

	[ApiFixture("put-matches-results-me.response")]
	public sealed record MatchResultResponse
	{
		public string ScreenshotUrl { get; init; } = "";
		public string ReplayUrl { get; init; } = "";

		// Absent when stats uploads are off
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? StatsUrl { get; init; }

		// Form fields to send before the file when the URL is a form target, not a PUT URL
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyDictionary<string, string>? ScreenshotFields { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyDictionary<string, string>? ReplayFields { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyDictionary<string, string>? StatsFields { get; init; }

		// Present while the storage has no load screen of the caller, so a game whose GameStart URL stopped working still uploads it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? LoadscreenUrl { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyDictionary<string, string>? LoadscreenFields { get; init; }

		// When the upload URLs stop working, so the game can end an upload that would be refused anyway
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
	}

	// scope is everyone, allies or self, and recipient_user_ids are the other players of the match the line was shown to
	[ApiFixture("post-matches-chat.request")]
	public sealed record SendMatchChatRequest
	{
		public string? Text { get; init; }
		public string? Scope { get; init; }
		public IReadOnlyList<long>? RecipientUserIds { get; init; }
	}

	[ApiFixture("post-matches-chat.response")]
	public sealed record SendMatchChatResponse
	{
		public string MessageId { get; init; } = "";
	}

	// subject_user_id is the removed player or the player voted against, actor_user_id the voter, reason belongs to player_removed and local_api to the local_api type
	public sealed record MatchEventItem
	{
		public int? Seq { get; init; }
		public string? Type { get; init; }
		public long? Frame { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SubjectUserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? ActorUserId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public MatchEventLocalApi? LocalApi { get; init; }
	}

	// The local API use the reporter saw in one match, uses holds the call count per local_api permission name
	public sealed record MatchEventLocalApi
	{
		public long? PlayerS { get; init; }
		public long? ObserverS { get; init; }
		public long? MaxReaders { get; init; }
		public long? NotAllowed { get; init; }
		public IReadOnlyDictionary<string, long>? Uses { get; init; }
	}

	[ApiFixture("post-matches-events.request")]
	public sealed record MatchEventsRequest
	{
		public IReadOnlyList<MatchEventItem>? Events { get; init; }
	}

	[ApiFixture("post-feedback.request")]
	public sealed record FeedbackRequest
	{
		// FeedbackCategories, and FeedbackFactions where none is the default
		public string? Category { get; init; }
		public string? Faction { get; init; }
		public string? Description { get; init; }
		public string? ClientVersion { get; init; }

		// zerohour or generals
		public string? Game { get; init; }
		public long? ExeCrc { get; init; }
		public long? IniCrc { get; init; }

		// Sent in or after a match; frame only counts with a match
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? MatchId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Map { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Army { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? Frame { get; init; }
	}

	[ApiFixture("post-feedback.response")]
	public sealed record FeedbackResponse
	{
		public long FeedbackId { get; init; }
	}

	[ApiFixture("get-matchmaking-playlists.response")]
	public sealed record PlaylistsResponse
	{
		public IReadOnlyList<Playlist> Playlists { get; init; } = [];
	}

	// t_ms counts from the start of the attempt
	public sealed record ConnectionReportEvent
	{
		public string? State { get; init; }
		public long? TMs { get; init; }
	}

	[ApiFixture("post-lobbies-connection_reports.request")]
	public sealed record ConnectionReportRequest
	{
		public long? TargetUserId { get; init; }
		public string? Outcome { get; init; }
		public string? Transport { get; init; }
		public int? IpVersion { get; init; }
		public int? Attempt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<ConnectionReportEvent>? Events { get; init; }
	}
}
