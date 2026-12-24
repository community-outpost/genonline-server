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

namespace GenOnlineService.Portal.Client
{
	public static class PortalJson
	{
		public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
		{
			PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		};
	}

	public static class PortalRoutes
	{
		public const string Overview = "api/v1/admin/overview";
		public const string Appeals = "api/v1/appeals";
		public const string FeedbackReports = "api/v1/feedback_reports";
		public const string Cases = "api/v1/admin/cases";
		public const string AdminPlayers = "api/v1/admin/players";
		public const string Watchlist = "api/v1/admin/watchlist";
		public const string Lookup = "api/v1/admin/lookup";
		public const string Notices = "api/v1/admin/notices";
		public const string Players = "api/v1/players";
		public const string PlayerSearch = "api/v1/players/search";
		public const string Sanctions = "api/v1/sanctions";
		public const string Matches = "api/v1/matches";
		public const string AuditEvents = "api/v1/audit_events";
		public const string ServiceAccounts = "api/v1/service_accounts";
		public const string MatchSearch = "api/v1/matches/search";
		public const string Settings = "api/v1/application/settings";
		public const string Rooms = "api/v1/admin/rooms";
		public const string Offences = "api/v1/offences";
		public const string Announcements = "api/v1/announcements";
		public const string Messages = "api/v1/messages";
		public const string ChatLogs = "api/v1/admin/chat";
		public const string WebChat = "api/v1/admin/webchat";
		public const string StaffRealtime = "api/v1/admin/realtime";
		public const string StaffLobbies = "api/v1/admin/lobbies";
		public const string Lobbies = "api/v1/lobbies";
		public const string TextRules = "api/v1/text_rules";
		public const string StaffInvestigate = "api/v1/admin/investigate";
		public const string Flags = "api/v1/flags";
		public const string Playlists = "api/v1/admin/playlists";
		public const string Leaderboard = "api/v1/leaderboards/elo";
		public const string FlagRevisions = "api/v1/flags/revisions";
		public const string Rules = "api/v1/rules";
		public const string RuleMatches = "api/v1/rules/matches";
		public const string Roles = "api/v1/roles";
		public const string Permissions = "api/v1/permissions";
		public const string Clans = "api/v1/admin/clans";
		public const string Groups = "api/v1/groups";
		public const string SignIn = "session/sign_in";
		public const string SignOut = "session/sign_out";

		public const string AccountPage = "/profile";
		public const string LogoPath = "/portal/logo.svg";
		public const string AdminPages = "/admin";
		public const string OverviewPage = AdminPages;
		public const string AppealsPage = "/admin/appeals";
		public const string FeedbackPage = "/admin/feedback";
		public const string CasesPage = "/admin/cases";
		public const string InboxPage = "/admin/inbox";
		public const string CommunityPage = "/admin/community";
		public const string ModerationRulesPage = "/admin/moderation-rules";
		public const string WatchlistPage = "/admin/watchlist";
		public const string PlayersPage = "/admin/players";
		public const string MatchesPage = "/admin/matches";
		public const string AuditPage = "/admin/audit";
		public const string IntegrationsPage = "/admin/integrations";
		public const string ApiDocs = "/api/docs";
		public const string SettingsPage = "/admin/settings";
		public const string AnnouncementsPage = "/admin/announcements";
		public const string LivePage = "/admin/live";
		public const string LobbiesPage = "/admin/lobbies";
		public const string TextRulesPage = "/admin/text-rules";
		// The old address of the device search redirects to the Players search mode
		public const string InvestigatePage = "/admin/investigate";
		public const string PlayersByDevice = "/admin/players?by=device";
		public const string ChatLogsPage = "/admin/chat";
		public const string StaffChatPage = "/admin/staff-chat";
		public const string ConfigPage = "/admin/config";
		public const string ConfigReviewPage = "/admin/config/review";
		public const string PlaylistsPage = "/admin/playlists";
		public const string LeaderboardsPage = "/admin/leaderboards";
		public const string RulesPage = "/admin/rules";
		public const string RuleMatchesPage = "/admin/rule-hits";
		public const string RolesPage = "/admin/roles";
		public const string RoomsPage = "/admin/rooms";
		public const string OffencesPage = "/admin/offences";
		public const string ModeratorStatsPage = "/admin/moderation/stats";
		public const string ClansPage = "/admin/clans";
		public const string ModeratorStats = "api/v1/admin/moderation/stats";

		public static string PlayerPage(long id) => PlayersPage + "/" + id;

		// The public board route, a period other than all_time may carry the first day of that period
		public static string LeaderboardQuery(string game, string period, string? start) =>
			Leaderboard + "?game=" + Uri.EscapeDataString(game) + (period == "all_time" ? "" : "&period=" + Uri.EscapeDataString(period) + (String.IsNullOrEmpty(start) ? "" : "&start=" + Uri.EscapeDataString(start)));

		public static string PlayerCasePage(long userID) => CasesPage + "/player/" + userID;

		// The list query travels in the query string so that the case page can open the next row of the same queue and Back lands on the same view
		public static string PlayerCasePage(long userID, string? kind, string? claimed, string? escalated = null, int page = 1, int size = 0) => PlayerCasePage(userID) + FilterQuery(kind, claimed, escalated, page, size);

		// The inbox lists one kind of work at a time: cases, escalated, appeals or hits
		public static string InboxOf(string type) => InboxPage + "?type=" + type;

		public static string CasesQueue(string? kind, string? claimed, string? escalated = null, int page = 1, int size = 0) => InboxOf("cases") + FilterQuery(kind, claimed, escalated, page, size).Replace('?', '&');

		// The next case is one nobody holds, except when the queue lists the cases the caller holds
		public static string NextClaimed(string? claimed) => claimed == "mine" ? "mine" : "unclaimed";

		private static string FilterQuery(string? kind, string? claimed, string? escalated, int page, int size)
		{
			List<string> parts = [];
			if (!String.IsNullOrEmpty(kind))
			{
				parts.Add("kind=" + Uri.EscapeDataString(kind));
			}
			if (claimed is "mine" or "unclaimed")
			{
				parts.Add("claimed=" + claimed);
			}
			if (escalated == "only")
			{
				parts.Add("escalated=only");
			}
			if (page > 1)
			{
				parts.Add("page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture));
			}
			if (size > 0 && size != PortalGrid.PageSize)
			{
				parts.Add("size=" + size.ToString(System.Globalization.CultureInfo.InvariantCulture));
			}
			return parts.Count == 0 ? "" : "?" + String.Join("&", parts);
		}
		public static string DecidedCasePage(long caseID) => CasesPage + "/" + caseID;

		public static string RulePage(long id) => RulesPage + "/" + id;

		public static string RolePage(string name) => RolesPage + "/" + Uri.EscapeDataString(name);

		public static string RuleMatchesOf(long id) => RuleMatchesPage + "?rule=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

		public static string RuleMatchesOfPlayer(long id) => RuleMatchesPage + "?player=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "&review=all";

		public static string PlayerTab(long id, string tab) => PlayerPage(id) + "?tab=" + tab;

		public static string PlayersSearch(string term) => PlayersPage + "?q=" + Uri.EscapeDataString(term);

		public static string MatchPage(long id) => MatchesPage + "/" + id;

		public static string FeedbackReportPage(long id) => FeedbackPage + "/" + id;

		public static string IntegrationPage(long id) => IntegrationsPage + "/" + id;

		public static string ClanPage(long id) => ClansPage + "/" + id;

		public static string LobbyPage(long id) => LobbiesPage + "/" + id;

		public static string MatchesOf(long player) => MatchesPage + "?player=" + player.ToString(System.Globalization.CultureInfo.InvariantCulture);

		public static string AuditOf(long target) => AuditPage + "?target=" + target;

		public static string StaffChatOf(string conversation) => StaffChatPage + "?conversation=" + Uri.EscapeDataString(conversation);

		public static string ChatLogsOf(string conversation) => ChatLogsPage + "?conversation=" + Uri.EscapeDataString(conversation);

		public static string ChatLogsOfPlayer(long player, DateTime? from = null) => ChatLogsPage + "?player=" + player.ToString(System.Globalization.CultureInfo.InvariantCulture)
			+ (from is DateTime day ? "&from=" + PortalText.Day(day) : "");

		public static string PlayerToMute(long id) => PlayerPage(id) + "?action=mute";

		public static string InvestigateOf(string kind, string value) => PlayersByDevice + "&kind=" + Uri.EscapeDataString(kind) + "&value=" + Uri.EscapeDataString(value);

		public static string InvestigateDevice(string kind, string key) => PlayersByDevice + "&kind=" + Uri.EscapeDataString(kind) + "&key=" + Uri.EscapeDataString(key);
	}

	public static class PortalIntegrationPermissions
	{
		public const string Machine = "machine";

		public static readonly IReadOnlyList<string> Privileged = ["ops.database", "users.revoke"];

		public static bool IsPrivileged(string permission) => Privileged.Contains(permission);

		// What the signed-in staff member may still grant to an integration holding `held`, machine permissions first
		public static PortalIntegrationPermission[] Grantable(IEnumerable<PortalIntegrationPermission> catalog, IReadOnlyCollection<string> held) =>
			catalog.Where(p => p.Grantable && !held.Contains(p.Name)).OrderBy(p => p.Kind == Machine ? 0 : 1).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
	}

	// One permission an integration may hold; Grantable is the server's answer for the signed-in staff member
	public sealed record PortalIntegrationPermission
	{
		public string Name { get; init; } = "";
		public string Kind { get; init; } = "";
		public bool Privileged { get; init; }
		public bool Grantable { get; init; }
	}

	public sealed record PortalIntegrationPermissionPage
	{
		public IReadOnlyList<PortalIntegrationPermission> Permissions { get; init; } = [];
		// admins only grant and remove an integration's permissions
		public bool MayManage { get; init; }
	}

