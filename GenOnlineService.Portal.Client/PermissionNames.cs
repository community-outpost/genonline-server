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

namespace GenOnlineService
{
	// The service and the staff portal share these names, so each permission name is declared once
	public static class PermissionNames
	{
		public const string ModerationKick = "moderation.kick";
		public const string ModerationWarn = "moderation.warn";
		public const string ModerationBan = "moderation.ban";
		public const string ModerationMute = "moderation.mute";
		public const string ModerationRename = "moderation.rename";
		public const string ModerationOffencesManage = "moderation.offences_manage";
		public const string ModerationStats = "moderation.stats";
		public const string ModerationEscalations = "moderation.escalations";
		public const string ChatDeleteAny = "chat.delete_any";
		public const string ChatLogs = "chat.logs";
		public const string ChatMessageAnyone = "chat.message_anyone";
		public const string ChatStaffBadge = "chat.staff_badge";
		public const string ChatObserverEveryone = "chat.observer_everyone";
		public const string NamesProtected = "names.protected";
		public const string NamesUnrestricted = "names.unrestricted";
		public const string SocialUnblockable = "social.unblockable";
		public const string RolesManage = "roles.manage";
		public const string ServerStats = "server.stats";
		public const string AnnouncementsSend = "announcements.send";
		public const string TokensManage = "tokens.manage";
		public const string AuditRead = "audit.read";
		public const string SettingsManage = "settings.manage";
		public const string FlagsManage = "flags.manage";
		public const string PlaylistsManage = "playlists.manage";
		public const string LaddersManage = "ladders.manage";
		public const string ChannelsManage = "channels.manage";
		public const string BroadcastsManage = "broadcasts.manage";
		public const string GroupsManage = "groups.manage";
		public const string ClansTagsUnrestricted = "clans.tags_unrestricted";
		public const string ClansCreate = "clans.create";
		public const string ClansAgeUnrestricted = "clans.age_unrestricted";
		public const string AnticheatReview = "anticheat.review";
		public const string PlayersInspect = "players.inspect";
		public const string AccountsSupport = "accounts.support";
		public const string TextRulesManage = "textrules.manage";
		public const string RulesManage = "rules.manage";
		public const string AppealsReview = "appeals.review";
		public const string FeedbackRead = "feedback.read";
		public const string FeedbackReview = "feedback.review";
		public const string SanctionsDelete = "sanctions.delete";
		public const string RulesDelete = "rules.delete";
		public const string IntegrationsDelete = "integrations.delete";
		public const string LobbyTwelveSlots = "lobby.twelve_slots";
		public const string LocalApiMatch = "local_api.match";
		public const string LocalApiStats = "local_api.stats";
		public const string LocalApiEvents = "local_api.events";
		public const string LocalApiInterest = "local_api.interest";
		public const string LocalApiCameraRead = "local_api.camera.read";
		public const string LocalApiChatRead = "local_api.chat.read";
		public const string LocalApiChatSend = "local_api.chat.send";
		public const string LocalApiQuery = "local_api.query";
		public const string LocalApiCameraControl = "local_api.camera.control";
		public const string LocalApiReplayControl = "local_api.replay.control";
		public const string LocalApiObserve = "local_api.observe";
		public const string LocalApiLobbyRead = "local_api.lobby.read";
		public const string LocalApiLobbyControl = "local_api.lobby.control";
		public const string LocalApiLightingControl = "local_api.lighting.control";
		public const string UsersRevoke = "users.revoke";
		public const string OpsDatabase = "ops.database";
		public const string MatchHistoryRead = "match_history.read";
		public const string LobbiesRead = "lobbies.read";
		public const string PlayersRead = "players.read";
		public const string StatsRead = "stats.read";
		public const string BotsRun = "bots.run";
	}

	// Any-of permission lists for staff routes that serve more than one kind of staff work, joined with | so each fits in one RequirePermission attribute
	public static class PermissionGroups
	{
		// The moderation actions on a player: notes, the watchlist and reports
		public const string Moderate = PermissionNames.ModerationKick + "|" + PermissionNames.ModerationWarn + "|" + PermissionNames.ModerationMute + "|" + PermissionNames.ModerationBan;

		// The case queue: reports for moderators, anti-cheat and rule matches for reviewers
		public const string Cases = Moderate + "|" + PermissionNames.AnticheatReview;

		// A player's record as staff see it (page, matches, connection reports, reporter score), for everyone who decides about a player
		public const string PlayerRecords = Cases + "|" + PermissionNames.ModerationRename + "|" + PermissionNames.AppealsReview + "|" + PermissionNames.PlayersInspect
			+ "|" + PermissionNames.AccountsSupport + "|" + PermissionNames.ModerationEscalations;

		// Watching and steering live chat rooms
		public const string ChatModeration = PermissionNames.ModerationMute + "|" + PermissionNames.ChatDeleteAny + "|" + PermissionNames.ChatLogs;

		public static IReadOnlyList<string> Expand(IEnumerable<string> permissionsOrGroups)
			=> permissionsOrGroups.SelectMany(p => p.Split('|')).Distinct(StringComparer.Ordinal).ToList();
	}
}
