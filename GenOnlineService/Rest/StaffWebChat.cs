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
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// The chat of the staff portal. A staff member reads the public rooms and their own staff groups, groups, clan and direct messages as the realtime hub serves them,
	// and with chat.logs also every lobby and match. Lines go out under the rules of the hub (ChatSending), without a realtime session, so an open chat client or game stays connected
	public static class StaffWebChat
	{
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
		private static readonly ConcurrentDictionary<long, (DateTime At, long From)> s_viewing = new();
		internal static readonly TimeSpan ViewingGap = TimeSpan.FromMinutes(1);

		// The message id the audited viewing of this reader started at, or null when this stream starts a new one: after a gap, or from further back than the entry says
		internal static long? ViewingFrom(long me, long start, DateTime now) =>
			s_viewing.TryGetValue(me, out (DateTime At, long From) viewing) && now - viewing.At < ViewingGap && start >= viewing.From ? viewing.From : null;

		internal static void Viewing(long me, long from, DateTime now) => s_viewing[me] = (now, from);

		// The permissions of the live lobby list, GET /api/v1/admin/lobbies
		private static readonly IReadOnlyList<string> s_lobbyReaders = PermissionGroups.Expand([PermissionGroups.Moderate, Permissions.ServerStats]);

		private static bool SeesPlaces(long me) => StaffRoles.PermissionsOf(me).Any(s_lobbyReaders.Contains);

		private static bool ReadsLogs(long me) => StaffRoles.HasPermission(me, Permissions.ChatLogs);

		public static bool IsPublic(ChatMessage row) => row.Kind is ChatMessageKinds.Channel or ChatMessageKinds.Lobby or ChatMessageKinds.Match;

		// The older lines that got a translation lately, which the live streams look at again
		// shortcut: kept per service copy, as only one copy serves the portal. Store the time with the line once several do
		private static readonly ConcurrentDictionary<long, DateTime> s_translated = new();

		internal static void Translated(long messageID, DateTime now)
		{
			s_translated[messageID] = now;
			foreach (long old in s_translated.Where(t => now - t.Value > TimeSpan.FromMinutes(5)).Select(t => t.Key).ToList())
			{
				s_translated.TryRemove(old, out _);
			}
		}

		// During a handover some matches still run on the other copy. A lobby that this copy took over counts as it is here
		private static IEnumerable<Lobby> MatchesOf(LobbyManager? lobbies)
		{
			IReadOnlyList<Lobby> own = lobbies?.GetLobbies().ToList() ?? [];
			return own.Concat(Failover.RealtimeLiveState.ForeignMatches().Where(f => own.All(l => l.LobbyID != f.LobbyID)));
		}

		// The game never delivers a group line to the others in the running match of its writer, so the portal shows it without its text until the match is over
		private static bool HeldInMatch(ChatMessage row, long me, LobbyManager? lobbies) =>
			row.Kind == ChatMessageKinds.Group && row.SenderID != me && MatchesOf(lobbies).Any(l => row.CreatedAt >= l.TimeStarted && l.InStartedMatchWith(me, row.SenderID));

		// What the history shows of a line the caller has access to: nothing a blocked player wrote, and a direct conversation with a blocked player only when staff are in it
		private static bool Visible(ChatMessage row, long me, bool logs, HashSet<long> blocked) => row.Kind switch
		{
			ChatMessageKinds.Channel => logs || !blocked.Contains(row.SenderID),
			ChatMessageKinds.Lobby or ChatMessageKinds.Match => logs,
			ChatMessageKinds.Direct => (row.SenderID == me ? row.RecipientID ?? 0 : row.SenderID) is long other && (!blocked.Contains(other) || RealtimeHub.IsStaffConversation(me, other)),
			_ => !blocked.Contains(row.SenderID)
		};

		// A deleted line keeps its text only in the public chat and only for staff who may read the chat logs, and a held line has none yet
		public static PortalWebChatLine LineOf(ChatMessage row, long me, bool logs, IReadOnlyDictionary<long, (string Name, int Tag)> names, LobbyManager? lobbies)
		{
			PortalChatLogLine line = StaffChatLogs.LineOf(row, names) with { Conversation = RealtimeHub.ConversationIDOf(row, me) };
			bool held = row.DeletedAt == null && HeldInMatch(row, me, lobbies);
			if (held || (row.DeletedAt != null && !(logs && IsPublic(row))))
			{
				line = line with { Text = "", Translation = null };
			}
			return new PortalWebChatLine
			{
				Line = line,
				Held = held,
				Badges = RealtimeMembers.DisplayTagsOf(row.SenderID, real: true).Badges,
				Hits = StaffChatHits.Of(line.Text),
				TranslationHits = StaffChatHits.Of(line.Translation)
			};
		}

		// A player who picks a room with enabled children sits in one of them, so a line in the room itself reaches nobody
		private static bool HoldsPlayers(RoomCatalogEntry room) => room.TargetRoomID == room.ID;

		public static async Task<PortalWebChatRooms> RoomsAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, Rooms.RoomService roomService, ChatRepository chat, ChatLogService chatLogs, long me, DateTime now, CancellationToken cancellationToken = default)
		{
			bool logs = ReadsLogs(me);
			List<PortalWebChatRoom> rooms = [];
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, me);

			List<Database.GroupInfo> groups = await Database.Chat.GetGroupsOf(db, me, StaffRoles.RolesOf(me), cancellationToken);
			Dictionary<long, Database.GroupConversation> activity = (await Database.Chat.GetGroupConversations(db, me, groups.Select(g => g.Group.ID).ToArray(), blocked, cancellationToken)).ToDictionary(c => c.GroupID);
			rooms.AddRange(groups.Select(g => new PortalWebChatRoom
			{
				Conversation = Database.Chat.GroupConversationKey(g.Group.ID),
				Kind = g.Group.Kind switch { GroupKind.Staff => PortalWebChatKinds.Staff, GroupKind.Clan => PortalWebChatKinds.Clan, _ => PortalWebChatKinds.Group },
				Name = String.IsNullOrEmpty(g.Group.Name) ? "Group " + g.Group.ID.ToString(CultureInfo.InvariantCulture) : g.Group.Name,
				Detail = GroupAudience.Of(g) is { Count: var people } ? people == 1 ? "1 member" : people.ToString(CultureInfo.InvariantCulture) + " members" : null,
				Unread = activity[g.Group.ID].Unread,
				LastAt = Utc(activity[g.Group.ID].Last?.CreatedAt),
				CanPost = true
			}));

			rooms.AddRange(roomService.Current.Rooms.Where(HoldsPlayers).Select(r => new PortalWebChatRoom { Conversation = Database.Chat.ChannelConversationKey(r.ID), Kind = PortalWebChatKinds.Channel, Name = r.Name, Detail = r.Locked ? "locked" : null, CanPost = true }));

			List<Database.DirectConversation> direct = await RealtimeHub.ListedDirectConversationsAsync(chat, db, me, blocked);
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, direct.Select(d => d.OtherUserID));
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
				rooms.AddRange(await GamesAsync(db, chatLogs, lobbies, SeesPlaces(me), now, cancellationToken));
			}

			Sanction? mute = await Database.Moderation.GetActiveMute(db, me);
			// the list ends after the newest conversations, the badge counts them all
			int unread = direct.Count < RealtimeHub.DirectConversationsMax ? rooms.Where(r => r.Kind is PortalWebChatKinds.Staff or PortalWebChatKinds.Direct).Sum(r => r.Unread) : await UnreadAsync(db, me, cancellationToken);
			return new PortalWebChatRooms { Rooms = rooms, Unread = unread, ReadsLogs = logs, CanTranslate = chatLogs.Translator != null, CanTranslatePrivate = chatLogs.Translator?.TranslatesPrivate == true, Muted = mute != null, MutedUntil = Utc(mute?.ExpiresAt), MaxLength = RealtimeHub.ChatMaxLength };
		}

		// The badge of the sidebar: direct messages and staff groups, the conversations somebody waits for an answer in
		public static async Task<int> UnreadAsync(AppDbContext db, long me, CancellationToken cancellationToken = default)
		{
			// every open portal page asks this every few seconds, so it only counts: no group members, no last lines, no names
			HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, me);
			long[] staff = await Database.Chat.GetStaffGroupIdsOf(db, me, StaffRoles.RolesOf(me), cancellationToken);
			Dictionary<long, int> direct = await Database.Chat.GetUnreadDirect(db, me, null, cancellationToken);
			// as the list of conversations: with staff, or with a friend who is not blocked
			HashSet<long> friends = direct.Keys.All(other => RealtimeHub.IsStaffConversation(me, other)) ? [] : await Database.Social.GetFriends(db, me);
			return (await Database.Chat.GetUnreadGroups(db, me, staff, blocked, cancellationToken)).Values.Sum()
				+ direct.Where(d => RealtimeHub.IsStaffConversation(me, d.Key) || (friends.Contains(d.Key) && !blocked.Contains(d.Key))).Sum(d => d.Value);
		}

		// The live lobbies of this copy, with the people in them only for those who may open the live lobby list, then the lobbies and matches that chatted lately
		private static async Task<List<PortalWebChatRoom>> GamesAsync(AppDbContext db, ChatLogService chatLogs, LobbyManager? lobbies, bool places, DateTime now, CancellationToken cancellationToken)
		{
			Dictionary<string, PortalChatConversation> recent = (await chatLogs.ConversationsAsync(cancellationToken)).Recent.ToDictionary(c => c.Conversation);
			List<(Lobby Lobby, long[] People)> live = (lobbies?.GetLobbies() ?? []).Where(l => l.State is ELobbyState.GAME_SETUP or ELobbyState.COUNTDOWN or ELobbyState.INGAME)
				.Select(l => (l, places ? l.Members.ToArray().Where(m => m != null && m.IsHuman()).Select(m => m.UserID).ToArray() : [])).ToList();
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, live.SelectMany(l => l.People));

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
		public static async Task<(PortalWebChatPage? Page, Failure? Failure)> HistoryAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, Rooms.RoomService roomService, Database.ModerationActor actor, long me, string? conversation, string? userID, string? beforeID, string? limitText, CancellationToken cancellationToken = default)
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

			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatMessage> rows;
			bool more;
			if (!own && logs)
			{
				rows = await Database.Chat.GetLog(db, filter.Kind, filter.ConversationID, filter.UserID, null, null, filter.BeforeID, limit + 1, cancellationToken);
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, StaffChatLogs.AuditDetails(filter with { Limit = limit }));
				more = rows.Count > limit;
				rows = rows.Take(limit).ToList();
			}
			else
			{
				HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, me);
				Database.ChatPage page;
				if (!own)
				{
					// what every player reads in a public room; lobbies, matches and the lines of one player are the chat log
					if (filter.Kind != ChatMessageKinds.Channel || filter.UserID != null)
					{
						return (null, Result.Forbidden(Permissions.ChatLogs));
					}
					if (!roomService.Current.Rooms.Any(r => r.ID == filter.ConversationID))
					{
						return (null, Result.NotFound("channel"));
					}
					page = await Database.Chat.GetChannelHistory(db, filter.ConversationID!.Value, filter.BeforeID, limit, blocked, cancellationToken);
				}
				else if (!RealtimeHub.TryParseChannel(conversation, out string kind, out long id) || id <= 0 || (kind == "dm" && id == me))
				{
					return (null, Result.Invalid("conversation"));
				}
				else if (kind == "group")
				{
					if (!await GroupAudience.IsAudienceAsync(db, id, me))
					{
						return (null, Result.Fail(ErrorCodes.GroupNotMember));
					}
					page = await Database.Chat.GetGroupHistory(db, id, filter.BeforeID, limit, blocked, cancellationToken);
				}
				else
				{
					page = blocked.Contains(id) && !RealtimeHub.IsStaffConversation(me, id) ? new Database.ChatPage([], false) : await Database.Chat.GetDirectHistory(db, me, id, filter.BeforeID, limit, cancellationToken);
				}
				rows = page.Messages.OrderByDescending(m => m.ID).ToList();
				more = page.HasMore;
			}

			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, rows.Select(r => r.SenderID));
			return (new PortalWebChatPage { Messages = rows.Select(r => LineOf(r, me, logs, names, lobbies)).ToList(), HasMore = more }, null);
		}

		public static async Task<Result<SendMessageData>> SendAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, Rooms.RoomService roomService, SessionRegistry sessions, TextRules.TextRuleSet textRules, ChatTranslation translation, ILogger log, long me, PortalWebChatSend? request)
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
			Lobby? lobby = MatchesOf(lobbies).FirstOrDefault(l => l.InStartedMatchWith(me, me));
			ChatRoute? route;
			Failure? failure = null;
			if (kind == "channel")
			{
				if (!roomService.Current.Rooms.Any(r => r.ID == target && HoldsPlayers(r)))
				{
					return Result.NotFound("channel");
				}
				route = await ChatSending.ChannelAsync(dbFactory, target, me, ChatMessageTypes.Chat, content);
			}
			else if (kind == "dm")
			{
				(route, failure) = await ChatSending.DirectAsync(dbFactory, target, me, ChatMessageTypes.Chat, content, lobby,
					permission => Task.FromResult<Failure?>(StaffRoles.HasPermission(me, permission) ? null : Result.Forbidden(permission)));
			}
			else
			{
				(route, failure) = await ChatSending.GroupAsync(dbFactory, target, me, ChatMessageTypes.Chat, content, lobby);
			}
			if (failure != null)
			{
				return failure.Value;
			}

			(string Name, int Tag) name;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				name = (await RealtimeHub.NamesAsync(db, [me])).GetValueOrDefault(me, (String.Empty, 0));
			}
			return await ChatSending.SendAsync(dbFactory, roomService, textRules, translation, log, route!, me, name.Name, name.Tag, MessageType.Chat, content, ChatSending.PortalLimitKey(me, sessions.GetSharedDataForUser(me)));
		}

		public static async Task<Failure?> ReadAsync(IDbContextFactory<AppDbContext> dbFactory, long me, string? conversation, long messageID)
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
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (kind == "group" && !await GroupAudience.IsAudienceAsync(db, target, me))
			{
				return Result.Fail(ErrorCodes.GroupNotMember);
			}
			if (await Database.Chat.SetReadMarker(db, me, key, messageID))
			{
				// the game and the chat client of the same person clear their unread mark too. The event names no line, so it waits until nothing is unread
				Dictionary<long, int> left = kind == "dm" ? await Database.Chat.GetUnreadDirect(db, me, [target]) : await Database.Chat.GetUnreadGroups(db, me, [target], await RealtimeHub.BlockedEitherWayAsync(db, me));
				if (left.Count > 0)
				{
					return null;
				}
				await RealtimeOut.User(me).ReadMarker(new ReadMarkerEvent { ChannelId = key });
			}
			return null;
		}

		// A private line is translated for the reader only and the translation is not kept
		public static async Task<(PortalWebChatLine? Line, Failure? Failure)> TranslateAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, ChatLogService chatLogs, Database.ModerationActor actor, long me, long messageID, CancellationToken cancellationToken = default)
		{
			bool logs = ReadsLogs(me);
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			ChatMessage? row = await Database.Chat.GetMessage(db, messageID);
			bool readable = row != null && row.DeletedAt == null && !HeldInMatch(row, me, lobbies) && Visible(row, me, logs, await RealtimeHub.BlockedEitherWayAsync(db, me)) && row.Kind switch
			{
				ChatMessageKinds.Group => await GroupAudience.IsAudienceAsync(db, row.GroupID ?? -1, me),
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
				(_, Failure? failure) = await chatLogs.TranslateAsync(actor, messageID, cancellationToken);
				if (failure != null)
				{
					return (null, failure);
				}
				row = await Database.Chat.GetMessage(db, messageID);
			}
			else if (row!.Translation == null)
			{
				(string? text, Failure? failure) = await TextAsync(IsPublic(row) || chatLogs.Translator?.TranslatesPrivate == true ? chatLogs.Translator : null, me, row.Content, ChatTranslator.TargetLanguage, cancellationToken, true);
				if (failure != null)
				{
					return (null, failure);
				}
				row.Translation = text;
			}
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, [row!.SenderID]);
			return (LineOf(row, me, logs, names, lobbies), null);
		}

		public static async Task<(string? Text, Failure? Failure)> TextAsync(ChatTranslator? translator, long me, string text, string target, CancellationToken cancellationToken, bool labelled = false)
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

		public static async Task<PortalWebChatOnline> OnlineAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, SessionRegistry sessions, long me, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			HashSet<long> friends = await Database.Social.GetFriends(db, me);
			// where a player is shows only to those who may open the live lobby list
			bool places = SeesPlaces(me);
			Dictionary<long, Lobby> seats = [];
			foreach (Lobby lobby in (places ? lobbies?.GetLobbies() ?? [] : []).Where(l => l.State is ELobbyState.GAME_SETUP or ELobbyState.COUNTDOWN or ELobbyState.INGAME))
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
				Members = OnlinePlayers.Members(sessions).Where(m => m.Id != me).Select(m =>
				{
					Lobby? lobby = seats.GetValueOrDefault(m.Id);
					bool match = lobby?.State == ELobbyState.INGAME;
					// staff see the real tags of a player who hides them
					(IReadOnlyList<string> badges, ClanRef? clan) = RealtimeMembers.DisplayTagsOf(m.Id, real: true);
					return new PortalWebChatMember
					{
						Id = m.Id,
						Name = m.Name,
						Tag = m.Tag,
						Clan = clan?.Tag,
						Badges = badges,
						Group = GroupOf(friends.Contains(m.Id), badges),
						Status = match ? "match" : lobby != null ? "lobby" : RealtimeMembers.VisibleStatusOf(m.Id) switch { PresenceStatus.Idle => "idle", PresenceStatus.DoNotDisturb => "do_not_disturb", _ => "online" },
						LobbyId = lobby?.LobbyID,
						MatchId = match && lobby!.MatchID != 0 ? (long)lobby.MatchID : null
					};
				}).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id).ToList()
			};
		}

		public static string EventOf(PortalWebChatLine line) => "id: " + line.Id.ToString(CultureInfo.InvariantCulture) + "\ndata: " + JsonSerializer.Serialize(line, ApiResults.Json) + "\n\n";

		// New lines of everything the caller may read, from the database, so the lines of every service copy arrive. A line is sent again when it got a translation or was deleted,
		// also when that happened in the time the page was away before this stream
		public static async Task StreamAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, Database.ModerationActor actor, long me, long? afterID, TimeSpan away, HttpResponse response, TimeProvider time, CancellationToken cancellationToken)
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
					await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { live = true, web_chat = true, after_id = start, away_s = (long)away.TotalSeconds });
					viewingFrom = start;
				}
				Viewing(me, viewingFrom.Value, opened);
			}
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
			{
				start = afterID ?? await Database.Chat.LastMessageId(db, cancellationToken);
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
				if (!Permissions.OpensPortalArea(StaffRoles.PermissionsOf(me)) || !Failover.RealtimeFailover.Serving)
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
				await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
				{
					if (logs && viewingFrom == null)
					{
						await AuditViewingAsync(db);
					}
					async Task ReloadAsync()
					{
						groups = (await Database.Chat.GetGroupsOf(db, me, StaffRoles.RolesOf(me), cancellationToken)).Select(g => g.Group.ID).ToArray();
						blocked = await RealtimeHub.BlockedEitherWayAsync(db, me);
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
						Dictionary<long, (string Name, int Tag)> names = rows.Count == 0 ? [] : await RealtimeHub.NamesAsync(db, rows.Select(r => r.SenderID));
						foreach (ChatMessage row in rows)
						{
							if (time.GetUtcNow().UtcDateTime >= end || !Permissions.OpensPortalArea(StaffRoles.PermissionsOf(me)) || (logs && !ReadsLogs(me)) || !Failover.RealtimeFailover.Serving)
							{
								return false;
							}
							sent[row.ID] = (now, row.Translation, row.DeletedAt != null);
							await response.WriteAsync(EventOf(LineOf(row, me, logs, names, lobbies)), cancellationToken);
							wrote = true;
						}
						return true;
					}
					if (now - groupsAt >= GroupsReload)
					{
						await ReloadAsync();
					}
					// the cursor moves with every batch, so a busy moment or a long absence is read batch by batch and no line is passed over
					List<ChatMessage> read = await Database.Chat.GetStaffFeedAfter(db, me, groups, logs, start, null, StaffChatLogs.LiveBatch, cancellationToken: cancellationToken);
					// behind the cursor: what changed since this stream sent it, what the page may have read as history before it was translated or deleted,
					// and what the cursor passed while a new group was not loaded yet. Each batch goes out before the next one is read, so a large cleared room is never held in memory
					long[] translated = s_translated.Where(t => t.Value >= since).Select(t => t.Key).ToArray();
					List<ChatMessage> page;
					long pageAfter = 0;
					do
					{
						page = await Database.Chat.GetStaffFeedAfter(db, me, groups, logs, start, since, StaffChatLogs.LiveBatch, pageAfter, translated, cancellationToken);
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

	// For staff signed in to the portal only: these routes read and write private messages, so no API token and no service account reaches them
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class StaffWebChatController : ControllerBase
	{
		public const int TranslateMaxLength = 512;

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;
		private readonly SessionRegistry m_sessions;
		private readonly TextRules.TextRuleService m_textRules;
		private readonly Rooms.RoomService m_rooms;
		private readonly ChatRepository m_chat;
		private readonly ChatLogService m_chatLogs;
		private readonly ChatTranslation m_translation;
		private readonly ILogger<StaffWebChatController> m_log;

		public StaffWebChatController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization, SessionRegistry sessions, TextRules.TextRuleService textRules, Rooms.RoomService rooms, ChatRepository chat, ChatLogService chatLogs, ChatTranslation translation, ILogger<StaffWebChatController> log)
		{
			m_chatLogs = chatLogs;
			m_translation = translation;
			m_chat = chat;
			m_rooms = rooms;
			m_textRules = textRules;
			m_sessions = sessions;
			m_dbFactory = dbFactory;
			m_authorization = authorization;
			m_log = log;
		}

		private LobbyManager? Lobbies => HttpContext.RequestServices.GetService<LobbyManager>();

		private static readonly Failure s_refused = Result.Forbidden(Permissions.ModerationKick);

		// The account of the signed-in staff member, 0 for everyone else
		private async Task<long> MeAsync() =>
			ApiAuthentication.IsSignInCookie(User) && RoleRules.AccountOf(CallerActors.Of(User)) is long me && await StaffAccess.InStaffAreaAsync(m_authorization, User) ? me : 0;

		[EndpointSummary("Lists the conversations of the staff web chat.")]
		[ProducesResponseType<PortalWebChatRooms>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/rooms")]
		public async Task<IActionResult> Rooms() =>
			await MeAsync() is long me and > 0 ? RestResults.Ok(await StaffWebChat.RoomsAsync(m_dbFactory, Lobbies, m_rooms, m_chat, m_chatLogs, me, DateTime.UtcNow, HttpContext.RequestAborted)) : RestResults.Fail(s_refused);

		// ?conversation=channel:<id>|group:<id>|dm:<user id>|lobby:<id>|match:<id> or ?user_id=, with before_id and limit
		[EndpointSummary("Reads one conversation of the staff web chat, newest first.")]
		[ProducesResponseType<PortalWebChatPage>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/messages")]
		public async Task<IActionResult> Messages()
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			(PortalWebChatPage? page, Failure? failure) = await StaffWebChat.HistoryAsync(m_dbFactory, Lobbies, m_rooms, CallerActors.Of(User), me, Text("conversation"), Text("user_id"), Text("before_id"), Text("limit"), HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(page!);
		}

		[EndpointSummary("Sends a line to a public room, a group or a player from the staff web chat.")]
		[ProducesResponseType<PortalWebChatSent>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/messages")]
		public async Task<IActionResult> Send([FromBody] PortalWebChatSend? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			Result<SendMessageData> sent = await StaffWebChat.SendAsync(m_dbFactory, Lobbies, m_rooms, m_sessions, m_textRules.Current, m_translation, m_log, me, body);
			return sent.Ok ? RestResults.Ok(new PortalWebChatSent { MessageId = sent.Data!.MessageId }) : RestResults.Fail(sent.Code!, sent.Params);
		}

		[EndpointSummary("Marks a direct or group conversation read for the caller up to one of its lines.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/read")]
		public async Task<IActionResult> Read([FromBody] PortalWebChatRead? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			return await StaffWebChat.ReadAsync(m_dbFactory, me, body?.Conversation, body?.MessageId ?? 0) is Failure failure ? RestResults.Fail(failure) : NoContent();
		}

		[EndpointSummary("Translates one line the caller may read to English.")]
		[ProducesResponseType<PortalWebChatLine>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/messages/{id:long}/translate")]
		public async Task<IActionResult> TranslateLine(long id)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			(PortalWebChatLine? line, Failure? failure) = await StaffWebChat.TranslateAsync(m_dbFactory, Lobbies, m_chatLogs, CallerActors.Of(User), me, id, HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(line!);
		}

		[EndpointSummary("Translates a line the caller is about to send with the configured translator. No chat line is stored or sent.")]
		[ProducesResponseType<PortalWebChatTranslation>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/translate")]
		public async Task<IActionResult> Translate([FromBody] PortalWebChatTranslate? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			string text = body?.Text?.Trim() ?? String.Empty;
			if (text.Length is 0 or > TranslateMaxLength)
			{
				return RestResults.Invalid("text");
			}
			if (body!.Target == null || !PortalWebChatLanguages.All.Any(l => l.Code == body.Target))
			{
				return RestResults.Invalid("target");
			}
			(string? translated, Failure? failure) = await StaffWebChat.TextAsync(m_translation.Translator, me, text, body.Target, HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(new PortalWebChatTranslation { Text = translated ?? text });
		}

		[EndpointSummary("Lists the connected players for the staff web chat, with the lobby or match they are in.")]
		[ProducesResponseType<PortalWebChatOnline>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/online")]
		public async Task<IActionResult> Online() =>
			await MeAsync() is long me and > 0 ? RestResults.Ok(await StaffWebChat.OnlineAsync(m_dbFactory, Lobbies, m_sessions, me, HttpContext.RequestAborted)) : RestResults.Fail(s_refused);

		[EndpointSummary("Streams the new lines of the staff web chat as server-sent events.")]
		[Produces("text/event-stream")]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/live")]
		public async Task<IActionResult> Live()
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			long? after = null;
			if (Text("after_id") is string afterText)
			{
				if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
				{
					return RestResults.Invalid("after_id");
				}
				after = parsed;
			}
			// how long the page heard nothing, as a duration, so its clock does not matter
			TimeSpan away = TimeSpan.Zero;
			if (Text("away_s") is string awayText)
			{
				if (!long.TryParse(awayText, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
				{
					return RestResults.Invalid("away_s");
				}
				away = TimeSpan.FromSeconds(Math.Min(seconds, (long)StaffWebChat.AwayMax.TotalSeconds));
			}
			try
			{
				await StaffWebChat.StreamAsync(m_dbFactory, Lobbies, CallerActors.Of(User), me, after, away, Response, TimeProvider.System, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}

		private string? Text(string name) => StaffPlayerActions.First(Request.Query, name) is { Length: > 0 } text ? text : null;
	}
}