	public static class PortalAuditActions
	{
		// An action in words for the filter and the log; an action without words shows as stored
		public static string LabelOf(string action) => action switch
		{
			"role_grant" => "Role granted",
			"appeal_open" => "Appeal opened",
			"appeal_decide" => "Appeal decided",
			"role_create" => "Role created",
			"role_update" => "Role changed",
			"role_delete" => "Role deleted",
			"role_reorder" => "Roles reordered",
			"role_revoke" => "Role revoked",
			"kick" => "Kick",
			"warn" => "Warning",
			"mute" => "Mute",
			"unmute" => "Mute lifted",
			"room_mute" => "Room mute",
			"room_unmute" => "Room mute lifted",
			"ban" => "Ban",
			"unban" => "Ban lifted",
			"rename" => "Rename",
			"name_reset" => "Name reset",
			"message_delete" => "Message deleted",
			"message_lookup" => "Message looked up",
			"chat_log_view" => "Chat log read",
			"staff_message" => "Staff message",
			"report_view" => "Report viewed",
			"report_close" => "Report closed",
			"case_view" => "Case opened",
			"case_close" => "Case closed",
			"case_takeover" => "Case claim taken over",
			"case_escalate" => "Case escalated",
			"case_return" => "Escalated case handed back",
			"player_note_add" => "Player note added",
			"player_note_delete" => "Player note removed",
			"player_watch" => "Player watched",
			"player_unwatch" => "Player unwatched",
			"discord_bot_link" => "Discord bot linked",
			"discord_bot_unlink" => "Discord bot unlinked",
			"sanction_evidence" => "Evidence kept",
			"case_media_add" => "Case media added",
			"case_media_delete" => "Case media removed",
			"case_media_link" => "Case media linked to a signal",
			"case_media_view" => "Case media listed",
			"player_inspect" => "Personal data read",
			"device_reveal" => "Device values revealed",
			"connection_lookup" => "Connections looked up",
			"anticheat_review" => "Anti-cheat row reviewed",
			"announcement" => "Announcement",
			"setting_update" => "Setting changed",
			"room_create" => "Chat room added",
			"room_update" => "Chat room changed",
			"room_moderation" => "Chat room slow mode or lock",
			"room_clear" => "Chat room cleared",
			"lobby_kick" => "Removed from a lobby",
			"lobby_close" => "Lobby closed",
			"token_mint" => "Token created",
			"token_rotate" => "Token rotated",
			"token_revoke" => "Token revoked",
			"sa_create" => "Service account created",
			"sa_grant" => "Service account granted",
			"sa_revoke" => "Service account revoked",
			"sa_member_add" => "Player linked to integration",
			"sa_member_remove" => "Player unlinked from integration",
			"sa_disable" => "Service account disabled",
			"sa_enable" => "Service account enabled",
			"password_reset" => "Password reset",
			"two_factor_reset" => "Two-factor reset",
			"revoke_sessions" => "Signed out everywhere",
			"revoke_client_sessions" => "Client sessions revoked",
			"client_add" => "Client added",
			"client_update" => "Client changed",
			"client_disable" => "Client disabled",
			"sa_delete" => "Integration deleted",
			"sa_update" => "Service account changed",
			"text_term_add" => "Word added",
			"text_term_update" => "Word changed",
			"text_term_remove" => "Word removed",
			"text_exception_add" => "Exception added",
			"text_exception_remove" => "Exception removed",
			"text_rules_seed" => "Word lists imported",
			"investigate_search" => "Investigation search",
			"flag_create" => "Config field added",
			"flag_update" => "Config field changed",
			"flag_archive" => "Config field archived",
			"flag_restore" => "Config field restored",
			"flags_publish" => "Game config published",
			"flags_rollback" => "Game config rolled back",
			"flags_import" => "Game config imported",
			"flags_reset" => "Game config draft reset",
			"playlist_create" => "Playlist added",
			"playlist_update" => "Playlist changed",
			"playlist_delete" => "Playlist deleted",
			"playlist_map_change" => "Playlist maps changed",
			"rule_create" => "Automated rule added",
			"rule_version" => "Automated rule saved",
			"rule_update" => "Automated rule changed",
			"rule_archive" => "Automated rule archived",
			"rule_delete" => "Automated rule deleted",
			"sanction_delete" => "Sanction deleted",
			"sanction_edit" => "Sanction edited",
			"sanction_escalate" => "Mute escalated to a ban",
			"sanction_target_remove" => "Device or address removed from a ban",
			"offence_create" => "Offence added",
			"offence_update" => "Offence changed",
			"offence_reorder" => "Offences reordered",
			"offence_delete" => "Offence deleted",
			"rule_restore" => "Automated rule restored",
			"rule_breaker" => "Automated rule fell back to Review",
			"rule_match_review" => "Rule hit reviewed",
			"rule_preview" => "Automated rule previewed",
			"rule_sweep_start" => "Automated rule sweep started",
			"rule_sweep_cancel" => "Automated rule sweep cancelled",
			"group_create" => "Group created",
			"group_update" => "Group changed",
			"group_disband" => "Group disbanded",
			"group_member_add" => "Group member added",
			"group_member_remove" => "Group member removed",
			"group_rank" => "Group rank changed",
			"group_transfer" => "Group ownership transferred",
			"group_invite" => "Group invite sent",
			"group_invite_revoke" => "Group invite withdrawn",
			"group_invite_decline" => "Group invite declined",
			"group_invite_expire" => "Group invite expired",
			_ => action
		};

		public static readonly IReadOnlyList<string> All =
		[
			"appeal_open", "appeal_decide", "role_grant", "role_revoke", "role_create", "role_update", "role_delete", "role_reorder", "kick", "warn", "mute", "unmute", "room_mute", "room_unmute", "ban", "unban", "rename", "name_reset",
			"message_delete", "message_lookup", "chat_log_view", "staff_message", "report_view", "report_close", "case_view", "case_close", "case_takeover", "case_escalate", "case_return", "player_note_add", "player_note_delete", "player_watch", "player_unwatch", "discord_bot_link", "discord_bot_unlink", "sanction_evidence", "case_media_add", "case_media_delete", "case_media_link", "case_media_view", "player_inspect",
			"device_reveal", "connection_lookup", "anticheat_review", "announcement", "setting_update", "room_create", "room_update", "room_moderation", "room_clear", "lobby_kick", "lobby_close", "token_mint", "token_rotate",
			"token_revoke", "sa_create", "sa_update", "sa_grant", "sa_revoke", "sa_member_add", "sa_member_remove", "sa_disable", "sa_enable", "password_reset",
			"two_factor_reset", "revoke_sessions", "revoke_client_sessions", "client_add", "client_update", "client_disable", "sa_delete", "text_term_add", "text_term_update",
			"text_term_remove", "text_exception_add", "text_exception_remove", "text_rules_seed", "investigate_search", "flag_create", "flag_update", "flag_archive", "flag_restore", "flags_publish", "flags_rollback", "flags_import", "flags_reset",
			"playlist_create", "playlist_update", "playlist_delete", "playlist_map_change",
			"rule_create", "rule_version", "rule_update", "rule_archive", "rule_restore", "rule_breaker", "rule_match_review", "rule_preview", "rule_sweep_start", "rule_sweep_cancel", "rule_delete", "sanction_delete", "sanction_edit", "sanction_escalate", "sanction_target_remove",
			"offence_create", "offence_update", "offence_reorder", "offence_delete",
			"group_create", "group_update", "group_disband", "group_member_add", "group_member_remove", "group_rank", "group_transfer", "group_invite", "group_invite_revoke", "group_invite_decline", "group_invite_expire"
		];
	}

	public sealed record PortalReviewList(string Kind, string Title, string ShortTitle, string Description)
	{
		public static readonly IReadOnlyList<PortalReviewList> All =
		[
			new PortalReviewList("modules", "Unrecognized modules", "Modules", "Modules a game client loaded that are not on the allow list."),
			new PortalReviewList("probes", "Suspicious probes", "Probes", "Missing or malformed answers to an anti-cheat probe inside a match."),
			new PortalReviewList("devices", "Suspicious device ids", "Device ids", "Sign-ins with a device value that lacks the marker of a genuine client."),
			new PortalReviewList("illegal_requests", "Illegal requests", "Requests", "Lobby and match requests a genuine client never sends in that state, such as a colour change while the match runs."),
			new PortalReviewList("eac", "Easy Anti-Cheat", "EAC", "Easy Anti-Cheat decisions and integrity violations that game clients reported for a player."),
			new PortalReviewList("epic", "Epic verified sanctions", "Epic", "Active sanctions that the Epic Sanctions Web API returned for the linked Epic account of a player.")
		];

		public static PortalReviewList? Find(string? kind) => All.FirstOrDefault(list => list.Kind == kind);

		public static string IconOf(string kind) => kind switch
		{
			"modules" => "puzzle",
			"probes" => "radar",
			"eac" => "shield-alert",
			"epic" => "badge-check",
			_ => "fingerprint-pattern"
		};
	}

	public sealed record PortalQueue
	{
		public string Kind { get; init; } = "";
		public int Waiting { get; init; }
	}

	public sealed record PortalOverviewSanction
	{
		public long Id { get; init; }
		public string Type { get; init; } = "";
		public PortalMember Player { get; init; } = new PortalMember();
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime? LiftedAt { get; init; }
		public PortalMember? CreatedBy { get; init; }
		public bool Active { get; init; }
	}

	// the anti-cheat and rule kinds of Waiting are left out for staff without anticheat.review
	public sealed record PortalLiveCounts
	{
		public int PlayersToReview { get; init; }
		public int OpenAppeals { get; init; }
		public int Escalated { get; init; }
		public int UnseenNotices { get; init; }
		public int UnreadChat { get; init; }
	}

	public sealed record PortalOverview
	{
		public int PlayersOnline { get; init; }
		public int LobbiesOpen { get; init; }
		public int MatchesToday { get; init; }
		public int PlayersToReview { get; init; }
		public IReadOnlyList<PortalQueue> Waiting { get; init; } = [];
		public int OpenAppeals { get; init; }
		public IReadOnlyList<PortalCaseRow> NextCases { get; init; } = [];
		public IReadOnlyList<PortalOverviewSanction> RecentSanctions { get; init; } = [];
	}

	public sealed record PortalSessionInfo
	{
		public long UserId { get; init; }
		public string DisplayName { get; init; } = "";
		public string? Tag { get; init; }
		public IReadOnlyList<string> Roles { get; init; } = [];
		public IReadOnlyList<string> Permissions { get; init; } = [];
		public bool Staff { get; init; }
		// from the page's own csrf meta tags, not from the session JSON
		[JsonIgnore]
		public string CsrfHeader { get; init; } = "";
		[JsonIgnore]
		public string CsrfToken { get; init; } = "";

		[JsonIgnore]
		public string FullName => Tag == null ? DisplayName : DisplayName + "#" + Tag;

		public bool Can(string permission) => Permissions.Contains(permission);

		// Any permission of the list or PermissionGroups entry, as the service's [RequirePermission] checks it
		public bool CanAny(params string[] permissionsOrGroups) => PermissionGroups.Expand(permissionsOrGroups).Any(Can);
	}

