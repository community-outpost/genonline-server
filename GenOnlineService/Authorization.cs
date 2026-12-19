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

using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace GenOnlineService
{
	// Code checks these permissions, never role names, so a new role only changes the mapping below
	public static class Permissions
	{
		public const string ModerationKick = PermissionNames.ModerationKick;
		public const string ModerationWarn = PermissionNames.ModerationWarn;
		public const string ModerationBan = PermissionNames.ModerationBan;
		public const string ModerationMute = PermissionNames.ModerationMute;
		public const string ModerationRename = PermissionNames.ModerationRename;
		public const string ModerationOffencesManage = PermissionNames.ModerationOffencesManage;
		public const string ModerationStats = PermissionNames.ModerationStats;

		// A senior: sees, claims and decides the cases a holder escalated, and hands them back
		public const string ModerationEscalations = PermissionNames.ModerationEscalations;
		public const string ChatDeleteAny = PermissionNames.ChatDeleteAny;
		public const string ChatLogs = PermissionNames.ChatLogs;
		public const string ChatMessageAnyone = PermissionNames.ChatMessageAnyone;
		public const string ChatStaffBadge = PermissionNames.ChatStaffBadge;
		public const string ChatObserverEveryone = PermissionNames.ChatObserverEveryone;
		public const string NamesProtected = PermissionNames.NamesProtected;
		public const string NamesUnrestricted = PermissionNames.NamesUnrestricted;
		public const string SocialUnblockable = PermissionNames.SocialUnblockable;
		public const string RolesManage = PermissionNames.RolesManage;
		public const string ServerStats = PermissionNames.ServerStats;
		public const string AnnouncementsSend = PermissionNames.AnnouncementsSend;
		public const string TokensManage = PermissionNames.TokensManage;
		public const string AuditRead = PermissionNames.AuditRead;
		public const string SettingsManage = PermissionNames.SettingsManage;
		public const string FlagsManage = PermissionNames.FlagsManage;
		public const string PlaylistsManage = PermissionNames.PlaylistsManage;
		public const string LaddersManage = PermissionNames.LaddersManage;
		public const string ChannelsManage = PermissionNames.ChannelsManage;
		public const string BroadcastsManage = PermissionNames.BroadcastsManage;

		// Staff groups, their linked roles, member limits, and renaming, retagging or disbanding any clan
		public const string GroupsManage = PermissionNames.GroupsManage;

		// Picking a clan tag the reserved list refuses
		public const string ClansTagsUnrestricted = PermissionNames.ClansTagsUnrestricted;
		public const string ClansCreate = PermissionNames.ClansCreate;
		// Creating a clan before the account is old enough, or as staff for an owner who is not old enough yet
		public const string ClansAgeUnrestricted = PermissionNames.ClansAgeUnrestricted;

		public const string AnticheatReview = PermissionNames.AnticheatReview;

		public const string PlayersInspect = PermissionNames.PlayersInspect;

		public const string AccountsSupport = PermissionNames.AccountsSupport;

		public const string TextRulesManage = PermissionNames.TextRulesManage;

		public const string RulesManage = PermissionNames.RulesManage;

		public const string AppealsReview = PermissionNames.AppealsReview;

		// The bug reports, balance notes, feature requests and feedback players send from the game
		public const string FeedbackRead = PermissionNames.FeedbackRead;

		// Keeping a feedback report or marking it as spam, which lowers the daily feedback cap of a sender whose reports are often spam
		public const string FeedbackReview = PermissionNames.FeedbackReview;

		// A real delete, which only owner and admin hold, where lifting a sanction or archiving a rule keeps the row
		public const string SanctionsDelete = PermissionNames.SanctionsDelete;
		public const string RulesDelete = PermissionNames.RulesDelete;
		public const string IntegrationsDelete = PermissionNames.IntegrationsDelete;

		// Hosting a 12 slot lobby, a player permission that never marks staff
		public const string LobbyTwelveSlots = PermissionNames.LobbyTwelveSlots;

		// What the game's local API allows, held by players and never a mark of staff
		public const string LocalApiPrefix = "local_api.";
		public const string LocalApiMatch = PermissionNames.LocalApiMatch;
		public const string LocalApiStats = PermissionNames.LocalApiStats;
		public const string LocalApiEvents = PermissionNames.LocalApiEvents;
		public const string LocalApiInterest = PermissionNames.LocalApiInterest;
		public const string LocalApiCameraRead = PermissionNames.LocalApiCameraRead;
		public const string LocalApiChatRead = PermissionNames.LocalApiChatRead;
		public const string LocalApiChatSend = PermissionNames.LocalApiChatSend;
		public const string LocalApiQuery = PermissionNames.LocalApiQuery;
		public const string LocalApiCameraControl = PermissionNames.LocalApiCameraControl;
		public const string LocalApiReplayControl = PermissionNames.LocalApiReplayControl;
		public const string LocalApiObserve = PermissionNames.LocalApiObserve;
		public const string LocalApiLobbyRead = PermissionNames.LocalApiLobbyRead;
		public const string LocalApiLobbyControl = PermissionNames.LocalApiLobbyControl;
		public const string LocalApiLightingControl = PermissionNames.LocalApiLightingControl;

		// Machine permissions are held only by service accounts, never by a staff role
		public const string UsersRevoke = PermissionNames.UsersRevoke;
		public const string OpsDatabase = PermissionNames.OpsDatabase;
		public const string MatchHistoryRead = PermissionNames.MatchHistoryRead;
		public const string LobbiesRead = PermissionNames.LobbiesRead;

		// The connected players with where each one is: activity and lobby
		public const string PlayersRead = PermissionNames.PlayersRead;

		// The public stats and ratings of players by id, the batch route only
		public const string StatsRead = PermissionNames.StatsRead;

		// Held by the user account a bot runner signs in with, never by a staff role
		public const string BotsRun = PermissionNames.BotsRun;

		// The one list of every permission with its kind, labels and pages, from which every other permission set is read
		public static IReadOnlyList<PermissionDefinition> Registry { get; } =
		[
			Staff(ModerationKick, "Moderation", "Kick players", "Remove a player from a lobby or the service for now.") with { NeedsRank = true },
			Staff(ModerationWarn, "Moderation", "Warn players", "Give a player a warning that counts towards their offences.") with { NeedsRank = true },
			Staff(ModerationMute, "Moderation", "Mute players", "Stop a player from chatting, and lift the mute.") with { NeedsRank = true },
			Staff(ModerationBan, "Moderation", "Ban players", "Ban an account and lift the ban.") with { NeedsRank = true },
			Staff(ModerationRename, "Moderation", "Rename players", "Replace a name that breaks the rules with a placeholder.") with { NeedsRank = true },
			Staff(ModerationOffencesManage, "Moderation", "Manage offences", "Edit the offence ladder that decides what a repeated offence costs a player."),
			Staff(AppealsReview, "Moderation", "Review appeals", "Read the appeals of players. Deciding one that lifts or shortens a ban or mute also needs the ban or mute permission."),
			Staff(ModerationEscalations, "Moderation", "Review escalated cases", "See, claim and decide the cases other staff escalated for a second opinion, and hand them back."),
			Staff(ModerationStats, "Moderation", "Read moderator stats", "See per staff member how many decisions they made and how many were overturned, edited or escalated later."),
			Staff(AnticheatReview, "Moderation", "Review anti-cheat", "Read the anti-cheat review lists and mark rows reviewed."),
			Staff(RulesManage, "Moderation", "Manage automated rules", "Edit, preview and sweep the rules that send players to the inbox, kick, mute or ban them."),
			Staff(RulesDelete, "Moderation", "Delete automated rules", "Remove an automated rule for good, with its versions and recorded matches."),
			Staff(SanctionsDelete, "Moderation", "Delete sanctions", "Remove a sanction record for good, with its appeal and evidence. An active mute or ban ends first.") with { NeedsRank = true },
			Staff(TextRulesManage, "Moderation", "Manage text rules", "Change the word lists, exceptions and rules of the name and chat checks."),
			Staff(ChatDeleteAny, "Chat", "Delete any message", "Delete a message of any player.") with { NeedsRank = true },
			Staff(ChatLogs, "Chat", "Read chat logs", "Read the chat of public channels, lobbies and matches, never direct or group messages. Every read is audited."),
			Staff(ChatMessageAnyone, "Chat", "Message anyone", "Write to a player who blocked or muted direct messages.", pages: false),
			Feature(ChatObserverEveryone, "Chat", "Observer chat to everyone", "Chat to all players while observing a match. Never makes the role staff."),
			Staff(ChatStaffBadge, "Chat", "Staff badge in chat", "Show the role badge next to the name in chat.", pages: false),
			Staff(ChannelsManage, "Chat", "Manage channels", "Create and change chat channels."),
			// No page edits broadcasts, so it opens none
			Staff(BroadcastsManage, "Chat", "Manage broadcasts", "Create and change service broadcasts.", pages: false),
			Staff(GroupsManage, "Chat", "Manage groups", "Create staff groups and link roles to them, change member limits, and rename, retag or disband any clan. A group never grants a permission.") with { NeedsRank = true },
			Feature(ClansCreate, "Chat", "Create clans", "Create a clan. Never makes the role staff, so it can go to the everyone role to open clans to all players."),
			Feature(ClansAgeUnrestricted, "Chat", "Clans for new accounts", "Create a clan before the account is old enough, or as staff pick an owner who is not old enough yet. Never makes the role staff."),
			Staff(ClansTagsUnrestricted, "Chat", "Any clan tag", "Pick a clan tag the reserved list refuses, such as the tag of an official team.", pages: false),
			Staff(AnnouncementsSend, "Chat", "Send announcements", "Send an announcement to every connected player."),
			Staff(NamesProtected, "Players", "Reserved words in own name", "The name of this account may contain words the reserved word list refuses. The length and character rules still apply.", pages: false),
			Staff(NamesUnrestricted, "Players", "Any name", "Choose or give any name, also one the reserved word list refuses. The length and character rules still apply.", pages: false),
			Staff(SocialUnblockable, "Players", "Cannot be blocked", "Players cannot block this account.", pages: false),
			Staff(PlayersInspect, "Players", "Inspect players", "Read the sign-ins, devices, addresses and possible duplicate accounts of a player."),
			Staff(AccountsSupport, "Players", "Account support", "Reset the password or two-factor sign-in of a player, from the staff pages only.") with { StaffPagesOnly = true, NeedsRank = true },
			Staff(RolesManage, "Access", "Manage roles", "Create and edit roles below your own and give them to players.") with { NeedsRank = true },
			Staff(TokensManage, "Access", "Manage integration tokens", "Create integration accounts and their access tokens.") with { NeedsRank = true },
			Staff(IntegrationsDelete, "Access", "Delete integrations", "Remove an integration for good, with its tokens, clients and sign-ins."),
			Staff(AuditRead, "Server", "Read the audit log", "Read every audited staff action."),
			Staff(ServerStats, "Server", "Read server status", "See the live status of the service, lobbies and queues."),
			Staff(FeedbackRead, "Server", "Read player feedback", "Read the bug reports, balance notes, feature requests and feedback players send from the game."),
			Staff(FeedbackReview, "Server", "Review player feedback", "Keep feedback reports or mark them as spam. A player whose reports are often spam may send fewer a day."),
			Staff(SettingsManage, "Server", "Manage settings", "Change application settings such as the message of the day."),
			Staff(FlagsManage, "Server", "Manage game config", "Edit and publish the config and flags the game reads."),
			Staff(PlaylistsManage, "Server", "Manage playlists", "Edit the matchmaking playlists."),
			// No page edits ladders, so it opens none
			Staff(LaddersManage, "Server", "Manage ladders", "Edit the ladders.", pages: false),
			new(BotsRun, PermissionKind.Bot, "Server", "Run a bot", "Queue as a bot runner on a bot opponent playlist only. Never makes the role staff."),
			Feature(LobbyTwelveSlots, "Lobbies", "Host 12 slot lobbies", "Create lobbies with 12 slots. Anyone can join one."),
			Feature(LocalApiMatch, "Local API", "Match info", "Receive the match, match summary and UI state frames."),
			Feature(LocalApiStats, "Local API", "Statistics", "Receive the statistics snapshot and in-view statistics frames."),
			Feature(LocalApiEvents, "Local API", "Game events", "Receive the event frames."),
			Feature(LocalApiInterest, "Local API", "Interest map", "Receive the interest map frames."),
			Feature(LocalApiCameraRead, "Local API", "Read the camera", "Receive the camera frames."),
			Feature(LocalApiChatRead, "Local API", "Read chat", "Receive the chat message frames."),
			Feature(LocalApiChatSend, "Local API", "Send chat", "Send chat messages through the local API."),
			Feature(LocalApiQuery, "Local API", "Run queries", "Ask the catalog, object, objects, player and map queries."),
			Feature(LocalApiCameraControl, "Local API", "Control the camera", "Move and follow with the camera control and camera follow queries."),
			Feature(LocalApiReplayControl, "Local API", "Control replays", "Use the replay control query."),
			Feature(LocalApiObserve, "Local API", "Observe", "Use the observe query."),
			Feature(LocalApiLobbyRead, "Local API", "Read the lobby", "Receive the lobby state frames."),
			Feature(LocalApiLobbyControl, "Local API", "Control the lobby", "Use the lobby control query."),
			Feature(LocalApiLightingControl, "Local API", "Control the lighting", "Change the map lighting through the local API in LAN and online matches. Skirmish and replays never need it."),
			MachineOnly(UsersRevoke, "Revoke sign-ins", "End every sign-in of any user.") with { Privileged = true },
			MachineOnly(OpsDatabase, "Database operations", "Run the database maintenance operations.") with { Privileged = true },
			MachineOnly(MatchHistoryRead, "Read match history", "Read the finished matches and their results."),
			MachineOnly(LobbiesRead, "Read lobbies", "Read the open lobbies."),
			MachineOnly(PlayersRead, "Read connected players", "Read the connected players with their activity and lobby."),
			MachineOnly(StatsRead, "Read player stats", "Read the public stats and ratings of up to 100 players at a time.")
		];

		private static PermissionDefinition Staff(string name, string area, string label, string description, bool pages = true)
			=> new(name, PermissionKind.Staff, area, label, description) { OpensStaffPages = pages };

		private static PermissionDefinition Feature(string name, string area, string label, string description)
			=> new(name, PermissionKind.Feature, area, label, description);

		private static PermissionDefinition MachineOnly(string name, string label, string description)
			=> new(name, PermissionKind.Machine, "Integrations", label, description);

		private static readonly Dictionary<string, PermissionDefinition> s_byName = Registry.ToDictionary(p => p.Name, StringComparer.Ordinal);

		private static HashSet<string> Where(Func<PermissionDefinition, bool> predicate) => new(Registry.Where(predicate).Select(p => p.Name), StringComparer.Ordinal);

		public static PermissionDefinition? Find(string permission) => s_byName.GetValueOrDefault(permission);

		// What staff and the built-in staff roles hold: staff permissions and client features, never machine or bot ones
		public static readonly IReadOnlySet<string> Human = Where(p => p.Kind is PermissionKind.Staff or PermissionKind.Feature);

		public static readonly IReadOnlySet<string> Machine = Where(p => p.Kind == PermissionKind.Machine);

		// Permissions a custom role may carry although no built-in role does
		public static readonly IReadOnlySet<string> Bot = Where(p => p.Kind == PermissionKind.Bot);

		// Privileged permissions act on any user's account and are granted and minted only through the CLI on the host
		public static readonly IReadOnlySet<string> Privileged = Where(p => p.Privileged);

		// Human permissions that act only through the staff pages, so no service account is ever granted them
		public static readonly IReadOnlySet<string> StaffOnly = Where(p => p.StaffPagesOnly);

		// The permissions that open a page of the staff area, and so its door
		public static readonly IReadOnlySet<string> StaffPages = Where(p => p.OpensStaffPages);

		public static IEnumerable<string> All => Registry.Select(p => p.Name);

		public static bool IsLocalApi(string permission) => permission.StartsWith(LocalApiPrefix, StringComparison.Ordinal);

		// These permissions only switch on a client feature, so holding them alone never makes a user staff or gives rank
		public static bool ConfersNoStaff(string permission) => Find(permission)?.Kind is PermissionKind.Feature or PermissionKind.Bot;

		public static bool AnyStaff(IEnumerable<string> permissions) => permissions.Any(p => !ConfersNoStaff(p));

		public static bool NeedsRank(string permission) => Find(permission)?.NeedsRank == true;

		public static bool OpensStaffArea(IEnumerable<string> permissions) => permissions.Any(StaffPages.Contains);

		public static bool IsKnown(string permission) => s_byName.ContainsKey(permission);

		public static bool IsRoleAssignable(string permission) => Human.Contains(permission) || Bot.Contains(permission);

		public static bool IsMachine(string permission) => Machine.Contains(permission);

		public static bool IsPrivileged(string permission) => Privileged.Contains(permission);

		public static bool IsStaffOnly(string permission) => StaffOnly.Contains(permission);
	}

	public enum PermissionKind
	{
		// Staff work: holding one makes a role staff and gives it rank
		Staff,
		// Only switches on something in the game, so it never makes staff
		Feature,
		// Held by service accounts only, never by a role
		Machine,
		// Held by the account a bot runner signs in with
		Bot
	}

	public sealed record PermissionDefinition(string Name, PermissionKind Kind, string Area, string Label, string Description)
	{
		public bool Privileged { get; init; }

		// Never on a token: acts through the staff pages only
		public bool StaffPagesOnly { get; init; }

		// Opens a page of the staff area, which badge and name permissions never do
		public bool OpensStaffPages { get; init; }

		// Acts on another player only when the holder outranks them, so only a ranked role carries it
		public bool NeedsRank { get; init; }
	}

	// The in-memory copy is reloaded on the reconcile tick, so a change made in the database applies without a restart
	public static class StaffRoles
	{
		private static readonly ILogger s_log = AppLog.For(typeof(StaffRoles));

		public const string Moderator = RoleCatalog.Moderator;
		public const string Admin = RoleCatalog.Admin;

		// The top rank: admin's permissions, and the only rank above admin, so an owner manages admins. Granted with the
		// roles CLI only (nobody outranks it), and never by a sign-in provider (Database.Upstream drops it)
		public const string Owner = RoleCatalog.Owner;

		// Caster grants no permission and no rank, it only switches on client features through Features:roles
		public const string Caster = RoleCatalog.Caster;

		public const string Everyone = RoleCatalog.Everyone;

		// Staff rank decides who may moderate whom, it is the position of the highest role that carries a permission,
		// and a player without such a role ranks 0
		public const int AdminRank = RoleCatalog.AdminPosition;
		public const int OwnerRank = RoleCatalog.OwnerPosition;

		private static volatile RoleCatalog s_catalog = RoleCatalog.Defaults;
		private static volatile Dictionary<Int64, HashSet<string>> s_permissionsByUser = new();
		private static volatile Dictionary<Int64, HashSet<string>> s_rolesByUser = new();
		private static string s_lastUnknownRoles = String.Empty;

		public static RoleCatalog Catalog => s_catalog;

		public static IReadOnlyCollection<string> All => s_catalog.Assignable.Select(r => r.Name).ToList();

		public static bool IsKnown(string role) => s_catalog.IsKnown(role);

		public static bool IsStaff(string role) => s_catalog.IsStaff(role);

		public static bool HasPermission(Int64 userID, string permission)
		{
			return s_permissionsByUser.TryGetValue(userID, out HashSet<string>? permissions)
				? permissions.Contains(permission)
				: s_catalog.EveryoneRole.Permissions.Contains(permission);
		}

		// Only users with a role row, so a permission of the everyone role lists nobody
		public static IEnumerable<Int64> HoldersOf(string permission) => s_permissionsByUser.Where(p => p.Value.Contains(permission)).Select(p => p.Key);

		public static IReadOnlyCollection<string> PermissionsOf(Int64 userID)
		{
			return s_permissionsByUser.TryGetValue(userID, out HashSet<string>? permissions) ? permissions : s_catalog.EveryoneRole.Permissions;
		}

		public static int Rank(Int64 userID) => RankOf(RolesOf(userID));

		public static int RankOf(IEnumerable<string> roles) => s_catalog.RankOf(roles);

		public static int PositionOf(IEnumerable<string> roles) => s_catalog.PositionOf(roles);

		public static int StaffPosition(Int64 userID) => s_catalog.StaffPositionOf(RolesOf(userID));

		public static int StaffPositionOf(IEnumerable<string> roles) => s_catalog.StaffPositionOf(roles);

		// Only a strictly higher rank may act on a user, so staff never moderate their peers or seniors
		public static bool Outranks(int actorRank, Int64 targetID) => actorRank > Rank(targetID);

		public static bool CanModerate(Int64 actorID, Int64 targetID) => actorID != targetID && Outranks(Rank(actorID), targetID);

		// The roles of every user who holds one, as the last reload read them
		public static IReadOnlyDictionary<Int64, HashSet<string>> RolesByUser => s_rolesByUser;

		public static IReadOnlyCollection<string> RolesOf(Int64 userID)
		{
			return s_rolesByUser.TryGetValue(userID, out HashSet<string>? roles) ? roles : Array.Empty<string>();
		}

		// A role the service does not know grants nothing, so a typo in the database never widens access. Every player also
		// holds the everyone role.
		public static HashSet<string> PermissionsFor(IEnumerable<string> roles) => s_catalog.PermissionsFor(roles);

		public static async Task Reload(AppDbContext db)
		{
			// the definitions go first, so the user maps below are built with the roles as they are now
			RoleCatalog previousCatalog = s_catalog;
			s_catalog = await Database.StoredRoles.LoadCatalogAsync(db);
			List<UserRole> rows = await Database.Moderation.GetAllRoles(db);

			var next = rows
				.GroupBy(r => r.UserID)
				.ToDictionary(g => g.Key, g => PermissionsFor(g.Select(r => r.Role)));

			// the warning repeats only when the set of unknown roles changes, not on every reload
			string unknown = string.Join(", ", rows.Select(r => r.Role).Where(r => !IsKnown(r)).Distinct().OrderBy(r => r, StringComparer.Ordinal));
			if (unknown.Length > 0 && unknown != s_lastUnknownRoles)
			{
				s_log.LogWarning("Ignoring unknown staff role(s) {Roles} in user_roles", unknown);
			}

			s_lastUnknownRoles = unknown;
			Dictionary<Int64, HashSet<string>> previousRoles = s_rolesByUser;
			IReadOnlyDictionary<Int64, HashSet<string>> previousPermissions = s_permissionsByUser;
			// ranks go first, so a new permission holder is never moderatable as a player while the swap runs
			s_rolesByUser = rows
				.Where(r => IsKnown(r.Role))
				.GroupBy(r => r.UserID)
				.ToDictionary(g => g.Key, g => new HashSet<string>(g.Select(r => r.Role), StringComparer.Ordinal));
			s_permissionsByUser = next;

			// every role source writes user_roles, so this swap is the one place a feature list changes
			ClientFeatures.PublishChanges(previousCatalog, previousRoles, s_catalog, s_rolesByUser);
			PermissionUpdates.PublishChanges(previousCatalog, previousPermissions, s_catalog, next);
			RealtimeBadges.PublishChanges(previousCatalog, s_catalog);
			await GenOnlineService.Realtime.StaffGroupAudience.PublishChangesAsync(db, previousRoles, s_rolesByUser);
		}
	}

	// The audit actor of an HTTP caller: a session or a user's token acts as that user, a service account token as that account
	public static class CallerActors
	{
		public static Database.ModerationActor Of(ClaimsPrincipal user)
		{
			ClaimsIdentity? tokenIdentity = user.Identities.FirstOrDefault(i => i.IsAuthenticated && i.AuthenticationType == TokenPrincipal.AuthenticationType);
			if (tokenIdentity != null)
			{
				Int64? ownerID = Int64.TryParse(tokenIdentity.FindFirst(ApiTokenHandler.OwnerIDClaim)?.Value, out Int64 id) ? id : null;
				bool bService = tokenIdentity.FindFirst(ApiTokenHandler.OwnerKindClaim)?.Value == ApiTokenOwnerKinds.ServiceAccount;
				return new Database.ModerationActor
				{
					Kind = bService ? AuditActorKinds.ServiceAccount : AuditActorKinds.User,
					UserID = ownerID,
					Name = (bService ? "service_account:" : "user:") + ownerID,
					Source = ModerationSources.Api
				};
			}

			Int64? userID = Int64.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out Int64 subject) && subject > 0 ? subject : null;
			return new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = userID, Name = $"user:{userID}", Source = ModerationSources.Api };
		}
	}

	public static class PermissionPolicies
	{
		public const string Prefix = "perm:";

		// any one of the permissions is enough: perm:a|b
		public const char AnyOfSeparator = '|';

		public static string For(string permission) => Prefix + permission;

		public static string ForAny(IEnumerable<string> permissions) => Prefix + String.Join(AnyOfSeparator, permissions);

		// The permissions of a perm: policy, or none for any other policy
		public static IReadOnlyList<string> Of(string? policy) => policy != null && policy.StartsWith(Prefix, StringComparison.Ordinal) && policy.Length > Prefix.Length
			? policy.Substring(Prefix.Length).Split(AnyOfSeparator)
			: [];
	}

	// Any one of the permissions is enough, and a check that depends on the request stays in the action
	[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
	public sealed class RequirePermissionAttribute : AuthorizeAttribute
	{
		public RequirePermissionAttribute(params string[] anyOf) : base(PermissionPolicies.ForAny(PermissionGroups.Expand(anyOf)))
		{
			AnyOf = PermissionGroups.Expand(anyOf);
			if (AnyOf.Count == 0 || AnyOf.Any(p => !Permissions.IsKnown(p)))
			{
				throw new ArgumentException("RequirePermission names one or more known permissions or a PermissionGroups list.", nameof(anyOf));
			}
		}

		public IReadOnlyList<string> AnyOf { get; }
	}

	// Any permission that opens a staff page, for the staff area's own pages and the routes every page uses such as the overview and the top bar search
	[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
	public sealed class RequireStaffAreaAttribute : AuthorizeAttribute
	{
		public static readonly string AreaPolicy = PermissionPolicies.ForAny(Permissions.Registry.Where(p => p.OpensStaffPages).Select(p => p.Name));

		public RequireStaffAreaAttribute() : base(AreaPolicy)
		{
		}
	}

	// Identities created by the API token scheme use this authentication type and carry their permissions as claims
	public static class TokenPrincipal
	{
		public const string AuthenticationType = "gopat";
		public const string PermissionClaim = "go_permission";
	}

	public sealed class PermissionRequirement : IAuthorizationRequirement
	{
		public PermissionRequirement(params string[] anyOf)
		{
			AnyOf = anyOf;
		}

		public IReadOnlyList<string> AnyOf { get; }

		// the one a refusal names
		public string Permission => AnyOf[0];
	}

	public sealed class PermissionPolicyProvider : IAuthorizationPolicyProvider
	{
		private readonly DefaultAuthorizationPolicyProvider m_fallback;

		public PermissionPolicyProvider(IOptions<AuthorizationOptions> options)
		{
			m_fallback = new DefaultAuthorizationPolicyProvider(options);
		}

		public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => m_fallback.GetDefaultPolicyAsync();

		public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => m_fallback.GetFallbackPolicyAsync();

		public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
		{
			IReadOnlyList<string> anyOf = PermissionPolicies.Of(policyName);
			if (anyOf.Count > 0)
			{
				AuthorizationPolicy policy = new AuthorizationPolicyBuilder()
					.RequireAuthenticatedUser()
					.AddRequirements(new PermissionRequirement(anyOf.ToArray()))
					.Build();
				return Task.FromResult<AuthorizationPolicy?>(policy);
			}

			return m_fallback.GetPolicyAsync(policyName);
		}
	}

	public sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
	{
		protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
		{
			// the identity type is set by the scheme that authenticated it, so a claim inside a token can never fake it
			ClaimsIdentity? tokenIdentity = context.User.Identities.FirstOrDefault(i => i.IsAuthenticated && i.AuthenticationType == TokenPrincipal.AuthenticationType);
			if (tokenIdentity != null)
			{
				if (requirement.AnyOf.Any(permission => tokenIdentity.HasClaim(TokenPrincipal.PermissionClaim, permission)))
				{
					context.Succeed(requirement);
				}

				return Task.CompletedTask;
			}

			// a third-party app the player signed in to never acts with the player's staff permissions: consenting to a lookalike app
			// must not hand it an admin's powers. The claim comes from the session scheme, never from the token
			if (context.User.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == GenOnlineService.Identity.SessionTokenHandler.AuthenticationType
				&& i.HasClaim(c => c.Type == GenOnlineService.Identity.SessionTokenHandler.ThirdPartyClaim)))
			{
				return Task.CompletedTask;
			}

			string? subject = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
			if (Int64.TryParse(subject, out Int64 userID) && userID > 0 && requirement.AnyOf.Any(permission => StaffRoles.HasPermission(userID, permission)))
			{
				context.Succeed(requirement);
			}

			return Task.CompletedTask;
		}
	}
}
