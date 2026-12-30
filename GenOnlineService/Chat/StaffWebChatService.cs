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

using GenOnlineService.Contracts;
using GenOnlineService.Api;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// The chat of the staff portal. A staff member reads the public rooms and their own staff groups, groups, clan and direct messages as the realtime hub serves them,
	// and with chat.logs also every lobby and match. Lines go out under the rules of the hub (ChatSending), without a realtime session, so an open chat client or game stays connected
	public sealed class StaffWebChatService
	{
		private readonly PlayerCards m_cards;
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly ChatRepository m_messages;
		private readonly ChatLogRepository m_logs;
		private readonly SocialRepository m_social;
		private readonly GroupRepository m_groups;
		private readonly Rooms.RoomService m_rooms;
		private readonly ChatLogService m_chatLogs;
		private readonly ChatSending m_sending;
		private readonly SessionRegistry m_sessions;
		private readonly IMessageNotices m_notices;
		private readonly LobbyManager? m_lobbies;
		private readonly SanctionRepository m_sanctions;
		private readonly TextRules.TextRuleService m_textRules;

		// without a lobby manager no lobby or match is live
		public StaffWebChatService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, StaffRoleMap staffRoles, AuditRepository audit, Names.LiveNames liveNames, ChatRepository messages, ChatLogRepository logs, SocialRepository social, GroupRepository groups, Rooms.RoomService rooms, ChatLogService chatLogs, ChatSending sending, SessionRegistry sessions, IMessageNotices notices, SanctionRepository sanctions, TextRules.TextRuleService textRules, LobbyManager? lobbies = null)
		{
			m_cards = cards;
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_textRules = textRules;
			m_sanctions = sanctions;
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_messages = messages;
			m_logs = logs;
			m_social = social;
			m_groups = groups;
			m_rooms = rooms;
			m_chatLogs = chatLogs;
			m_sending = sending;
			m_sessions = sessions;
			m_notices = notices;
			m_lobbies = lobbies;
		}

		public const int DefaultLimit = 50;

		// Lobbies and matches without a live lobby stay listed this long after their last line
		public static readonly TimeSpan RecentRooms = TimeSpan.FromHours(2);

		// A translation or a deletion this soon after a line reaches the open pages
		public static readonly TimeSpan LiveLookBack = TimeSpan.FromSeconds(20);

		// A page that was cut off for longer than this misses the removals from before it
		public static readonly TimeSpan AwayMax = TimeSpan.FromDays(7);

		// A new group reaches the stream this late, which has to stay inside LiveLookBack. A group line is never sent on a membership older than the poll that found it
		public static readonly TimeSpan GroupsReload = TimeSpan.FromSeconds(15);

		// The sign-in cookie holds the session, so the service never hears of a sign-out: the stream ends this soon, and the page opens it again with the cookie it has then
		public static readonly TimeSpan LiveDuration = TimeSpan.FromMinutes(1);

		// When the stream of a chat log reader last ran and the message id its audit entry names, so a reconnect is not audited again
		// shortcut: kept per service copy, so a reconnect that lands on another copy is audited once more
		private readonly ConcurrentDictionary<long, (DateTime At, long From)> m_viewing = new();
		internal static readonly TimeSpan ViewingGap = TimeSpan.FromMinutes(1);

		// The message id the audited viewing of this reader started at, or null when this stream starts a new one: after a gap, or from further back than the entry says
		internal long? ViewingFrom(long me, long start, DateTime now) =>
			m_viewing.TryGetValue(me, out (DateTime At, long From) viewing) && now - viewing.At < ViewingGap && start >= viewing.From ? viewing.From : null;

		internal void Viewing(long me, long from, DateTime now) => m_viewing[me] = (now, from);

		// The permissions of the live lobby list, GET /api/v1/admin/lobbies
		private static readonly IReadOnlyList<string> s_lobbyReaders = PermissionGroups.Expand([PermissionGroups.Moderate, Permissions.ServerStats]);

		private bool SeesPlaces(long me) => m_staffRoles.PermissionsOf(me).Any(s_lobbyReaders.Contains);

		private bool ReadsLogs(long me) => m_staffRoles.HasPermission(me, Permissions.ChatLogs);

		public static bool IsPublic(ChatMessage row) => row.Kind is ChatMessageKinds.Channel or ChatMessageKinds.Lobby or ChatMessageKinds.Match;

		// During a handover some matches still run on the other copy. A lobby that this copy took over counts as it is here
		private IEnumerable<Lobby> Matches()
		{
			IReadOnlyList<Lobby> own = m_lobbies?.GetLobbies().ToList() ?? [];
			return own.Concat(Failover.RealtimeLiveState.ForeignMatches().Where(f => own.All(l => l.LobbyID != f.LobbyID)));
		}

		// The game never delivers a group line to the others in the running match of its writer, so the portal shows it without its text until the match is over
		private bool HeldInMatch(ChatMessage row, long me) =>
			row.Kind == ChatMessageKinds.Group && row.SenderID != me && Matches().Any(l => row.CreatedAt >= l.TimeStarted && l.InStartedMatchWith(me, row.SenderID));

		// What the history shows of a line the caller has access to: nothing a blocked player wrote, and a direct conversation with a blocked player only when staff are in it
		private bool Visible(ChatMessage row, long me, bool logs, HashSet<long> blocked) => row.Kind switch
		{
			ChatMessageKinds.Channel => logs || !blocked.Contains(row.SenderID),
			ChatMessageKinds.Lobby or ChatMessageKinds.Match => logs,
			ChatMessageKinds.Direct => (row.SenderID == me ? row.RecipientID ?? 0 : row.SenderID) is long other && (!blocked.Contains(other) || m_staffRoles.IsStaffConversation(me, other)),
			_ => !blocked.Contains(row.SenderID)
		};

		// A deleted line keeps its text only in the public chat and only for staff who may read the chat logs, and a held line has none yet
		private PortalWebChatLine LineOf(ChatMessage row, long me, bool logs, IReadOnlyDictionary<long, (string Name, int Tag)> names)
		{
			PortalChatLogLine line = StaffChatLogs.LineOf(row, names) with { Conversation = RealtimeHub.ConversationIDOf(row, me) };
			bool held = row.DeletedAt == null && HeldInMatch(row, me);
			if (held || (row.DeletedAt != null && !(logs && IsPublic(row))))
			{
				line = line with { Text = "", Translation = null };
			}
			return new PortalWebChatLine
			{
				Line = line,
				Held = held,
				Badges = m_cards.DisplayTagsOf(row.SenderID, real: true).Badges,
				Hits = StaffChatHits.Of(line.Text, m_textRules.Current),
				TranslationHits = StaffChatHits.Of(line.Translation, m_textRules.Current)
			};
		}

		// A player who picks a room with enabled children sits in one of them, so a line in the room itself reaches nobody
		private static bool HoldsPlayers(RoomCatalogEntry room) => room.TargetRoomID == room.ID;

		public async Task<PortalWebChatRooms> RoomsAsync(long me, DateTime now, CancellationToken cancellationToken = default)
		{
			bool logs = ReadsLogs(me);
			List<PortalWebChatRoom> rooms = [];
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			HashSet<long> blocked = await m_social.BlockedEitherWay(db, me);

			List<Database.GroupInfo> groups = await m_groups.GetGroupsOf(db, me, m_staffRoles.RolesOf(me), cancellationToken);
			Dictionary<long, Database.GroupConversation> activity = (await m_messages.GetGroupConversations(db, me, groups.Select(g => g.Group.ID).ToArray(), blocked, cancellationToken)).ToDictionary(c => c.GroupID);
			rooms.AddRange(groups.Select(g => new PortalWebChatRoom
			{
				Conversation = Database.Chat.GroupConversationKey(g.Group.ID),
				Kind = g.Group.Kind switch { GroupKind.Staff => PortalWebChatKinds.Staff, GroupKind.Clan => PortalWebChatKinds.Clan, _ => PortalWebChatKinds.Group },
				Name = String.IsNullOrEmpty(g.Group.Name) ? "Group " + g.Group.ID.ToString(CultureInfo.InvariantCulture) : g.Group.Name,
				Detail = GroupAudience.Of(m_staffRoles, g) is { Count: var people } ? people == 1 ? "1 member" : people.ToString(CultureInfo.InvariantCulture) + " members" : null,
				Unread = activity[g.Group.ID].Unread,
				LastAt = Utc(activity[g.Group.ID].Last?.CreatedAt),
				CanPost = true
			}));

			rooms.AddRange(m_rooms.Current.Rooms.Where(HoldsPlayers).Select(r => new PortalWebChatRoom { Conversation = Database.Chat.ChannelConversationKey(r.ID), Kind = PortalWebChatKinds.Channel, Name = r.Name, Detail = r.Locked ? "locked" : null, CanPost = true }));

			List<Database.DirectConversation> direct = await RealtimeHub.ListedDirectConversationsAsync(m_staffRoles, m_messages, m_social, db, me, blocked);
			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, direct.Select(d => d.OtherUserID));
			rooms.AddRange(direct.Where(d => names.ContainsKey(d.OtherUserID)).Select(d => new PortalWebChatRoom
			{
				Conversation = Database.Chat.DirectConversationKey(d.OtherUserID),
				Kind = PortalWebChatKinds.Direct,
				Name = FullName(names[d.OtherUserID]),
				Unread = d.Unread,
				LastAt = Utc(d.Last.CreatedAt),
				CanPost = true
			}));

			if (logs)
			{
				rooms.AddRange(await GamesAsync(db, SeesPlaces(me), now, cancellationToken));
			}

			Sanction? mute = await m_sanctions.GetActiveMute(db, me);
			// the list ends after the newest conversations, the badge counts them all
			int unread = direct.Count < RealtimeHub.DirectConversationsMax ? rooms.Where(r => r.Kind is PortalWebChatKinds.Staff or PortalWebChatKinds.Direct).Sum(r => r.Unread) : await UnreadAsync(db, me, cancellationToken);
			return new PortalWebChatRooms { Rooms = rooms, Unread = unread, ReadsLogs = logs, CanTranslate = m_chatLogs.Translator != null, CanTranslatePrivate = m_chatLogs.Translator?.TranslatesPrivate == true, Muted = mute != null, MutedUntil = Utc(mute?.ExpiresAt), MaxLength = RealtimeHub.ChatMaxLength };
		}

		// The badge of the sidebar: direct messages and staff groups, the conversations somebody waits for an answer in
		public async Task<int> UnreadAsync(AppDbContext db, long me, CancellationToken cancellationToken = default)
		{
			// every open portal page asks this every few seconds, so it only counts: no group members, no last lines, no names
			HashSet<long> blocked = await m_social.BlockedEitherWay(db, me);
			long[] staff = await m_messages.GetStaffGroupIdsOf(db, me, m_staffRoles.RolesOf(me), cancellationToken);
			Dictionary<long, int> direct = await m_messages.GetUnreadDirect(db, me, null, cancellationToken);
			// as the list of conversations: with staff, or with a friend who is not blocked
			HashSet<long> friends = direct.Keys.All(other => m_staffRoles.IsStaffConversation(me, other)) ? [] : await m_social.GetFriends(db, me);
			return (await m_messages.GetUnreadGroups(db, me, staff, blocked, cancellationToken)).Values.Sum()
				+ direct.Where(d => m_staffRoles.IsStaffConversation(me, d.Key) || (friends.Contains(d.Key) && !blocked.Contains(d.Key))).Sum(d => d.Value);
		}

		// The live lobbies of this copy, with the people in them only for those who may open the live lobby list, then the lobbies and matches that chatted lately
		private async Task<List<PortalWebChatRoom>> GamesAsync(AppDbContext db, bool places, DateTime now, CancellationToken cancellationToken)
		{
			Dictionary<string, PortalChatConversation> recent = (await m_chatLogs.ConversationsAsync(cancellationToken)).Recent.ToDictionary(c => c.Conversation);
			List<(Lobby Lobby, long[] People)> live = (m_lobbies?.GetLobbies() ?? []).Where(l => l.State is ELobbyState.GAME_SETUP or ELobbyState.COUNTDOWN or ELobbyState.INGAME)
				.Select(l => (l, places ? l.Members.ToArray().Where(m => m != null && m.IsHuman()).Select(m => m.UserID).ToArray() : [])).ToList();
			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, live.SelectMany(l => l.People));

			List<PortalWebChatRoom> rooms = [];
			foreach ((Lobby lobby, long[] people) in live)
			{
				bool match = lobby.State == ELobbyState.INGAME && lobby.MatchID != 0;
				string key = match ? Database.Chat.MatchConversationKey((long)lobby.MatchID) : RealtimeGroups.Lobby(lobby.LobbyID);
				rooms.Add(new PortalWebChatRoom
				{
					Conversation = key,
					Kind = match ? PortalWebChatKinds.Match : PortalWebChatKinds.Lobby,
					Name = String.IsNullOrEmpty(lobby.Name) ? PortalWords.Conversation(key) : lobby.Name,
					Detail = String.IsNullOrEmpty(lobby.MapName) ? null : lobby.MapName,
					LastAt = recent.GetValueOrDefault(key)?.LastAt,
					Players = people.Where(names.ContainsKey).Select(id => new PortalWebChatPlayer { Id = id, Name = names[id].Name, Tag = PlayerTags.Of(names[id].Tag) }).ToList()
				});
			}
			HashSet<string> listed = rooms.Select(r => r.Conversation).ToHashSet();
			rooms.AddRange(recent.Values.Where(c => !listed.Contains(c.Conversation) && c.LastAt >= now - RecentRooms).Select(c => new PortalWebChatRoom
			{
				Conversation = c.Conversation,
				Kind = c.Conversation.StartsWith(Database.Chat.MatchConversationPrefix, StringComparison.Ordinal) ? PortalWebChatKinds.Match : PortalWebChatKinds.Lobby,
				// the service forgets the name of a closed lobby
				Name = String.IsNullOrEmpty(c.Name) ? PortalWords.Conversation(c.Conversation) : c.Name,
				Detail = c.Detail ?? "closed",
				LastAt = c.LastAt
			}));
			return rooms;
		}

		// One conversation, or with chat.logs the public lines of one player. Reads of the chat log are audited as on the chat log page
		public async Task<(PortalWebChatPage? Page, Failure? Failure)> HistoryAsync(Database.ModerationActor actor, long me, string? conversation, string? userID, string? beforeID, string? limitText, CancellationToken cancellationToken = default)
		{
			bool logs = ReadsLogs(me);
			bool own = conversation != null && (conversation.StartsWith(Database.Chat.GroupConversationPrefix, StringComparison.Ordinal) || conversation.StartsWith(Database.Chat.DirectConversationPrefix, StringComparison.Ordinal));
			// the shared filter checks every field; it refuses private conversations, which are read below
			(ChatLogFilter? filter, Failure? failure) = StaffChatLogs.ReadFilter(own ? null : conversation, own ? null : userID, null, null, beforeID, limitText);
			if (failure != null)
			{
				return (null, failure);
			}
			if (conversation == null && filter!.UserID == null)
			{
				return (null, Result.Invalid("conversation"));
			}
			// one more line than asked for tells whether older ones exist
			int limit = Math.Min(filter!.Limit, Database.Chat.MaximumPageSize);

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatMessage> rows;
			bool more;
			if (!own && logs)
			{
				rows = await m_logs.GetLog(db, filter.Kind, filter.ConversationID, filter.UserID, null, null, filter.BeforeID, limit + 1, cancellationToken);
				await m_audit.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, StaffChatLogs.AuditDetails(filter with { Limit = limit }));
				more = rows.Count > limit;
				rows = rows.Take(limit).ToList();
			}
			else
			{
				HashSet<long> blocked = await m_social.BlockedEitherWay(db, me);
				Database.ChatPage page;
				if (!own)
				{
					// what every player reads in a public room; lobbies, matches and the lines of one player are the chat log
					if (filter.Kind != ChatMessageKinds.Channel || filter.UserID != null)
					{
						return (null, Result.Forbidden(Permissions.ChatLogs));
					}
					if (!m_rooms.Current.Rooms.Any(r => r.ID == filter.ConversationID))
					{
						return (null, Result.NotFound("channel"));
					}
					page = await m_messages.GetChannelHistory(db, filter.ConversationID!.Value, filter.BeforeID, limit, blocked, cancellationToken);
				}
				else if (!RealtimeHub.TryParseChannel(conversation, out string kind, out long id) || id <= 0 || (kind == "dm" && id == me))
				{
					return (null, Result.Invalid("conversation"));
				}
				else if (kind == "group")
				{
					if (!await GroupAudience.IsAudienceAsync(m_staffRoles, m_groups, db, id, me))
					{
						return (null, Result.Fail(ErrorCodes.GroupNotMember));
					}
					page = await m_messages.GetGroupHistory(db, id, filter.BeforeID, limit, blocked, cancellationToken);
				}
				else
				{
					page = blocked.Contains(id) && !m_staffRoles.IsStaffConversation(me, id) ? new Database.ChatPage([], false) : await m_messages.GetDirectHistory(db, me, id, filter.BeforeID, limit, cancellationToken);
				}
				rows = page.Messages.OrderByDescending(m => m.ID).ToList();
				more = page.HasMore;
			}

			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, rows.Select(r => r.SenderID));
			return (new PortalWebChatPage { Messages = rows.Select(r => LineOf(r, me, logs, names)).ToList(), HasMore = more }, null);
		}

		public async Task<Result<SendMessageData>> SendAsync(long me, PortalWebChatSend? request)
		{
			string content = request?.Content?.Trim() ?? String.Empty;
			if (content.Length == 0)
			{
				return Result.Invalid("content");
			}
			if (content.Length > RealtimeHub.ChatMaxLength)
			{
				return Result.Fail(ErrorCodes.ChatTooLong, new { Max = RealtimeHub.ChatMaxLength });
			}
			// lobby lines come from members only and match lines from the players' games
			if (!RealtimeHub.TryParseChannel(request!.Conversation, out string kind, out long target) || kind is not ("channel" or "dm" or "group"))
			{
				return Result.Invalid("conversation");
			}

			// staff who play a match right now keep the rule of their game client: no private line to anyone in the same match, also while their game is not connected
			Lobby? lobby = Matches().FirstOrDefault(l => l.InStartedMatchWith(me, me));
			ChatRoute? route;
			Failure? failure = null;
			if (kind == "channel")
			{
				if (!m_rooms.Current.Rooms.Any(r => r.ID == target && HoldsPlayers(r)))
				{
					return Result.NotFound("channel");
				}
				route = await m_sending.ChannelAsync(target, me, ChatMessageTypes.Chat, content);
			}
			else if (kind == "dm")
			{
				(route, failure) = await m_sending.DirectAsync(target, me, ChatMessageTypes.Chat, content, lobby,
					permission => Task.FromResult<Failure?>(m_staffRoles.HasPermission(me, permission) ? null : Result.Forbidden(permission)));
			}
			else
			{
				(route, failure) = await m_sending.GroupAsync(target, me, ChatMessageTypes.Chat, content, lobby);
			}
			if (failure != null)
			{
				return failure.Value;
			}

			(string Name, int Tag) name;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				name = (await m_liveNames.OfAsync(db, [me])).GetValueOrDefault(me, (String.Empty, 0));
			}
			return await m_sending.SendAsync(route!, me, name.Name, name.Tag, MessageType.Chat, content, ChatSending.PortalLimitKey(me, m_sessions.GetSharedDataForUser(me)));
		}

		public async Task<Failure?> ReadAsync(long me, string? conversation, long messageID)
		{
			if (!RealtimeHub.TryParseChannel(conversation, out string kind, out long target) || kind is not ("dm" or "group") || target <= 0)
			{
				return Result.Invalid("conversation");
			}
			if (messageID <= 0)
			{
				return Result.Invalid("message_id");
			}
			string key = kind == "dm" ? Database.Chat.DirectConversationKey(target) : Database.Chat.GroupConversationKey(target);
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (kind == "group" && !await GroupAudience.IsAudienceAsync(m_staffRoles, m_groups, db, target, me))
			{
				return Result.Fail(ErrorCodes.GroupNotMember);
			}
			if (await m_messages.SetReadMarker(db, me, key, messageID))
			{
				// the game and the chat client of the same person clear their unread mark too. The event names no line, so it waits until nothing is unread
				Dictionary<long, int> left = kind == "dm" ? await m_messages.GetUnreadDirect(db, me, [target]) : await m_messages.GetUnreadGroups(db, me, [target], await m_social.BlockedEitherWay(db, me));
				if (left.Count > 0)
				{
					return null;
				}
				await m_notices.ReadAsync(me, key);
			}
			return null;
		}

		// A private line is translated for the reader only and the translation is not kept
		public async Task<(PortalWebChatLine? Line, Failure? Failure)> TranslateAsync(Database.ModerationActor actor, long me, long messageID, CancellationToken cancellationToken = default)
		{
			bool logs = ReadsLogs(me);
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			ChatMessage? row = await m_messages.GetMessage(db, messageID);
			bool readable = row != null && row.DeletedAt == null && !HeldInMatch(row, me) && Visible(row, me, logs, await m_social.BlockedEitherWay(db, me)) && row.Kind switch
			{
				ChatMessageKinds.Group => await GroupAudience.IsAudienceAsync(m_staffRoles, m_groups, db, row.GroupID ?? -1, me),
				ChatMessageKinds.Direct => row.SenderID == me || row.RecipientID == me,
				_ => true
			};
			// a line the caller may not read answers like an unknown one
			if (!readable)
			{
				return (null, Result.NotFound("message"));
			}
			if (IsPublic(row!) && logs)
			{
				(_, Failure? failure) = await m_chatLogs.TranslateAsync(actor, messageID, cancellationToken);
				if (failure != null)
				{
					return (null, failure);
				}
				row = await m_messages.GetMessage(db, messageID);
			}
			else if (row!.Translation == null)
			{
				(string? text, Failure? failure) = await TextAsync(IsPublic(row) || m_chatLogs.Translator?.TranslatesPrivate == true ? m_chatLogs.Translator : null, me, row.Content, ChatTranslator.TargetLanguage, cancellationToken, true);
				if (failure != null)
				{
					return (null, failure);
				}
				row.Translation = text;
			}
			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, [row!.SenderID]);
			return (LineOf(row, me, logs, names), null);
		}

		// The translation of a line the caller is about to send
		public Task<(string? Text, Failure? Failure)> DraftAsync(long me, string text, string target, CancellationToken cancellationToken) => TextAsync(m_chatLogs.Translator, me, text, target, cancellationToken);

		private static async Task<(string? Text, Failure? Failure)> TextAsync(ChatTranslator? translator, long me, string text, string target, CancellationToken cancellationToken, bool labelled = false)
		{
			// a draft can be a private message
			if (translator == null || (!labelled && !translator.TranslatesPrivate))
			{
				return (null, Result.Fail(RestCodes.ServiceUnavailable, new { What = "translation" }));
			}
			if (!TranslateRateLimiter.TryConsume(me, out long retryAfterMs))
			{
				return (null, Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs }));
			}
			try
			{
				ChatTranslator.TranslatedText? translated = await translator.TranslateNowAsync(text, cancellationToken, target, draft: !labelled);
				return (labelled && translated != null ? ChatTranslator.Labelled(translated) : translated?.Text, null);
			}
			catch (Exception ex) when (ChatTranslator.IsFailure(ex) && !cancellationToken.IsCancellationRequested)
			{
				return (null, Result.Fail(RestCodes.ServiceUnavailable, new { What = "translation" }));
			}
		}

		public static string GroupOf(bool friend, IReadOnlyCollection<string> badges) =>
			friend ? "friends" : PortalWebChatText.Role(badges) switch
			{
				"staff" => "staff",
				"moderator" => "moderators",
				"caster" => "casters",
				_ => "players"
			};

		public async Task<PortalWebChatOnline> OnlineAsync(long me, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			HashSet<long> friends = await m_social.GetFriends(db, me);
			// where a player is shows only to those who may open the live lobby list
			bool places = SeesPlaces(me);
			Dictionary<long, Lobby> seats = [];
			foreach (Lobby lobby in (places ? m_lobbies?.GetLobbies() ?? [] : []).Where(l => l.State is ELobbyState.GAME_SETUP or ELobbyState.COUNTDOWN or ELobbyState.INGAME))
			{
				foreach (LobbyMember? member in lobby.Members.ToArray())
				{
					if (member != null && member.IsHuman())
					{
						seats[member.UserID] = lobby;
					}
				}
			}
			return new PortalWebChatOnline
			{
				Members = OnlinePlayers.Members(m_cards, m_sessions).Where(m => m.Id != me).Select(m =>
				{
					Lobby? lobby = seats.GetValueOrDefault(m.Id);
					bool match = lobby?.State == ELobbyState.INGAME;
					// staff see the real tags of a player who hides them
					(IReadOnlyList<string> badges, ClanRef? clan) = m_cards.DisplayTagsOf(m.Id, real: true);
					return new PortalWebChatMember
					{
						Id = m.Id,
						Name = m.Name,
						Tag = m.Tag,
						Clan = clan?.Tag,
						Badges = badges,
						Group = GroupOf(friends.Contains(m.Id), badges),
						Status = match ? "match" : lobby != null ? "lobby" : PlayerCards.VisibleStatusOf(m_sessions, m.Id) switch { PresenceStatus.Idle => "idle", PresenceStatus.DoNotDisturb => "do_not_disturb", _ => "online" },
						LobbyId = lobby?.LobbyID,
						MatchId = match && lobby!.MatchID != 0 ? (long)lobby.MatchID : null
					};
				}).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id).ToList()
			};
		}

		public static string EventOf(PortalWebChatLine line) => "id: " + line.Id.ToString(CultureInfo.InvariantCulture) + "\ndata: " + JsonSerializer.Serialize(line, ApiResults.Json) + "\n\n";

		// New lines of everything the caller may read, from the database, so the lines of every service copy arrive. A line is sent again when it got a translation or was deleted,
		// also when that happened in the time the page was away before this stream
		public async Task StreamAsync(Database.ModerationActor actor, long me, long? afterID, TimeSpan away, HttpResponse response, TimeProvider time, CancellationToken cancellationToken)
		{
			long start;
			// null until the caller reads chat logs, which a permission gained while the stream runs can start too
			long? viewingFrom = null;
			async Task AuditViewingAsync(AppDbContext db)
			{
				DateTime opened = time.GetUtcNow().UtcDateTime;
				// a long absence brings older changed lines, which the entry of the earlier viewing does not cover
				viewingFrom = away < ViewingGap ? ViewingFrom(me, start, opened) : null;
				if (viewingFrom == null)
				{
					await m_audit.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { live = true, web_chat = true, after_id = start, away_s = (long)away.TotalSeconds });
					viewingFrom = start;
				}
				Viewing(me, viewingFrom.Value, opened);
			}
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken))
			{
				start = afterID ?? await m_logs.LastMessageId(db, cancellationToken);
				if (ReadsLogs(me))
				{
					await AuditViewingAsync(db);
				}
			}

			response.ContentType = "text/event-stream";
			response.Headers.CacheControl = "no-store";
			response.Headers["X-Accel-Buffering"] = "no";
			await response.WriteAsync("id: " + start.ToString(CultureInfo.InvariantCulture) + "\n\n", cancellationToken);
			await response.Body.FlushAsync(cancellationToken);

			Dictionary<long, (DateTime At, string? Translation, bool Deleted)> sent = [];
			// the page has the lines up to here from the history or from an earlier stream
			long floor = start;
			DateTime end = time.GetUtcNow().UtcDateTime + LiveDuration;
			DateTime quietSince = time.GetUtcNow().UtcDateTime;
			DateTime groupsAt = DateTime.MinValue;
			long[] groups = [];
			HashSet<long> blocked = [];
			// only the first look goes back over the time the page was away, and each later one starts before the look ahead of it
			DateTime since = time.GetUtcNow().UtcDateTime - LiveLookBack - away;
			while (!cancellationToken.IsCancellationRequested && time.GetUtcNow().UtcDateTime < end)
			{
				// a role taken away closes the stream at once, and the reconnect is refused. A copy that handed over no longer knows the running matches, and the reconnect reaches the one that does
				if (!Permissions.OpensPortalArea(m_staffRoles.PermissionsOf(me)) || !Failover.RealtimeFailover.Serving)
				{
					return;
				}
				bool logs = ReadsLogs(me);
				DateTime now = time.GetUtcNow().UtcDateTime;
				if (viewingFrom is long from)
				{
					Viewing(me, from, now);
				}
				bool wrote = false;
				await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken))
				{
					if (logs && viewingFrom == null)
					{
						await AuditViewingAsync(db);
					}
					async Task ReloadAsync()
					{
						groups = (await m_groups.GetGroupsOf(db, me, m_staffRoles.RolesOf(me), cancellationToken)).Select(g => g.Group.ID).ToArray();
						blocked = await m_social.BlockedEitherWay(db, me);
						groupsAt = now;
					}
					// false once the stream has to end, also in the middle of a long look back: its time is up, the role or the log permission is gone, or this copy handed over.
					// Only a new line or a ping tells the page that it is up to date, so the next connection looks back over the same time again
					async Task<bool> SendAsync(List<ChatMessage> rows)
					{
						// a member removed since the last reload gets no group line written after that, and a block since then holds for private lines too
						if (rows.Any(r => r.Kind is ChatMessageKinds.Group or ChatMessageKinds.Direct))
						{
							await ReloadAsync();
						}
						rows = rows.Where(r => (r.Kind != ChatMessageKinds.Group || groups.Contains(r.GroupID ?? -1)) && Visible(r, me, logs, blocked)).ToList();
						Dictionary<long, (string Name, int Tag)> names = rows.Count == 0 ? [] : await m_liveNames.OfAsync(db, rows.Select(r => r.SenderID));
						foreach (ChatMessage row in rows)
						{
							if (time.GetUtcNow().UtcDateTime >= end || !Permissions.OpensPortalArea(m_staffRoles.PermissionsOf(me)) || (logs && !ReadsLogs(me)) || !Failover.RealtimeFailover.Serving)
							{
								return false;
							}
							sent[row.ID] = (now, row.Translation, row.DeletedAt != null);
							await response.WriteAsync(EventOf(LineOf(row, me, logs, names)), cancellationToken);
							wrote = true;
						}
						return true;
					}
					if (now - groupsAt >= GroupsReload)
					{
						await ReloadAsync();
					}
					// the cursor moves with every batch, so a busy moment or a long absence is read batch by batch and no line is passed over
					List<ChatMessage> read = await m_logs.GetStaffFeedAfter(db, me, groups, logs, start, null, StaffChatLogs.LiveBatch, cancellationToken: cancellationToken);
					// behind the cursor: what changed since this stream sent it, what the page may have read as history before it was translated or deleted,
					// and what the cursor passed while a new group was not loaded yet. Each batch goes out before the next one is read, so a large cleared room is never held in memory
					long[] translated = m_chatLogs.TranslatedSince(since);
					List<ChatMessage> page;
					long pageAfter = 0;
					do
					{
						page = await m_logs.GetStaffFeedAfter(db, me, groups, logs, start, since, StaffChatLogs.LiveBatch, pageAfter, translated, cancellationToken);
						if (!await SendAsync(page.Where(r => sent.TryGetValue(r.ID, out (DateTime At, string? Translation, bool Deleted) was) ? was.Translation != r.Translation || was.Deleted != (r.DeletedAt != null) : r.ID > floor || r.Translation != null || r.DeletedAt != null).ToList()))
						{
							return;
						}
						pageAfter = page.Count > 0 ? page[^1].ID : pageAfter;
					}
					while (page.Count == StaffChatLogs.LiveBatch);
					since = now - LiveLookBack;
					// new lines come last, as they tell the page that it has every change before them
					start = read.Count > 0 ? read[^1].ID : start;
					if (!await SendAsync(read))
					{
						return;
					}
				}
				if (wrote || now - quietSince >= StaffChatLogs.LiveHeartbeat)
				{
					if (!wrote)
					{
						await response.WriteAsync(": ping\n\n", cancellationToken);
					}
					await response.Body.FlushAsync(cancellationToken);
					quietSince = now;
				}
				foreach (long old in sent.Where(s => s.Value.At < since - LiveLookBack).Select(s => s.Key).ToList())
				{
					sent.Remove(old);
				}
				await Task.Delay(StaffChatLogs.LivePoll, time, cancellationToken);
			}
		}

		private static DateTime? Utc(DateTime? at) => at is DateTime value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;

		private static string FullName((string Name, int Tag) name) => PlayerTags.Of(name.Tag) is string tag ? name.Name + "#" + tag : name.Name;
	}
}
