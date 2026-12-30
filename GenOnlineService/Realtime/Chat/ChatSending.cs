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
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace GenOnlineService.Realtime
{
	// Where one line goes: how it is stored, who receives it and who a bare @name can mean. StaffRecipient is set when staff write to a player who is no friend,
	// and channel lines, which have no TranslationAudience, are translated for every staff reader
	internal sealed record ChatRoute(string Kind, Int64 TargetID, Func<AppDbContext, long[], Task<ChatMessage>> Store, Func<Message, Task> Deliver, Func<IEnumerable<Int64>> Mentionable,
		Int64? StaffRecipient = null, IEnumerable<long>? TranslationAudience = null);

	// The rules of sending chat, shared by the realtime hub and the staff web chat
	internal static class ChatSending
	{
		public static async Task<ChatRoute> ChannelAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 channelID, Int64 author, string storedType, string content)
		{
			Func<Message, Task> deliver;
			if (RealtimeFanout.IsShared)
			{
				long[] skipped = await BlockedOfAsync(dbFactory, author);
				deliver = message => RealtimeFanout.SendAsync(RealtimeGroups.Channel(channelID), message, skipped);
			}
			else
			{
				IEnumerable<UserSession> members = RealtimeAudience.AllSessions().Where(s => s.networkRoomID == channelID);
				List<string> excluded;
				if (SocialState.Of(author) != null)
				{
					excluded = RealtimeHub.BlockedConnections(author, members);
				}
				else
				{
					// staff who write from the portal have no block list in memory, so theirs is read from the database
					HashSet<long> blocked = (await BlockedOfAsync(dbFactory, author)).ToHashSet();
					excluded = members.Where(s => blocked.Contains(s.m_UserID)).Select(RealtimeAudience.ConnectionOf).OfType<string>().ToList();
				}
				deliver = message => RealtimeOut.GroupExcept(RealtimeGroups.Channel(channelID), excluded).MessageCreate(message);
			}
			return new ChatRoute("channel", channelID, (db, mentions) => Database.Chat.InsertChannelMessage(db, channelID, author, storedType, content, mentions), deliver,
				// an invisible member is not in the channel list of the author, so a bare @name does not find them either
				() => RealtimeAudience.AllSessions().Where(s => s.networkRoomID == channelID && RealtimeAudience.ConnectionOf(s) != null
					&& RealtimeHub.ChannelVisibleTo(author, s.m_UserID, RealtimePresence.StatusOf(s.m_UserID))).Select(s => s.m_UserID));
		}

		public static async Task<(ChatRoute? Route, Failure? Failure)> DirectAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 recipient, Int64 author, string storedType, string content, Lobby? lobby, Func<string, Task<Failure?>> requirePermission)
		{
			if (recipient <= 0 || recipient == author)
			{
				return (null, Result.Invalid("channel_id"));
			}

			DirectAccess access = await DirectAccessAsync(dbFactory, author, recipient, requirePermission);
			if (access == DirectAccess.UnknownUser)
			{
				return (null, Result.NotFound("user"));
			}
			if (lobby?.InStartedMatchWith(author, recipient) == true)
			{
				return (null, Result.Fail(ErrorCodes.ChatSameMatch));
			}
			if (access == DirectAccess.Denied)
			{
				return (null, Result.Fail(ErrorCodes.ChatNotFriends));
			}

			return (new ChatRoute("dm", recipient, (db, mentions) => Database.Chat.InsertDirectMessage(db, author, recipient, storedType, content, mentions),
				// each side sees the conversation as dm:<the other user>
				async message =>
				{
					await RealtimeOut.User(author).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(recipient) });
					await RealtimeOut.User(recipient).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(author) });
				},
				() => [author, recipient], StaffRecipient: access == DirectAccess.Staff ? recipient : null), null);
		}

		// group:<id>, members who block each other stay in the group and never receive each other's messages
		public static async Task<(ChatRoute? Route, Failure? Failure)> GroupAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 groupID, Int64 author, string storedType, string content, Lobby? lobby)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Database.GroupInfo? group = await Database.Chat.GetGroup(db, groupID);
			if (group == null || !GroupAudience.Contains(group, author))
			{
				return (null, Result.Fail(ErrorCodes.GroupNotMember));
			}

			// a staff group reaches the holders of its linked roles as well
			IReadOnlyList<long> audience = GroupAudience.Of(group);
			HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, author);
			IEnumerable<long> reachable = lobby?.OutsideStartedMatchOf(author, audience) ?? audience;
			Int64[] recipients = reachable.Where(id => id == author || !blocked.Contains(id)).ToArray();
			Int64[] groupMembers = audience.ToArray();
			return (new ChatRoute("group", groupID, (context, mentions) => Database.Chat.InsertGroupMessage(context, groupID, author, storedType, content, mentions),
				message => RealtimeOut.Users(recipients).MessageCreate(message), () => groupMembers), null);
		}

		// Staff who have written from the portal count on one object of their own from then on, in the game too, so the game and the portal are one budget and not two
		// One entry per staff member who used the portal chat, until the service restarts
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, object> s_portalLimitKeys = new();

		// The first line from the portal takes over the game connection as the object when there is one, with what was counted on it
		public static object PortalLimitKey(long user, SharedUserData? connection) => s_portalLimitKeys.GetOrAdd(user, _ => connection ?? new object());

		public static object LimitKey(long user, SharedUserData connection) => s_portalLimitKeys.TryGetValue(user, out object? key) ? key : connection;

		// limitKey is the object the channel rate limit and the slow mode of a room count on: LimitKey for a connection and PortalLimitKey for the portal
		public static async Task<Result<SendMessageData>> SendAsync(IDbContextFactory<AppDbContext> dbFactory, Rooms.RoomService rooms, TextRules.TextRuleSet textRules, ChatTranslation translation, ILogger log, ChatRoute route, Int64 author, string displayName, int nameTag, MessageType type, string content, object limitKey)
		{
			bool channel = route.Kind == "channel";
			Sanction? mute;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				mute = await Database.Moderation.GetActiveMute(db, author)
					?? (channel ? await Database.Moderation.GetActiveRoomMute(db, author, route.TargetID) : null);
			}
			if (mute != null)
			{
				return RealtimeHub.MutedFailure(mute);
			}

			if (channel && RealtimeHub.RoomRefusal(rooms.Current.Of(route.TargetID), author, limitKey, Environment.TickCount64) is Failure roomRefused)
			{
				return roomRefused;
			}

			// only the public channel chat is rate limited, lobby hosts can kick and direct and group messages go to friends
			if (channel && !ChatRateLimiter.Channel.TryConsume(limitKey, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.ChatRateLimited, new { RetryAfterMs = retryAfterMs });
			}

			// the text rules may block the message, the text itself is stored and delivered as written
			if (textRules.ChatRefusal(content, author) is Failure refused)
			{
				return refused;
			}

			// stored before delivery, so the wire id and created_at are the stored ones and history never misses a delivered message
			ChatMessage stored;
			long[] mentions;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				// mentions resolve on the text as stored and delivered
				mentions = await ChatMentions.ResolveAsync(db, content, route.Mentionable(), outsidersByTag: channel);
				stored = await route.Store(db, mentions);

				// ids only, the audit row never holds the chat text
				if (route.StaffRecipient is Int64 staffTarget)
				{
					await Database.Moderation.LogAction(db, SanctionActions.ActorOf(author), ModerationActions.StaffMessage, AuditTargetKinds.User, staffTarget, null, new { message_id = stored.ID });
				}
			}

			string messageID = stored.ID.ToString(CultureInfo.InvariantCulture);
			Message message = new Message
			{
				Id = messageID,
				ChannelId = RealtimeHub.ConversationIDOf(stored, author),
				Type = type,
				Author = RealtimeMembers.Of(author, displayName, null, nameTag),
				Content = content,
				Mentions = ChatMentions.OrNull(mentions),
				CreatedAt = stored.CreatedAt
			};
			await route.Deliver(message);

			if (channel || route.Kind == "lobby")
			{
				translation.Fire(stored, route.TranslationAudience);
			}

			if (channel && mentions.Length > 0)
			{
				await NotifyMentionedAsync(dbFactory, log, author, route.TargetID, message, mentions);
			}

			if (channel && Program.g_Discord != null)
			{
				RealtimeOut.Fire(Program.g_Discord.SendNetworkRoomChat((int)route.TargetID, author, displayName, content));
			}

			return Result.Success(new SendMessageData { MessageId = messageID });
		}

		// MentionCreate for the mentioned users outside the channel; the message is already stored and delivered, so a failure loses only the notice
		private static async Task NotifyMentionedAsync(IDbContextFactory<AppDbContext> dbFactory, ILogger log, Int64 author, Int64 channelID, Message message, long[] mentions)
		{
			try
			{
				// every outsider spends the author's budget; the block read is spent only when someone could be notified
				Dictionary<long, MentionPresence> presence = mentions.Where(id => id != author).Distinct().ToDictionary(id => id, id => MentionNotices.PresenceOf(id, channelID));
				if (presence.Values.All(p => p == MentionPresence.InChannel))
				{
					return;
				}

				HashSet<long> blocked = presence.Values.Any(p => p == MentionPresence.Outside) ? (await BlockedOfAsync(dbFactory, author)).ToHashSet() : new HashSet<long>();
				long[] recipients = MentionNotices.Recipients(author, channelID, mentions, id => presence.GetValueOrDefault(id, MentionPresence.InChannel), blocked, MentionNotices.Throttle);
				await MentionNotices.SendAsync(message, recipients, RealtimeOut.User);
			}
			catch (Exception ex)
			{
				log.LogWarning(ex, "MentionCreate for message {MessageId} failed", message.Id);
			}
		}

		private enum DirectAccess { Denied, UnknownUser, Friend, Staff, Reply }

		// Mutual friends without a block, staff holding chat.message_anyone to anyone, and a user answering staff who wrote to them
		private static async Task<DirectAccess> DirectAccessAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 author, Int64 recipient, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 low = Math.Min(author, recipient);
			Int64 high = Math.Max(author, recipient);
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();

			bool friends = await db.Friendships.AnyAsync(f => f.UserIdLow == low && f.UserIdHigh == high);
			bool blocked = await db.Blocks.AnyAsync(b => (b.UserId == author && b.BlockedUserId == recipient) || (b.UserId == recipient && b.BlockedUserId == author));
			if (friends && !blocked)
			{
				return DirectAccess.Friend;
			}

			if (await requirePermission(Permissions.ChatMessageAnyone) == null)
			{
				return await Database.Users.Exists(db, recipient) ? DirectAccess.Staff : DirectAccess.UnknownUser;
			}

			// the user answers staff for as long as the conversation holds a stored message from them
			if (!blocked && StaffRoles.HasPermission(recipient, Permissions.ChatMessageAnyone) && await Database.Chat.HasDirectMessage(db, recipient, author))
			{
				return DirectAccess.Reply;
			}
			return DirectAccess.Denied;
		}

		// Users blocked either way with the author, read from the database so a block made through any copy counts on every copy
		internal static async Task<long[]> BlockedOfAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 author)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return (await RealtimeHub.BlockedEitherWayAsync(db, author)).ToArray();
		}
	}
}