	public sealed record PortalMember
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalAppeal
	{
		public long Id { get; init; }
		public long SanctionId { get; init; }
		public PortalMember Player { get; init; } = new PortalMember();
		public string Status { get; init; } = "";
		public string Text { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? DecidedAt { get; init; }
		public string? DecisionReason { get; init; }
		public PortalMember? DecidedBy { get; init; }
		public string SanctionType { get; init; } = "";
		public string? SanctionReason { get; init; }
		public DateTime SanctionCreatedAt { get; init; }
		public DateTime? SanctionExpiresAt { get; init; }
		public DateTime? SanctionLiftedAt { get; init; }
		public long? CaseId { get; init; }
	}

	public sealed record PortalModeratorStatsRow
	{
		public PortalMember Staff { get; init; } = new PortalMember();
		public int CasesDecided { get; init; }
		public int CasesNoAction { get; init; }
		public IReadOnlyDictionary<string, int> Sanctions { get; init; } = new Dictionary<string, int>();
		public int Overturned { get; init; }
		public int EditedLater { get; init; }
		public int EscalatedLater { get; init; }
		public int ReportsDecided { get; init; }
		public long? MedianReportToDecisionS { get; init; }
	}

	public sealed record PortalModeratorStats
	{
		public DateTime From { get; init; }
		public DateTime To { get; init; }
		public IReadOnlyList<PortalModeratorStatsRow> Staff { get; init; } = [];
	}

	public sealed record PortalFeedbackReport
	{
		public long Id { get; init; }
		public PortalMember Reporter { get; init; } = new PortalMember();
		public string Category { get; init; } = "";
		public string Faction { get; init; } = "";
		public string Description { get; init; } = "";
		public string ClientVersion { get; init; } = "";
		public string Game { get; init; } = "";
		public long ExeCrc { get; init; }
		public long IniCrc { get; init; }
		public long? MatchId { get; init; }
		public string? Map { get; init; }
		public string? Army { get; init; }
		public long? Frame { get; init; }
		public DateTime CreatedAt { get; init; }
		public string Status { get; init; } = "";
		public PortalMember? ReviewedBy { get; init; }
		public DateTime? ReviewedAt { get; init; }
		public PortalFeedbackSenderScore SenderScore { get; init; } = new PortalFeedbackSenderScore();
	}

	// Context for reviewers only, never shown to players
	public sealed record PortalFeedbackSenderScore
	{
		public int Kept { get; init; }
		public int Decided { get; init; }
		public string Band { get; init; } = "";
	}

	public sealed record PortalFeedbackReports
	{
		public IReadOnlyList<PortalFeedbackReport> Reports { get; init; } = [];
	}

	public sealed record PortalFeedbackVersions
	{
		public IReadOnlyList<string> ClientVersions { get; init; } = [];
	}

	// The filters of the feedback list, as they appear in its address
	public sealed record PortalFeedbackQuery
	{
		public string? Category { get; init; }
		public string? Game { get; init; }
		public string? Faction { get; init; }
		public string? ClientVersion { get; init; }
		public long? Player { get; init; }
		public string? Search { get; init; }

		// Null lists the open and kept reports and leaves out spam
		public string? Status { get; init; }

		public bool IsFiltered => Category != null || Game != null || Faction != null || ClientVersion != null || Player != null || Search != null || Status != null;

		public string ToQuery()
		{
			var parts = new List<string>();
			void Add(string name, string? value)
			{
				if (!String.IsNullOrEmpty(value))
				{
					parts.Add(name + "=" + Uri.EscapeDataString(value));
				}
			}
			Add("category", Category);
			Add("game", Game);
			Add("faction", Faction);
			Add("client_version", ClientVersion);
			Add("player", Player?.ToString(System.Globalization.CultureInfo.InvariantCulture));
			Add("q", Search);
			Add("status", Status);
			return String.Join("&", parts);
		}
	}

	public static class PortalFeedback
	{
		public static readonly IReadOnlyList<(string Key, string Label)> Categories = [("bug", "Bug"), ("balance", "Balance"), ("feature", "Feature request"), ("feedback", "Feedback")];
		public static readonly IReadOnlyList<(string Key, string Label)> Factions = [("usa", "USA"), ("china", "China"), ("gla", "GLA"), ("none", "No faction")];
		public static readonly IReadOnlyList<(string Key, string Label)> Games = [("zerohour", "Zero Hour"), ("generals", "Generals")];
		public static readonly IReadOnlyList<(string Key, string Label)> Statuses = [("open", "Open"), ("kept", "Kept"), ("spam", "Spam")];

		public static string CategoryLabel(string key) => Categories.FirstOrDefault(c => c.Key == key).Label ?? key;
		public static string FactionLabel(string key) => Factions.FirstOrDefault(f => f.Key == key).Label ?? key;
		public static string GameLabel(string key) => Games.FirstOrDefault(g => g.Key == key).Label ?? key;
		public static string StatusLabel(string key) => Statuses.FirstOrDefault(s => s.Key == key).Label ?? key;

		public static string SenderBand(string band) => band switch
		{
			"reliable" => "Reliable sender",
			"mixed" => "Mixed sender",
			"often_spam" => "Often spam",
			"new" => "New sender",
			_ => band
		};

		// The checksums as the game and the patch notes write them
		public static string Crc(long value) => "0x" + value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);

		// The Generals Online client runs its logic at 60 frames a second
		public static string FrameTime(long frame)
		{
			TimeSpan at = TimeSpan.FromSeconds(frame / 60.0);
			return at.TotalHours >= 1 ? at.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture) : at.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
		}
	}

	public sealed record PortalAppealList
	{
		public IReadOnlyList<PortalAppeal> Appeals { get; init; } = [];
	}

	public sealed record PortalAppealDecision
	{
		public string? Decision { get; init; }
		public string? Reason { get; init; }
		public DateTime? ExpiresAt { get; init; }
		// lift of a ban only, as PortalLiftRequest.RemoveHardware
		public bool? RemoveHardware { get; init; }
	}

