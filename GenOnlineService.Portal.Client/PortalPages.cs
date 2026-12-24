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

namespace GenOnlineService.Portal.Client
{
	// One staff page that the sidebar and the page gate both read, Permission is the any-of list the host checks for its main data and empty means any staff member
	public sealed record PortalPage(string Name, string Route, string Label, string Permission, bool InSidebar = true)
	{
		public bool Allows(PortalSessionInfo session) => Permission.Length == 0 ? session.Staff : session.CanAny(Permission);
	}

	public static class PortalPages
	{
		public static readonly PortalPage Overview = new(nameof(Overview), PortalRoutes.OverviewPage, "Overview", "");
		// The inbox lists the reports and cases and the appeals, which stay reachable by their own routes
		public static readonly PortalPage Inbox = new(nameof(Inbox), PortalRoutes.InboxPage, "Inbox", PermissionGroups.Cases + "|" + PermissionNames.AppealsReview);
		// The community and moderation rules hubs hold the pages that stay reachable by their own routes, which redirect to the hub
		public static readonly PortalPage Community = new(nameof(Community), PortalRoutes.CommunityPage, "Community", PermissionNames.AnnouncementsSend + "|" + PermissionNames.SettingsManage + "|" + PermissionNames.ChannelsManage);
		public static readonly PortalPage ModerationRules = new(nameof(ModerationRules), PortalRoutes.ModerationRulesPage, "Moderation rules", PermissionNames.RulesManage + "|" + PermissionNames.TextRulesManage + "|" + PermissionNames.ModerationOffencesManage);
		public static readonly PortalPage Live = new(nameof(Live), PortalRoutes.LivePage, "Live", PermissionGroups.Moderate + "|" + PermissionNames.ServerStats + "|" + PermissionGroups.ChatModeration);
		public static readonly PortalPage StaffChat = new(nameof(StaffChat), PortalRoutes.StaffChatPage, "Staff chat", "");
		public static readonly PortalPage Cases = new(nameof(Cases), PortalRoutes.CasesPage, "Reports and cases", PermissionGroups.Cases, false);
		public static readonly PortalPage Watchlist = new(nameof(Watchlist), PortalRoutes.WatchlistPage, "Watchlist", PermissionGroups.Moderate);
		public static readonly PortalPage Appeals = new(nameof(Appeals), PortalRoutes.AppealsPage, "Appeals", PermissionNames.AppealsReview, false);
		public static readonly PortalPage ChatLogs = new(nameof(ChatLogs), PortalRoutes.ChatLogsPage, "Chat logs", PermissionNames.ChatLogs);
		public static readonly PortalPage TextRules = new(nameof(TextRules), PortalRoutes.TextRulesPage, "Chat filter", PermissionNames.TextRulesManage, false);
		public static readonly PortalPage Offences = new(nameof(Offences), PortalRoutes.OffencesPage, "Offences", PermissionNames.ModerationOffencesManage, false);
		public static readonly PortalPage ModeratorStats = new(nameof(ModeratorStats), PortalRoutes.ModeratorStatsPage, "Moderator stats", PermissionNames.ModerationStats);
		// The host lists players for any staff member, but each player page needs PlayerRecords, so the list asks for it too
		public static readonly PortalPage Players = new(nameof(Players), PortalRoutes.PlayersPage, "Players", PermissionGroups.PlayerRecords);
		public static readonly PortalPage Matches = new(nameof(Matches), PortalRoutes.MatchesPage, "Matches", PermissionGroups.PlayerRecords);
		public static readonly PortalPage Leaderboards = new(nameof(Leaderboards), PortalRoutes.LeaderboardsPage, "Leaderboards", "");
		public static readonly PortalPage Investigate = new(nameof(Investigate), PortalRoutes.InvestigatePage, "By device or address", PermissionNames.PlayersInspect, false);
		public static readonly PortalPage Rules = new(nameof(Rules), PortalRoutes.RulesPage, "Rules", PermissionNames.RulesManage, false);
		public static readonly PortalPage RuleMatches = new(nameof(RuleMatches), PortalRoutes.RuleMatchesPage, "Rule hits", PermissionNames.AnticheatReview);
		public static readonly PortalPage Announcements = new(nameof(Announcements), PortalRoutes.AnnouncementsPage, "Announcements", PermissionNames.AnnouncementsSend, false);
		public static readonly PortalPage Settings = new(nameof(Settings), PortalRoutes.SettingsPage, "Message of the day", PermissionNames.SettingsManage, false);
		public static readonly PortalPage Rooms = new(nameof(Rooms), PortalRoutes.RoomsPage, "Chat rooms", PermissionNames.ChannelsManage, false);
		public static readonly PortalPage Clans = new(nameof(Clans), PortalRoutes.ClansPage, "Clans", PermissionNames.GroupsManage);
		public static readonly PortalPage Config = new(nameof(Config), PortalRoutes.ConfigPage, "Game config", PermissionNames.FlagsManage);
		public static readonly PortalPage Playlists = new(nameof(Playlists), PortalRoutes.PlaylistsPage, "Playlists", PermissionNames.PlaylistsManage);
		public static readonly PortalPage Feedback = new(nameof(Feedback), PortalRoutes.FeedbackPage, "Feedback", PermissionNames.FeedbackRead);
		public static readonly PortalPage Roles = new(nameof(Roles), PortalRoutes.RolesPage, "Roles", PermissionNames.RolesManage);
		public static readonly PortalPage Integrations = new(nameof(Integrations), PortalRoutes.IntegrationsPage, "Integrations", PermissionNames.TokensManage);
		public static readonly PortalPage Audit = new(nameof(Audit), PortalRoutes.AuditPage, "Audit log", PermissionNames.AuditRead);

		public static IReadOnlyList<PortalPage> All { get; } =
		[
			Overview, Inbox, Community, ModerationRules, Live, StaffChat, Cases, Watchlist, Appeals, ChatLogs, TextRules, Offences, ModeratorStats, Players, Matches, Leaderboards, Investigate,
			Rules, RuleMatches, Announcements, Settings, Rooms, Clans, Config, Playlists, Feedback, Roles, Integrations, Audit
		];

		// The page a path belongs to, such as /admin/clans/5 to Clans, so a crumb never has to name pages itself
		public static PortalPage? ByPath(string path) =>
			All.Where(p => p != Overview && (path == p.Route || path.StartsWith(p.Route + "/", StringComparison.Ordinal))).OrderByDescending(p => p.Route.Length).FirstOrDefault();

		// A sidebar group shows when any of its pages does
		public static bool Any(PortalSessionInfo session, params PortalPage[] pages) => pages.Any(p => p.Allows(session));
	}
}