	public sealed record PortalPlayerRow
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
		public bool Online { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public IReadOnlyList<string> Roles { get; init; } = [];
		public bool Flagged { get; init; }
		public int Matches { get; init; }
		public int? Rating { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	// A player in the top bar's lookup (GET api/v1/admin/lookup)
	public sealed record PortalLookupPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime? LastSignInAt { get; init; }
		public bool Online { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public bool Flagged { get; init; }
		public bool Watched { get; init; }
		public int Matches { get; init; }
		public int? Rating { get; init; }
	}

	// A number comes back as the account and the match with that id, when they exist; names start with the term, then (3+
	// characters) hold it further in
	public sealed record PortalLookup
	{
		public PortalLookupPlayer? IdPlayer { get; init; }
		public PortalMatchRow? Match { get; init; }
		public IReadOnlyList<PortalLookupPlayer> Players { get; init; } = [];
		public bool MorePlayers { get; init; }
	}

	public sealed record PortalLeaderboardEntry
	{
		public int Rank { get; init; }
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public int Rating { get; init; }
		public int Matches { get; init; }
		public int? Wins { get; init; }
		public int? Losses { get; init; }
	}

	public sealed record PortalLeaderboard
	{
		public IReadOnlyList<PortalLeaderboardEntry> Entries { get; init; } = [];
	}

	public sealed record PortalPlayerPage
	{
		public IReadOnlyList<PortalPlayerRow> Players { get; init; } = [];
		public int Total { get; init; }
	}

	public sealed record PortalPlayerSession
	{
		public string Kind { get; init; } = "";
		public string ClientId { get; init; } = "";
		public DateTime RegisteredAt { get; init; }
	}

	public sealed record PortalSanction
	{
		public long Id { get; init; }
		public string Type { get; init; } = "";
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime? LiftedAt { get; init; }
		public PortalMember? CreatedBy { get; init; }
		public bool Hardware { get; init; }
		public bool AddressBlock { get; init; }

		// A warning only, when the player closed it in the game
		public DateTime? AcknowledgedAt { get; init; }

		// A room mute only, the chat room it holds in
		public long? RoomId { get; init; }

		public string? CreatedByKind { get; init; }
		public string? CreatedByName { get; init; }
		public bool Active { get; init; }

		public string? LiftedByKind { get; init; }
		public PortalMember? LiftedBy { get; init; }
		public string? LiftReason { get; init; }

		// The mute an escalation replaced with this ban
		public long? ReplacesId { get; init; }

		// The changes to the end or the reason, oldest first, from the sanction_edit rows of the audit log
		public IReadOnlyList<PortalSanctionEdit> Edits { get; init; } = [];

		// The title of the offence staff picked, null for free text
		public string? OffenceTitle { get; init; }

		// The other accounts sanctioned in the same step as linked accounts, empty for staff who may not read the duplicates tab
		public IReadOnlyList<PortalMember> Together { get; init; } = [];

		// How many other accounts were sanctioned in the same step, which every staff member may see
		public int TogetherCount { get; init; }

		[JsonIgnore]
		public string? LifterName => LiftedBy?.FullName ?? (LiftedByKind == null ? null : PortalText.ActorKind(LiftedByKind));
	}

	public sealed record PortalSanctionEdit
	{
		public DateTime At { get; init; }
		public PortalMember? By { get; init; }
		public string? Why { get; init; }
		public DateTime? FromExpiresAt { get; init; }
		public DateTime? ToExpiresAt { get; init; }
		public string? FromReason { get; init; }
		public string? ToReason { get; init; }
	}

	public sealed record PortalPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
		public IReadOnlyList<string> Roles { get; init; } = [];
		public bool Online { get; init; }
		public long? LobbyId { get; init; }
		public IReadOnlyList<PortalPlayerSession> Sessions { get; init; } = [];
		public int EloRating { get; init; }
		public int MonthlyEloRating { get; init; }
		public int EloMatches { get; init; }
		public IReadOnlyList<PortalGameRating> Ratings { get; init; } = [];
		public IReadOnlyList<PortalSanction> Sanctions { get; init; } = [];

		// Every role row with its source: "local", or "upstream:<provider>" for a role that follows that provider and cannot be changed here
		public IReadOnlyList<PortalRoleGrant> RoleGrants { get; init; } = [];

		// The roles the caller may grant or revoke on this player: roles.manage and the rank rule, empty otherwise
		public IReadOnlyList<string> AssignableRoles { get; init; } = [];

		// The Discord account the bot treats as this player, for its staff commands only (never a sign-in), and both calls need roles.manage
		public string? DiscordBotUserId { get; init; }
		public bool CanLinkDiscordBot { get; init; }

		// False where the sign-in provider owns the names
		public bool CanRename { get; init; }

		public IReadOnlyList<PortalAgreement> Agreements { get; init; } = [];

		// The same flag as the player list, with the open reports and unreviewed rows behind it that the caller may review
		public bool Flagged { get; init; }
		public int WaitingSignals { get; init; }
		public int Matches { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalGameRating
	{
		public string Game { get; init; } = "";
		public int EloRating { get; init; }
		public int MonthlyEloRating { get; init; }
		public int EloMatches { get; init; }
	}

	// A document in force and the latest version of it the player agreed to (null: not agreed)
	public sealed record PortalAgreement
	{
		public string Document { get; init; } = "";
		public string Version { get; init; } = "";
		public string? AgreedVersion { get; init; }
		public DateTime? AgreedAt { get; init; }
		public bool Current { get; init; }
	}

	public sealed record PortalRoleDefinition
	{
		public string Name { get; init; } = "";
		public string DisplayName { get; init; } = "";
		public string? Color { get; init; }
		public string? Tag { get; init; }
		public string? Description { get; init; }
		public int Position { get; init; }
		public bool BuiltIn { get; init; }

		// Owner: never deleted, renamed or moved
		public bool Locked { get; init; }

		// Permissions the role always keeps, shown checked and locked
		public IReadOnlyList<string> ProtectedPermissions { get; init; } = [];

		// The caller may edit or delete it: it sits below their own highest role
		public bool Manageable { get; init; }
		public IReadOnlyList<string> Permissions { get; init; } = [];
		public int MemberCount { get; init; }
	}

	public sealed record PortalRoleList
	{
		public IReadOnlyList<PortalRoleDefinition> Roles { get; init; } = [];
	}

	public sealed record PortalPermissionEntry
	{
		public string Name { get; init; } = "";
		public string Area { get; init; } = "";
		public string Label { get; init; } = "";
		public string Description { get; init; } = "";
		public bool Held { get; init; }
	}

	public sealed record PortalPermissionList
	{
		public IReadOnlyList<PortalPermissionEntry> Permissions { get; init; } = [];
	}

	public sealed record PortalRoleMember
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";

		public string Source { get; init; } = "";
		public DateTime GrantedAt { get; init; }
		public string? GrantedBy { get; init; }

		[JsonIgnore]
		public bool Local => Source == "local";
	}

	public sealed record PortalRoleMembers
	{
		public int Total { get; init; }
		public IReadOnlyList<PortalRoleMember> Members { get; init; } = [];
	}

	// A new role takes every field, a change only the fields to change; "" clears the color, the tag or the description
	public sealed record PortalRoleWrite
	{
		public string? Name { get; init; }
		public string? DisplayName { get; init; }
		public string? Color { get; init; }
		public string? Tag { get; init; }
		public string? Description { get; init; }
		public int? Position { get; init; }

		public string? Above { get; init; }
		public IReadOnlyList<string>? Permissions { get; init; }
	}

	// Every role except everyone, highest first
	public sealed record PortalRoleOrder
	{
		public IReadOnlyList<string> Roles { get; init; } = [];
	}

	public sealed record PortalRoleGrant
	{
		public string Role { get; init; } = "";
		public string Source { get; init; } = "";

		[JsonIgnore]
		public bool Local => Source == "local";

		[JsonIgnore]
		public string Provider => Source.StartsWith("upstream:", StringComparison.Ordinal) ? Source.Substring("upstream:".Length) : Source;
	}

	public sealed record PortalIdentity
	{
		public string Provider { get; init; } = "";
		public string ExternalId { get; init; } = "";
		public DateTime LinkedAt { get; init; }
		public DateTime? LastUsedAt { get; init; }

		public string? ProfileUrl { get; init; }
	}

	public sealed record PortalDevice
	{
		public string Kind { get; init; } = "";
		public string Fingerprint { get; init; } = "";
		public DateTime FirstSeenAt { get; init; }
		public DateTime LastSeenAt { get; init; }

		// The whole keyed hash, the investigation search finds the other accounts of the device with it
		public string Key { get; init; } = "";

		// A MAC address: its vendor in the IEEE registry, or "locally administered / virtual"; null when unknown
		public string? Vendor { get; init; }

		public bool HasValue { get; init; }

		// The value the client sent, only with ?raw=true (audited as device_reveal); null otherwise or when never kept
		public string? Value { get; init; }
	}

	// The identifiers one sign-in sent together, by device key, with every address the machine signed in from
	public sealed record PortalMachine
	{
		public IReadOnlyList<string> Keys { get; init; } = [];
		public DateTime FirstSeenAt { get; init; }
		public DateTime LastSeenAt { get; init; }
		public IReadOnlyList<PortalMachineAddress> Addresses { get; init; } = [];
		public IReadOnlyList<PortalMachineMatch> Matches { get; init; } = [];
	}

	public sealed record PortalMachineMatch
	{
		public long Id { get; init; }
		public DateTime StartedAt { get; init; }
	}

	public sealed record PortalMachineAddress
	{
		public string Ip { get; init; } = "";
		public string? Country { get; init; }
		public DateTime FirstSeenAt { get; init; }
		public DateTime LastSeenAt { get; init; }
		public int SignIns { get; init; }
	}

	public sealed record PortalAddress
	{
		public string Ip { get; init; } = "";
		public string? Country { get; init; }
		public DateTime FirstSeenAt { get; init; }
		public DateTime LastSeenAt { get; init; }
		public int Events { get; init; }

		public string? City { get; init; }
		public long? Asn { get; init; }
		public string? NetworkOwner { get; init; }
	}

	public sealed record PortalAddressFacts
	{
		public string? Country { get; init; }
		public string? City { get; init; }
		public long? Asn { get; init; }
		public string? NetworkOwner { get; init; }
	}

	// An account that used the searched identifier; events counts its sessions on the addresses, null for devices
	public sealed record PortalInvestigationAccount
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime FirstSeenAt { get; init; }
		public DateTime LastSeenAt { get; init; }
		public int? Events { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public bool Online { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalInvestigationMatch
	{
		public long MatchId { get; init; }
		public DateTime StartedAt { get; init; }
		public long PlayerId { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalInvestigation
	{
		public static readonly IReadOnlyList<(string Kind, string Label, string Hint)> Kinds =
		[
			("mac", "MAC address", "AA:BB:CC:DD:EE:FF, with colons, dashes or nothing"),
			("machine_guid", "Machine id", "The Windows machine GUID"),
			("volume_serial", "Volume serial", "1234-ABCD, as the vol command shows it"),
			("browser_fp", "Browser fingerprint", "The visitor id of a browser that signed in on the account site, 32 hex characters"),
			("fingerprint", "Device fingerprint", "The fingerprint the player page shows, or more of the key"),
			("ip", "IP address", "IPv4 or IPv6"),
			("ip_range", "IP range", "CIDR, at most a /16 for IPv4 and a /48 for IPv6"),
			("country", "Country", "Two letter code, such as NL")
		];

		public static string LabelOf(string kind) => Kinds.FirstOrDefault(k => k.Kind == kind).Label ?? kind;

		public string Kind { get; init; } = "";
		public string Value { get; init; } = "";
		public string? Vendor { get; init; }
		public PortalAddressFacts? Network { get; init; }
		public string? RawValue { get; init; }
		public IReadOnlyList<PortalInvestigationAccount> Accounts { get; init; } = [];
		public IReadOnlyList<PortalInvestigationMatch> Matches { get; init; } = [];

		[JsonIgnore]
		public bool HasNext { get; init; }
	}

	public sealed record PortalDuplicate
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public string Match { get; init; } = "";
		public int Shared { get; init; }

		// The device kinds that matched, empty for an address match
		public IReadOnlyList<string> Kinds { get; init; } = [];
		public DateTime LastSeenAt { get; init; }
		public IReadOnlyList<PortalDuplicateSanction> Sanctions { get; init; } = [];

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	// An active ban or mute of a duplicate account, no ExpiresAt for one with no end
	public sealed record PortalDuplicateSanction
	{
		public string Type { get; init; } = "";
		public DateTime? ExpiresAt { get; init; }
	}

	public sealed record PortalInspection
	{
		public string? LastIp { get; init; }
		public string? LastCountry { get; init; }
		public DateTime? LastSeenAt { get; init; }
		public IReadOnlyList<PortalIdentity> Identities { get; init; } = [];
		public IReadOnlyList<PortalDevice> Devices { get; init; } = [];
		public IReadOnlyList<PortalMachine> Machines { get; init; } = [];
		public IReadOnlyList<PortalAddress> Addresses { get; init; } = [];
		public IReadOnlyList<PortalDuplicate> Duplicates { get; init; } = [];
	}

	public sealed record PortalSanctionRequest
	{
		public string? Type { get; init; }
		public long? DurationS { get; init; }
		public string? Reason { get; init; }
		public long? OffenceId { get; init; }
		public int? Suggested { get; init; }
		public long? RoomId { get; init; }
		// A ban only, see CreateSanctionRequest
		public string[]? Devices { get; init; }
		public string[]? BlockedAddresses { get; init; }
		public long? AddressBlockS { get; init; }
	}

	public sealed record PortalLinkedSanctionsRequest
	{
		public IReadOnlyList<long> UserIds { get; init; } = [];
		public string? Type { get; init; }
		public long? DurationS { get; init; }
		public string? Reason { get; init; }
		public long? OffenceId { get; init; }
		public int? Suggested { get; init; }
	}

	public sealed record PortalLinkedSanctions
	{
		public Guid GroupId { get; init; }
		public IReadOnlyList<PortalLinkedSanctionResult> Results { get; init; } = [];
	}

	// A sanction id, or the error code of an account that was not sanctioned
	public sealed record PortalLinkedSanctionResult
	{
		public long UserId { get; init; }
		public long? SanctionId { get; init; }
		public string? Error { get; init; }
	}

	public sealed record PortalLobbyKick
	{
		public long UserId { get; init; }
		public string? Reason { get; init; }
	}

	// A chat room players chat in, online counts the players in it on the copy that answered
	public sealed record PortalLiveRoom
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public int SlowModeS { get; init; }
		public bool Locked { get; init; }
		public int Online { get; init; }
	}

	public sealed record PortalLiveRooms
	{
		public IReadOnlyList<PortalLiveRoom> Rooms { get; init; } = [];
	}

	// An omitted field keeps its value
	public sealed record PortalRoomModeration
	{
		public int? SlowModeS { get; init; }
		public bool? Locked { get; init; }
	}

	public sealed record PortalRoomClear
	{
		public long SinceS { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record PortalRoomCleared
	{
		public int Cleared { get; init; }
	}

	// One outcome of an offence ladder: kick, mute or ban with a duration, or a ban that is permanent
	public sealed record PortalOffenceStep
	{
		public string Type { get; init; } = "mute";
		public long? DurationS { get; init; }
		public bool? Permanent { get; init; }
	}

	public sealed record PortalOffence
	{
		public long Id { get; init; }
		public string Code { get; init; } = "";
		public string Title { get; init; } = "";
		public string PlayerText { get; init; } = "";
		public IReadOnlyList<PortalOffenceStep> Ladder { get; init; } = [];
		public int LookbackDays { get; init; }
		public int Position { get; init; }
		public bool Enabled { get; init; }
	}

	// In picker order, the disabled ones included
	public sealed record PortalOffenceList
	{
		public IReadOnlyList<PortalOffence> Offences { get; init; } = [];
	}

	public sealed record PortalOffenceSuggestion
	{
		public long OffenceId { get; init; }
		public int Step { get; init; }
		public PortalOffenceStep Suggested { get; init; } = new();
		public int Count { get; init; }
		public int LookbackDays { get; init; }
	}

	// Every field is sent, an update replaces the whole offence
	public sealed record PortalOffenceRequest
	{
		public string Code { get; init; } = "";
		public string Title { get; init; } = "";
		public string PlayerText { get; init; } = "";
		public IReadOnlyList<PortalOffenceStep> Ladder { get; init; } = [];
		public int LookbackDays { get; init; }
		public bool Enabled { get; init; } = true;
	}

	// Leaves out expires_at and permanent to keep the end
	public sealed record PortalSanctionEditRequest
	{
		public DateTime? ExpiresAt { get; init; }
		public bool? Permanent { get; init; }
		public string? Reason { get; init; }
		public string? ChangeReason { get; init; }
	}

	// Permanent leaves out duration_s
	public sealed record PortalSanctionEscalateRequest
	{
		public long? DurationS { get; init; }
		public bool? Permanent { get; init; }
		public string? Reason { get; init; }
		public string? ChangeReason { get; init; }
	}

	// A device or address a ban covers; Player only in the device lookup
	public sealed record PortalSanctionTarget
	{
		public long Id { get; init; }
		public long SanctionId { get; init; }
		public string Kind { get; init; } = "";
		public string? Fingerprint { get; init; }
		public string? Key { get; init; }
		public string? Ip { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime CreatedAt { get; init; }
		public PortalMember? Player { get; init; }
	}

	public sealed record PortalSanctionTargets
	{
		public List<PortalSanctionTarget> Targets { get; init; } = [];
	}

	public sealed record PortalReasonRequest
	{
		public string? Reason { get; init; }
	}

	// RemoveHardware also takes the player's devices off this ban and every active ban of another account
	public sealed record PortalLiftRequest
	{
		public string? Reason { get; init; }
		public bool RemoveHardware { get; init; }
	}

	public sealed record PortalPasswordReset
	{
		public string Password { get; init; } = "";
	}

	public sealed record PortalRenameRequest
	{
		public string? Name { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record PortalSettings
	{
		public string? Motd { get; init; }
		public bool HasMotdDraft { get; init; }
		public string? MotdDraft { get; init; }
	}

	public sealed record PortalRoom
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public bool IsDefault { get; init; }
		public int Position { get; init; }
		public bool Enabled { get; init; }
		public bool ShowAllMatches { get; init; }
		public string? Game { get; init; }
	}

	// Depth first, the siblings in their order, the disabled rooms included
	public sealed record PortalRoomList
	{
		public IReadOnlyList<PortalRoom> Rooms { get; init; } = [];
	}

	public sealed record PortalAnnouncementRequest
	{
		public string? Message { get; init; }
	}

	public sealed record PortalAnnouncementResult
	{
		public int DeliveredTo { get; init; }
	}

	public sealed record PortalMatchFile
	{
		public string Name { get; init; } = "";
		public string Type { get; init; } = "";
		public string? Url { get; init; }
		public string? Status { get; init; }

		// files stored before statuses were recorded have none and were uploaded
		public string? Link => Status is null or "uploaded" ? Url : null;
	}

	public sealed record PortalMatchDevice
	{
		public string Kind { get; init; } = "";
		public string Fingerprint { get; init; } = "";
		public string Key { get; init; } = "";
	}

	public sealed record PortalMatchSession
	{
		public IReadOnlyList<PortalMatchDevice> Devices { get; init; } = [];
		public string Ip { get; init; } = "";
		public string? Country { get; init; }
	}

	public sealed record PortalMatchModule
	{
		public long ReportId { get; init; }
		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public long Size { get; init; }
		public DateTime? ReportedAt { get; init; }
		public DateTime? ReviewedAt { get; init; }
		public long? CaseId { get; init; }
	}

	public sealed record PortalMatchSlot
	{
		public string State { get; init; } = "";
		public long? UserId { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public int Side { get; init; }
		public int? Team { get; init; }
		public bool Won { get; init; }
		public bool Desynced { get; init; }
		public long? DurationS { get; init; }
		public IReadOnlyList<PortalMatchFile> Files { get; init; } = [];
		public PortalMatchSession? Session { get; init; }
		public string? ClientId { get; init; }
		public long? ExeCrc { get; init; }
		public int? AnticheatId { get; init; }
		public IReadOnlyList<PortalMatchModule>? Modules { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalMatchMap
	{
		public string Name { get; init; } = "";
		public bool Official { get; init; }
	}

	public sealed record PortalMatchBuild
	{
		public long ExeCrc { get; init; }
		public long IniCrc { get; init; }
	}

	public sealed record PortalMatch
	{
		public long Id { get; init; }
		public long? OwnerId { get; init; }
		public string Name { get; init; } = "";
		public string Type { get; init; } = "";
		public string RosterType { get; init; } = "";
		public string? Game { get; init; }
		public PortalMatchMap Map { get; init; } = new PortalMatchMap();
		public PortalMatchBuild Build { get; init; } = new PortalMatchBuild();
		public DateTime StartedAt { get; init; }
		public DateTime? FinishedAt { get; init; }
		public bool? RequireAnticheat { get; init; }
		public IReadOnlyList<PortalMatchSlot> Slots { get; init; } = [];
	}

	public sealed record PortalAuditActor
	{
		public long Id { get; init; }
		public string? DisplayName { get; init; }
	}

	public sealed record PortalAuditEvent
	{
		public long Id { get; init; }
		public string Action { get; init; } = "";
		public string ActorKind { get; init; } = "";
		public string ActorName { get; init; } = "";
		public PortalAuditActor? Actor { get; init; }
		public string TargetKind { get; init; } = "";
		public long? TargetId { get; init; }
		public PortalAuditActor? Target { get; init; }
		public string? Reason { get; init; }
		public string Source { get; init; } = "";
		public JsonElement? Details { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	public sealed record PortalAuditQuery
	{
		public string? Actor { get; init; }
		public string? Target { get; init; }
		public string? Action { get; init; }
		public string? From { get; init; }
		public string? To { get; init; }

		public bool IsFiltered => this != new PortalAuditQuery();

		private static string? Clean(string? text) => String.IsNullOrWhiteSpace(text) ? null : text.Trim();

		// A day that is not yyyy-MM-dd is left out, an unknown action too
		private static string? Day(string? text) => DateTime.TryParseExact(text?.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ? text!.Trim() : null;

		public static PortalAuditQuery FromAddress(string? actor, string? target, string? action, string? from, string? to) => new PortalAuditQuery
		{
			Actor = Clean(actor),
			Target = Clean(target),
			Action = action != null && PortalAuditActions.All.Contains(action) ? action : null,
			From = Day(from),
			To = Day(to)
		};

		public IReadOnlyDictionary<string, object?> ToAddress() => new Dictionary<string, object?>
		{
			["actor"] = Actor,
			["target"] = Target,
			["action"] = Action,
			["from"] = From,
			["to"] = To
		};

		public string ToApiQuery()
		{
			var parts = new List<string>();
			foreach ((string name, string? value) in new[] { ("actor", Actor), ("target", Target), ("action", Action), ("from", From), ("to", To) })
			{
				if (value != null)
				{
					parts.Add(name + "=" + Uri.EscapeDataString(value));
				}
			}
			return String.Join("&", parts);
		}
	}

	public sealed record PortalChatLogSender
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
	}

	// A deleted line keeps its text for staff, like the cases do
	public sealed record PortalChatLogLine
	{
		public long Id { get; init; }
		public string Conversation { get; init; } = "";
		public PortalChatLogSender Sender { get; init; } = new PortalChatLogSender();

		// Match lines only: everyone, allies or self
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Scope { get; init; }
		public string Text { get; init; } = "";

		// The English text of a line written in another language
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Translation { get; init; }
		public DateTime CreatedAt { get; init; }
		public bool Deleted { get; init; }
	}

	public sealed record PortalChatLogPage
	{
		public IReadOnlyList<PortalChatLogLine> Messages { get; init; } = [];
	}

	// A conversation to pick in the chat log, the name is empty when the service no longer knows it
	public sealed record PortalChatConversation
	{
		public string Conversation { get; init; } = "";
		public string Name { get; init; } = "";

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Detail { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? LastAt { get; init; }
	}

	public sealed record PortalChatConversations
	{
		public IReadOnlyList<PortalChatConversation> Channels { get; init; } = [];

		// Lobbies and matches, the last to chat first
		public IReadOnlyList<PortalChatConversation> Recent { get; init; } = [];
	}

	public sealed record PortalAuditPage
	{
		public IReadOnlyList<PortalAuditEvent> AuditEvents { get; init; } = [];
	}

	public sealed record PortalError
	{
		public string Error { get; init; } = "";

		public JsonElement? Params { get; init; }

		// The sentence of a refused client registration, as the shared checks of the clients CLI word it
		public string? Message => Params is JsonElement details && details.ValueKind == JsonValueKind.Object && details.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

		public string? Field => Params is JsonElement details && details.ValueKind == JsonValueKind.Object && details.TryGetProperty("field", out JsonElement named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
	}

	public sealed record PortalPlayerQuery
	{
		public const string Online = "online";
		public const string Banned = "banned";
		public const string Muted = "muted";
		public const string Staff = "staff";
		public const string Flagged = "flagged";

		public static readonly string[] AllFilters = [Online, Banned, Muted, Staff, Flagged];

		public string? Search { get; init; }
		public IReadOnlyList<string> Filters { get; init; } = [];
		public string? SignedInWithin { get; init; }
		public string? OrderBy { get; init; }
		public string? Sort { get; init; }

		public bool IsFiltered => Filters.Count > 0 || SignedInWithin != null;

		// Unknown values in a typed or old address are dropped, so the list still opens
		// A direction with a search but no order is left out: the host keeps a search's own order and refuses that pair
		public static PortalPlayerQuery FromAddress(string? q, string? filter, string? signedInWithin, string? orderBy, string? sort) => new PortalPlayerQuery
		{
			Search = String.IsNullOrWhiteSpace(q) ? null : q.Trim(),
			Filters = (filter ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(AllFilters.Contains).Distinct().ToList(),
			SignedInWithin = signedInWithin is "24h" or "7d" or "30d" ? signedInWithin : null,
			OrderBy = orderBy is "last_sign_in_at" or "created_at" or "name" or "matches" ? orderBy : null,
			Sort = sort is "asc" or "desc" && (String.IsNullOrWhiteSpace(q) || orderBy is "last_sign_in_at" or "created_at" or "name" or "matches") ? sort : null
		};

		public Dictionary<string, object?> ToAddress() => new Dictionary<string, object?>
		{
			["q"] = Search,
			["filter"] = Filters.Count == 0 ? null : String.Join(',', Filters),
			["signed_in_within"] = SignedInWithin,
			["order_by"] = OrderBy,
			["sort"] = Search != null && OrderBy == null ? null : Sort
		};

		public string ToApiQuery() => PortalQueries.Join(new Dictionary<string, object?>(ToAddress().Where(a => a.Key != "q")) { ["query"] = Search });
	}

	public sealed record PortalMatchRowPlayer
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public int? Team { get; init; }
		public bool Won { get; init; }
		public bool Desynced { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalMatchRow
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Type { get; init; }
		public PortalMatchMap Map { get; init; } = new PortalMatchMap();
		public DateTime StartedAt { get; init; }
		public DateTime? FinishedAt { get; init; }
		public long? DurationS { get; init; }
		public IReadOnlyList<PortalMatchRowPlayer> Players { get; init; } = [];
		public IReadOnlyList<string> Flags { get; init; } = [];

		// What the match came to for one of its players: won, lost when another player won, no result when nobody did,
		// in progress while it runs
		public string ResultFor(long userID) =>
			FinishedAt == null ? "in progress"
			: Players.Any(p => p.UserId == userID && p.Won) ? "won"
			: Players.Any(p => p.Won) ? "lost"
			: "no result";
	}

	// Total is null when the host stopped counting (past 10,000 rows); HasNext says whether another page follows
	public sealed record PortalMatchPage
	{
		public IReadOnlyList<PortalMatchRow> Matches { get; init; } = [];
		public int? Total { get; init; }
		public bool HasNext { get; init; }
	}

	public sealed record PortalMatchQuery
	{
		public string? Type { get; init; }
		public string? Map { get; init; }
		public string? Player { get; init; }
		// yyyy-MM-dd, UTC; To includes its day
		public string? From { get; init; }
		public string? To { get; init; }
		public bool Flagged { get; init; }

		public bool IsFiltered => Type != null || Map != null || Player != null || From != null || To != null || Flagged;

		public static PortalMatchQuery FromAddress(string? type, string? map, string? player, string? from, string? to, string? flagged) => new PortalMatchQuery
		{
			Type = type is "quick_match" or "custom" ? type : null,
			Map = String.IsNullOrWhiteSpace(map) ? null : map.Trim(),
			Player = String.IsNullOrWhiteSpace(player) ? null : player.Trim(),
			From = Day(from),
			To = Day(to),
			Flagged = flagged == "true"
		};

		public Dictionary<string, object?> ToAddress() => new Dictionary<string, object?>
		{
			["type"] = Type,
			["map"] = Map,
			["player"] = Player,
			["from"] = From,
			["to"] = To,
			["flagged"] = Flagged ? "true" : null
		};

		public string ToApiQuery() => PortalQueries.Join(ToAddress());

		public static PortalMatchQuery OfPlayer(long id) => new PortalMatchQuery { Player = id.ToString(System.Globalization.CultureInfo.InvariantCulture) };

		private static string? Day(string? text) =>
			DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ? text : null;
	}

	public sealed record PortalIntegration
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Description { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? DisabledAt { get; init; }
		public IReadOnlyList<string> Permissions { get; init; } = [];
		public int ActiveTokens { get; init; }
		public DateTime? LastTokenUsedAt { get; init; }
	}

	// A player who runs the integration from the profile pages
	public sealed record PortalIntegrationMember
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string AddedBy { get; init; } = "";
		public DateTime AddedAt { get; init; }
	}

	public sealed record PortalIntegrationMemberPage
	{
		public IReadOnlyList<PortalIntegrationMember> Members { get; init; } = [];
	}

	public sealed record PortalAddIntegrationMemberRequest
	{
		public string Player { get; init; } = "";
	}

	public sealed record PortalIntegrationPage
	{
		public IReadOnlyList<PortalIntegration> ServiceAccounts { get; init; } = [];
	}

	// A token of an integration, never its secret; revoked_at in the future is the end of a rotation overlap
	public sealed record PortalIntegrationToken
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public IReadOnlyList<string> Scopes { get; init; } = [];
		public DateTime CreatedAt { get; init; }
		public DateTime ExpiresAt { get; init; }
		public DateTime? LastUsedAt { get; init; }
		public string? LastUsedIp { get; init; }
		public DateTime? RevokedAt { get; init; }
		public string TokenLast4 { get; init; } = "";
		public IReadOnlyList<string> AllowedIps { get; init; } = [];

		public bool IsActive(DateTime utcNow) => ExpiresAt > utcNow && (RevokedAt == null || RevokedAt > utcNow);
	}

	// An OAuth client of an integration, whose type is public or confidential and whose first_party is false when it shows the consent page
	public sealed record PortalIntegrationClient
	{
		public string ClientId { get; init; } = "";
		public string Name { get; init; } = "";
		public string Kind { get; init; } = "";
		public string Type { get; init; } = "";
		public bool FirstParty { get; init; }
		public bool Enabled { get; init; }
		public IReadOnlyList<string> Scopes { get; init; } = [];
		public IReadOnlyList<string> RedirectUris { get; init; } = [];
		public DateTime CreatedAt { get; init; }
		public DateTime UpdatedAt { get; init; }
	}

	public sealed record PortalIntegrationClientPage
	{
		public IReadOnlyList<PortalIntegrationClient> Clients { get; init; } = [];
	}

	// The client secret is set only for a confidential client that was just created or rotated
	public sealed record PortalSavedClient
	{
		public PortalIntegrationClient Client { get; init; } = new PortalIntegrationClient();
		public string? ClientSecret { get; init; }
	}

	public sealed record PortalCreateClientRequest
	{
		public string ClientId { get; init; } = "";
		public string Name { get; init; } = "";
		public string Type { get; init; } = "";
		public bool ThirdParty { get; init; }
		public IReadOnlyList<string> Scopes { get; init; } = [];
		public IReadOnlyList<string> RedirectUris { get; init; } = [];
		public string? Reason { get; init; }
	}

	// Each part is optional and the null ones are left out of the body
	public sealed record PortalUpdateClientRequest
	{
		public string? Name { get; init; }
		public IReadOnlyList<string>? RedirectUris { get; init; }
		public IReadOnlyList<string>? Scopes { get; init; }
		public bool? ThirdParty { get; init; }
		public bool? Enabled { get; init; }
		public bool? RotateSecret { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record PortalIntegrationTokenPage
	{
		public IReadOnlyList<PortalIntegrationToken> PersonalAccessTokens { get; init; } = [];
	}

	// The create and rotate answers, the only place the gopat- secret is ever shown
	public sealed record PortalCreatedToken
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public DateTime ExpiresAt { get; init; }
		public string Token { get; init; } = "";
	}

	public sealed record PortalCreateIntegrationRequest
	{
		public string? Name { get; init; }
		public string? Description { get; init; }
	}

	public sealed record PortalGrantChanges
	{
		public IReadOnlyList<string>? Add { get; init; }
		public IReadOnlyList<string>? Remove { get; init; }
	}

	// Each part is optional; the null ones are left out of the body, an empty description clears it
	public sealed record PortalUpdateIntegrationRequest
	{
		public string? Description { get; init; }
		public PortalGrantChanges? Grants { get; init; }
		public bool? Disabled { get; init; }
	}

	// expires_at is a day (midnight UTC); allowed_ips holds addresses or CIDR ranges
	public sealed record PortalCreateTokenRequest
	{
		public string Name { get; init; } = "";
		public IReadOnlyList<string> Scopes { get; init; } = [];
		public string ExpiresAt { get; init; } = "";
		public IReadOnlyList<string>? AllowedIps { get; init; }
	}

	public static class PortalQueries
	{
		public static string Join(IEnumerable<KeyValuePair<string, object?>> arguments) =>
			String.Join('&', arguments.Where(a => a.Value != null).Select(a => a.Key + "=" + Uri.EscapeDataString(a.Value!.ToString()!)));
	}

	public sealed record PortalRealtime
	{
		public PortalRealtimeCopy Copy { get; init; } = new PortalRealtimeCopy();
		public PortalRealtimeLease? Lease { get; init; }
		public int PlayersOnline { get; init; }
		public int LobbiesOpen { get; init; }
		public IReadOnlyList<PortalRealtimeQueue> Queues { get; init; } = [];
	}

	public sealed record PortalRealtimeCopy
	{
		public string Id { get; init; } = "";
		public bool Serving { get; init; }
		public bool Failover { get; init; }
	}

	// Holder and standby are null for none, expires_in_ms is null once the lease expired
	public sealed record PortalRealtimeLease
	{
		public string? Holder { get; init; }
		public long Epoch { get; init; }
		public long? ExpiresInMs { get; init; }
		public string? Standby { get; init; }
		public bool HandoverRequested { get; init; }
	}

	public sealed record PortalRealtimeQueue
	{
		public int PlaylistId { get; init; }
		public string Name { get; init; } = "";
		public int Queued { get; init; }
	}

	public sealed record PortalLobbyList
	{
		public IReadOnlyList<PortalLobby> Lobbies { get; init; } = [];
	}

	public sealed record PortalLobby
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long HostId { get; init; }
		public string Type { get; init; } = "";
		public string State { get; init; } = "";
		public string Visibility { get; init; } = "";
		public bool HasPassword { get; init; }
		public PortalMatchMap Map { get; init; } = new PortalMatchMap();
		public string Region { get; init; } = "";
		public long? MatchId { get; init; }
		public DateTime CreatedAt { get; init; }
		public IReadOnlyList<PortalSlot> Slots { get; init; } = [];

		[JsonIgnore]
		public IEnumerable<PortalSlot> Players => Slots.Where(s => s.Member != null);

		[JsonIgnore]
		public int Seats => Slots.Count(s => s.State != "closed");
	}

	public sealed record PortalSlot
	{
		public int Index { get; init; }
		public string State { get; init; } = "";
		public PortalMember? Member { get; init; }
		public bool Ready { get; init; }
	}

	// a report never carries an address
	public sealed record PortalConnectionReport
	{
		public long Id { get; init; }
		public long LobbyId { get; init; }
		public PortalMember Reporter { get; init; } = new PortalMember();
		public PortalMember Target { get; init; } = new PortalMember();
		public int Attempt { get; init; }
		public string Outcome { get; init; } = "";
		public string Transport { get; init; } = "";
		public int IpVersion { get; init; }
		public IReadOnlyList<PortalConnectionEvent> Events { get; init; } = [];
		public DateTime CreatedAt { get; init; }
		public DateTime UpdatedAt { get; init; }

		[JsonIgnore]
		public string Timeline => String.Join(", ", Events.Select(e => $"{PortalWords.ConnectionState(e.State)} at {e.TMs} ms"));
	}

	public sealed record PortalConnectionEvent
	{
		public string State { get; init; } = "";
		public long TMs { get; init; }
	}

	public sealed record PortalConnectionReports
	{
		public IReadOnlyList<PortalConnectionReport> Reports { get; init; } = [];
	}

	public sealed record PortalTextTerm
	{
		public long Id { get; init; }
		public string Term { get; init; } = "";
		public string Language { get; init; } = "";
		public string Category { get; init; } = "";
		public string Severity { get; init; } = "";
		public string? Level { get; init; }
		public string Match { get; init; } = "";
		public string Source { get; init; } = "";
		public string UpdatedBy { get; init; } = "";
		public DateTime UpdatedAt { get; init; }
	}

	public sealed record PortalTextTerms
	{
		public int Total { get; init; }
		public IReadOnlyList<PortalTextTerm> Terms { get; init; } = [];
	}

	public sealed record PortalTextTermRequest
	{
		public string? Term { get; init; }
		public string? Language { get; init; }
		public string? Category { get; init; }
		public string? Severity { get; init; }
		public string? Level { get; init; }
		public string? Match { get; init; }
	}

	public sealed record PortalTextException
	{
		public long Id { get; init; }
		public string Term { get; init; } = "";
		public string Language { get; init; } = "";
		public string Source { get; init; } = "";
		public string UpdatedBy { get; init; } = "";
		public DateTime UpdatedAt { get; init; }
	}

	public sealed record PortalTextExceptions
	{
		public IReadOnlyList<PortalTextException> Exceptions { get; init; } = [];
	}

	public sealed record PortalTextKindDecisions
	{
		public Dictionary<string, string> Cells { get; init; } = [];
		public string? Message { get; init; }
	}

	public sealed record PortalTextDecisionTable
	{
		public Dictionary<string, PortalTextKindDecisions> Kinds { get; init; } = [];
	}

	public sealed record PortalTextDecisions
	{
		public PortalTextDecisionTable Table { get; init; } = new PortalTextDecisionTable();
		public IReadOnlyList<string> Kinds { get; init; } = [];
		public IReadOnlyList<string> Classes { get; init; } = [];
		public IReadOnlyList<string> Outcomes { get; init; } = [];
		public string UpdatedBy { get; init; } = "";
		public DateTime? UpdatedAt { get; init; }
	}

	public sealed record PortalTextTestReading
	{
		public string Name { get; init; } = "";
		public string Text { get; init; } = "";
	}

	public sealed record PortalTextTestHit
	{
		public string Term { get; init; } = "";
		public string Language { get; init; } = "";
		public string Category { get; init; } = "";
		public string Severity { get; init; } = "";
		public string? Level { get; init; }
		public string Reading { get; init; } = "";
		public string Text { get; init; } = "";
	}

	public sealed record PortalTextTest
	{
		public string Kind { get; init; } = "";
		public string Outcome { get; init; } = "";
		public string? Rule { get; init; }
		public IReadOnlyList<PortalTextTestReading> Readings { get; init; } = [];
		public IReadOnlyList<PortalTextTestHit> Hits { get; init; } = [];
	}

	public static class PortalTextChoices
	{
		public static readonly IReadOnlyList<(string Value, string Title)> Kinds = [("display_name", "Player name"), ("lobby_name", "Lobby name"), ("chat", "Chat message")];
		public static readonly IReadOnlyList<(string Value, string Title)> Languages = [("en", "English"), ("ar", "Arabic"), ("de", "German"), ("ru", "Russian")];
		public static readonly IReadOnlyList<string> Categories = ["slur", "sexual", "profanity", "insult", "impersonation", "reserved"];
		public static readonly IReadOnlyList<string> Severities = ["block", "flag"];
		public static readonly IReadOnlyList<string> Levels = ["extreme", "standard", "strict"];
		public static readonly IReadOnlyList<string> Matches = ["word", "anywhere", "literal"];

		public static string KindTitle(string kind) => Kinds.FirstOrDefault(k => k.Value == kind).Title ?? kind;

		public static string OutcomeTitle(string outcome) => outcome switch
		{
			"allow" => "Allowed",
			"flag" => "Flagged",
			"block" => "Blocked",
			_ => outcome
		};

		public static string ClassTitle(string wordClass) => wordClass switch
		{
			"block_words" => "Block words",
			"flag_words" => "Flag words",
			"extreme" => "Extreme words",
			"custom" => "Staff block words",
			"slur" => "Slurs",
			"sexual" => "Sexual words",
			"profanity" => "Profanity",
			"insult" => "Insults",
			"impersonation" => "Impersonation words",
			"reserved" => "Reserved words",
			_ => wordClass
		};
	}

	public sealed record PortalReasonError
	{
		public string Error { get; init; } = "";
		public PortalReasonParams? Params { get; init; }
	}

	public sealed record PortalReasonParams
	{
		public string? Reason { get; init; }
	}

	public sealed record PortalFlag
	{
		public string Key { get; init; } = "";
		public string Scope { get; init; } = "client";
		public string Label { get; init; } = "";
		public string? Description { get; init; }
		public string Group { get; init; } = "";

		public string Type { get; init; } = "string";
		public string? Unit { get; init; }
		public double? Min { get; init; }
		public double? Max { get; init; }
		public IReadOnlyList<PortalFlagChoice>? Choices { get; init; }

		// false leaves the field out of the game's answer, the game then keeps its built-in default
		public bool Enabled { get; init; } = true;
		public JsonElement Value { get; init; }
		public IReadOnlyList<PortalFlagRule> Rules { get; init; } = [];

		// flagd targeting written by hand, edited through export and import only
		public JsonElement? Custom { get; init; }
	}

	public sealed record PortalFlagChoice
	{
		public JsonElement Value { get; init; }
		public string Label { get; init; } = "";
	}

	public sealed record PortalFlagRule
	{
		public string Kind { get; init; } = "";
		public IReadOnlyList<string>? Values { get; init; }
		public int? Percent { get; init; }
		public JsonElement Value { get; init; }
	}

	public sealed record PortalDraftFlag
	{
		public PortalFlag Flag { get; init; } = new();
		public bool Archived { get; init; }

		public int Version { get; init; }

		// service code reads it, so it cannot be archived
		public bool UsedByService { get; init; }

		public string Status { get; init; } = "";
		public string UpdatedBy { get; init; } = "";
		public DateTime UpdatedAt { get; init; }
	}

	public sealed record PortalPlaylistMap
	{
		public long Id { get; init; }

		// the index the game sends, null while the map is disabled
		public int? Index { get; init; }

		public string Name { get; init; } = "";
		public string Path { get; init; } = "";
		public bool Custom { get; init; }
		public int MaxPlayers { get; init; }
		public bool Enabled { get; init; }
	}

	public sealed record PortalPlaylist
	{
		public int Id { get; init; }
		public string Name { get; init; } = "";
		public bool Enabled { get; init; }
		public int MinPlayers { get; init; }
		public int DesiredPlayers { get; init; }
		public int MinSelectedMaps { get; init; }
		public bool AllowTeams { get; init; }

		// -1 means no teams
		public int TeamSize { get; init; } = -1;

		public bool AllowArmySelection { get; init; }
		public bool RequireEasyAnticheat { get; init; }
		public int GracePeriodS { get; init; }
		public int Version { get; init; }
		public string UpdatedBy { get; init; } = "";
		public DateTime UpdatedAt { get; init; }

		// whether the queue offers it right now
		public bool Offered { get; init; }

		public IReadOnlyList<PortalPlaylistMap> Maps { get; init; } = [];
	}

	public sealed record PortalPlaylistRating
	{
		public int BaseRating { get; init; }
		public int KFactor { get; init; }
		public int ExpansionStep { get; init; }
		public int ExpansionStepHigh { get; init; }
		public int ExpansionIntervalS { get; init; }
		public int HighEloThreshold { get; init; }
	}

	public sealed record PortalPlaylistList
	{
		public PortalPlaylistRating Rating { get; init; } = new();
		public IReadOnlyList<PortalPlaylist> Playlists { get; init; } = [];
	}

	public sealed record PortalFlagDraft
	{
		// the live revision, 0 before the first publish
		public int Revision { get; init; }

		public string DraftEtag { get; init; } = "";
		public IReadOnlyList<PortalDraftFlag> Flags { get; init; } = [];
	}

	public sealed record PortalFlagChange
	{
		public string Key { get; init; } = "";
		public string Label { get; init; } = "";

		public string Change { get; init; } = "";
		public IReadOnlyList<string> Fields { get; init; } = [];
		public PortalFlag? Before { get; init; }
		public PortalFlag? After { get; init; }
	}

	public sealed record PortalFlagChanges
	{
		public int? From { get; init; }
		public int? To { get; init; }
		public IReadOnlyList<PortalFlagChange> Changes { get; init; } = [];
	}

	public sealed record PortalFlagRevision
	{
		public int Number { get; init; }
		public DateTime CreatedAt { get; init; }
		public string CreatedBy { get; init; } = "";
		public string? Comment { get; init; }
		public int? RollbackOf { get; init; }
		public bool Live { get; init; }

		public JsonElement? Document { get; init; }
	}

	public sealed record PortalFlagComment
	{
		public string? Comment { get; init; }
	}

	public static class PortalCaseKinds
	{
		public const string Report = "report";
		public const string RuleMatch = "rule_match";

		public static readonly IReadOnlyList<string> All = ["report", "modules", "probes", "devices", "illegal_requests", "eac", "epic", "rule_match"];

		public static string Title(string kind) => kind switch
		{
			Report => "Player reports",
			RuleMatch => "Automated rules",
			_ => PortalReviewList.Find(kind)?.Title ?? kind
		};

		public static string ShortTitle(string kind) => kind switch
		{
			Report => "Reports",
			RuleMatch => "Rules",
			_ => PortalReviewList.Find(kind)?.ShortTitle ?? kind
		};

		public static string Icon(string kind) => kind switch
		{
			Report => "flag",
			RuleMatch => "workflow",
			"illegal_requests" => "swords",
			_ => PortalReviewList.IconOf(kind)
		};

		// anti-cheat and rule signals need anticheat.review, reports any staff permission
		public static bool IsAntiCheat(string kind) => kind != Report;
	}

	public sealed record PortalCaseGroup(IReadOnlyList<PortalCaseSignal> Signals)
	{
		public PortalCaseSignal First => Signals[0];
		public DateTime? FirstAt => Signals.Min(s => s.At);
		public DateTime? LastAt => Signals.Max(s => s.At);
	}

	// Repeated signals of one kind with the same text collapse into one row of a case, in the order they came
	public static class PortalCaseGroups
	{
		public static IReadOnlyList<PortalCaseGroup> Of(IEnumerable<PortalCaseSignal> signals) =>
			signals.GroupBy(KeyOf, StringComparer.Ordinal).Select(g => new PortalCaseGroup(g.ToArray())).ToArray();

		// reports, EAC and Epic findings carry evidence of their own, so each keeps a row
		public static string KeyOf(PortalCaseSignal s) => s.Kind switch
		{
			PortalCaseKinds.Report or "eac" or "epic" => s.Kind + ":" + s.Id,
			// one scan reports many modules at once, so they read as one table per match
			"modules" => String.Join('\u001f', s.Kind, s.MatchId),
			"illegal_requests" => String.Join('\u001f', s.Kind, s.Request, s.Detail, s.State),
			PortalCaseKinds.RuleMatch => String.Join('\u001f', s.Kind, s.RuleId, s.RuleVersion),
			_ => String.Join('\u001f', s.Kind, s.Reason)
		};
	}

	public static class PortalReportCategories
	{
		public static string Title(string? category) => category switch
		{
			"chat" => "Chat",
			"cheating" => "Cheating",
			"griefing" => "Griefing",
			"name" => "Offensive name",
			"harassment" => "Harassment",
			_ => "Other"
		};
	}

	public sealed record PortalCaseRow
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public DateTime AccountCreatedAt { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public int PriorCases { get; init; }
		public IReadOnlyDictionary<string, int> Waiting { get; init; } = new Dictionary<string, int>();
		public DateTime? FirstAt { get; init; }
		public DateTime? LastAt { get; init; }
		public PortalMember? ClaimedBy { get; init; }
		public DateTime? ClaimedAt { get; init; }
		public bool ClaimExpired { get; init; }
		public PortalCaseEscalation? Escalation { get; init; }
		public int Priority { get; init; }

		[JsonIgnore]
		public int WaitingTotal => Waiting.Values.Sum();
	}

	public sealed record PortalCaseList
	{
		public IReadOnlyList<PortalCaseRow> Cases { get; init; } = [];
		public int Total { get; init; }
	}

	public sealed record PortalCaseSummary
	{
		public long Id { get; init; }
		public string Status { get; init; } = "";
		public DateTime OpenedAt { get; init; }
		public PortalMember? ClaimedBy { get; init; }
		public DateTime? ClaimedAt { get; init; }
		public DateTime? LastActiveAt { get; init; }
		public bool ClaimExpired { get; init; }
		public PortalCaseEscalation? Escalation { get; init; }
		public DateTime? ClosedAt { get; init; }
		public PortalMember? ClosedBy { get; init; }
		public string? Outcome { get; init; }
		public string? Note { get; init; }
		public long? SanctionId { get; init; }
	}

	public sealed record PortalPlayerNote
	{
		public long Id { get; init; }
		public PortalMember Author { get; init; } = new PortalMember();
		public string Text { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public bool CanRemove { get; init; }
	}

	public sealed record PortalPlayerNotes
	{
		public IReadOnlyList<PortalPlayerNote> Notes { get; init; } = [];
	}

	public sealed record PortalWatch
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public PortalMember AddedBy { get; init; } = new PortalMember();
		public string Reason { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
	}

	public sealed record PortalWatchlist
	{
		public IReadOnlyList<PortalWatch> Players { get; init; } = [];
	}

	public sealed record PortalWatchFeedItem
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
		public DateTime At { get; init; }
		public PortalMember Player { get; init; } = new PortalMember();
		public string? Category { get; init; }
		public string? Reason { get; init; }
		public string? Type { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public string? Result { get; init; }
		public string? Client { get; init; }
		public string? Country { get; init; }
	}

	public sealed record PortalWatchFeed
	{
		public IReadOnlyList<PortalWatchFeedItem> Items { get; init; } = [];
	}

	public sealed record PortalCaseEscalation
	{
		public DateTime At { get; init; }
		public PortalMember? By { get; init; }
		public string Note { get; init; } = "";
	}

	public sealed record PortalStaffNotice
	{
		public long Id { get; init; }
		public string Kind { get; init; } = "";
		public PortalMember Player { get; init; } = new PortalMember();
		public long? CaseId { get; init; }
		public PortalMember? Actor { get; init; }
		public string? Note { get; init; }
		public DateTime CreatedAt { get; init; }
		public bool Seen { get; init; }
	}

	public sealed record PortalStaffNotices
	{
		public int Unseen { get; init; }
		public IReadOnlyList<PortalStaffNotice> Notices { get; init; } = [];
	}

	public sealed record PortalClaimedCase
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public PortalCaseSummary Case { get; init; } = new PortalCaseSummary();
	}

	public sealed record PortalCaseMessage
	{
		public long Id { get; init; }
		public PortalMember Author { get; init; } = new PortalMember();
		public string Content { get; init; } = "";
		public DateTime At { get; init; }
		public bool Deleted { get; init; }
		public string Part { get; init; } = "";
		public string? Translation { get; init; }
	}

	public sealed record PortalCaseSignal
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
		public DateTime? At { get; init; }
		public long? MatchId { get; init; }
		public long? LobbyId { get; init; }
		public PortalMember? Reporter { get; init; }
		public PortalReporterScore? ReporterScore { get; init; }
		public string? Category { get; init; }
		public string? MessageId { get; init; }
		public IReadOnlyList<PortalCaseMessage>? Conversation { get; init; }
		public bool? AfterPending { get; init; }
		public string? Reason { get; init; }
		public string? ModuleName { get; init; }
		public string? ModulePath { get; init; }
		public long? ModuleSize { get; init; }
		public string? Request { get; init; }
		public string? Detail { get; init; }
		public string? State { get; init; }
		public string? EacKind { get; init; }
		public bool? SelfReported { get; init; }
		public IReadOnlyList<PortalCaseEacWitness>? Witnesses { get; init; }
		public string? EpicReferenceId { get; init; }
		public string? EpicAction { get; init; }
		public DateTime? EpicPlacedAt { get; init; }
		public DateTime? EpicExpiresAt { get; init; }
		public IReadOnlyList<PortalCaseMedia>? Media { get; init; }
		public long? RuleId { get; init; }
		public string? RuleName { get; init; }
		public int? RuleVersion { get; init; }
		public string? Trigger { get; init; }
		public string? RuleOutcome { get; init; }
		public string? Actions { get; init; }
		public System.Text.Json.JsonElement? Facts { get; init; }
	}

	// Context for reviewers only, never shown to players
	public sealed record PortalReporterScore
	{
		public int Upheld { get; init; }
		public int Decided { get; init; }
		public string Band { get; init; } = "";
	}

	public sealed record PortalReporterScoreResponse
	{
		public PortalReporterScore ReporterScore { get; init; } = new PortalReporterScore();
	}

	public sealed record PortalCaseEacWitness
	{
		public PortalMember Reporter { get; init; } = new PortalMember();
		public PortalReporterScore ReporterScore { get; init; } = new PortalReporterScore();
		public DateTime At { get; init; }
		public int Action { get; init; }
		public int ReasonCode { get; init; }
		public int ViolationType { get; init; }
		public string Details { get; init; } = "";
	}

	public sealed record PortalCaseSanction
	{
		public long Id { get; init; }
		public string Type { get; init; } = "";
		public DateTime? ExpiresAt { get; init; }
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	public sealed record PortalCaseStanding
	{
		public DateTime AccountCreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
		public IReadOnlyList<PortalCaseSanction> ActiveSanctions { get; init; } = [];
		public int Sanctions { get; init; }
		public int OpenAppeals { get; init; }
		public IReadOnlyList<PortalCaseSummary> PriorCases { get; init; } = [];
	}

	public sealed record PortalCase
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public PortalCaseStanding Standing { get; init; } = new PortalCaseStanding();
		public PortalCaseSummary? Case { get; init; }
		public IReadOnlyList<PortalCaseSignal> Signals { get; init; } = [];
		public IReadOnlyList<PortalCaseSanction> SanctionsSinceSignal { get; init; } = [];
		public IReadOnlyList<PortalMatch> Matches { get; init; } = [];
	}

	public sealed record PortalCaseSignalRef
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
	}

	public sealed record PortalCloseCase
	{
		public IReadOnlyList<PortalCaseSignalRef> Signals { get; init; } = [];
		public string Outcome { get; init; } = "no_action";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public PortalSanctionRequest? Sanction { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Note { get; init; }
	}

	public sealed record PortalCaseClosed
	{
		public long CaseId { get; init; }
		public int Decided { get; init; }
		public long? SanctionId { get; init; }
	}

	public sealed record PortalClanSummary
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string Tag { get; init; } = "";
		public string? Description { get; init; }
		public PortalMember Owner { get; init; } = new PortalMember();
		public int MemberCount { get; init; }
		public int MemberLimit { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	public sealed record PortalClanCreated
	{
		public long GroupId { get; init; }
	}

	public sealed record PortalClanList
	{
		public IReadOnlyList<PortalClanSummary> Clans { get; init; } = [];
	}

	public sealed record PortalClanMember
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public string Rank { get; init; } = "";
		public DateTime JoinedAt { get; init; }
	}

	public sealed record PortalClanInvite
	{
		public PortalMember Player { get; init; } = new PortalMember();
		public PortalMember InvitedBy { get; init; } = new PortalMember();
		public DateTime CreatedAt { get; init; }
		public DateTime ExpiresAt { get; init; }
	}

	public sealed record PortalClanDetail
	{
		public PortalClanSummary Clan { get; init; } = new PortalClanSummary();
		public IReadOnlyList<PortalClanMember> Members { get; init; } = [];
		public IReadOnlyList<PortalClanInvite> Invites { get; init; } = [];
		public int DefaultMemberLimit { get; init; }
		public bool TagsUnrestricted { get; init; }
	}

	// The limits ClanActions and GroupRules check on the host
	public static class PortalClanRules
	{
		public const int NameMaxLength = 32;
		public const int TagMinLength = 2;
		public const int TagMaxLength = 5;
		public const int DescriptionMaxLength = 140;
		public const int MemberLimitMin = 2;
		public const int MemberLimitMax = 1000;

		// Checks only the length and a letter or digit at each end, the host checks the rest
		public static bool IsTagShape(string? tag) => tag != null && tag.Length >= TagMinLength && tag.Length <= TagMaxLength && !tag.Any(c => Char.IsWhiteSpace(c) || Char.IsControl(c) || c == '[' || c == ']');

		public static string RankText(string rank) => rank switch
		{
			"owner" => "Owner",
			"officer" => "Officer",
			"member" => "Member",
			_ => rank
		};
	}
}
