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
	public sealed class ChatSending
	{
		private readonly PlayerCards m_cards;
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly ChatRepository m_messages;
		private readonly SocialRepository m_social;
		private readonly GroupRepository m_groups;
		private readonly Rooms.RoomService m_rooms;
		private readonly TextRules.TextRuleService m_textRules;
		private readonly ChatTranslation m_translation;
		private readonly IChatDelivery m_delivery;
		private readonly DiscordBot? m_discord;
		private readonly SanctionRepository m_sanctions;
		private readonly Identity.UserRepository m_users;

		public ChatSending(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, StaffRoleMap staffRoles, AuditRepository audit, Names.LiveNames liveNames, ChatRepository messages, SocialRepository social, GroupRepository groups, Rooms.RoomService rooms, TextRules.TextRuleService textRules, ChatTranslation translation, IChatDelivery delivery, SanctionRepository sanctions, Identity.UserRepository users, DiscordBot? discord = null)
		{
			m_cards = cards;
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_users = users;
			m_sanctions = sanctions;
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_messages = messages;
			m_social = social;
			m_groups = groups;
			m_rooms = rooms;
			m_textRules = textRules;
			m_translation = translation;
			m_delivery = delivery;
			m_discord = discord;
		}

		internal async Task<ChatRoute> ChannelAsync(Int64 channelID, Int64 author, string storedType, string content)
		{
			Func<Message, Task> deliver = await m_delivery.ToRoomAsync(channelID, author, () => BlockedOfAsync(author));
			return new ChatRoute("channel", channelID, (db, mentions) => m_messages.InsertChannelMessage(db, channelID, author, storedType, content, mentions), deliver,
				() => m_delivery.RoomMembersSeenBy(channelID, author));
		}

		// Lobby lines are translated for the staff among the members only
		internal async Task<ChatRoute> LobbyAsync(Int64 lobbyID, Int64? matchID, Int64 author, string storedType, string content, IReadOnlyCollection<Int64> members)
		{
			Func<Message, Task> send = await m_delivery.ToLobbyAsync(lobbyID, author, members, () => BlockedOfAsync(author));
			return new ChatRoute("lobby", lobbyID, (db, mentions) => m_messages.InsertLobbyMessage(db, lobbyID, matchID, author, storedType, content, mentions),
				message =>
				{
					// lets members who leave later still report what they received
					LobbyChatAudience.Record(lobbyID, members);
					return send(message);
				},
				() => members, TranslationAudience: members);
		}

		internal async Task<(ChatRoute? Route, Failure? Failure)> DirectAsync(Int64 recipient, Int64 author, string storedType, string content, Lobby? lobby, Func<string, Task<Failure?>> requirePermission)
		{
			if (recipient <= 0 || recipient == author)
			{
				return (null, Result.Invalid("channel_id"));
			}

			DirectAccess access = await DirectAccessAsync(author, recipient, requirePermission);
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

			return (new ChatRoute("dm", recipient, (db, mentions) => m_messages.InsertDirectMessage(db, author, recipient, storedType, content, mentions),
				message => m_delivery.DirectAsync(author, recipient, message),
				() => [author, recipient], StaffRecipient: access == DirectAccess.Staff ? recipient : null), null);
		}

		// group:<id>, members who block each other stay in the group and never receive each other's messages
		internal async Task<(ChatRoute? Route, Failure? Failure)> GroupAsync(Int64 groupID, Int64 author, string storedType, string content, Lobby? lobby)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Database.GroupInfo? group = await m_groups.GetGroup(db, groupID);
			if (group == null || !GroupAudience.Contains(m_staffRoles, group, author))
			{
				return (null, Result.Fail(ErrorCodes.GroupNotMember));
			}

			// a staff group reaches the holders of its linked roles as well
			IReadOnlyList<long> audience = GroupAudience.Of(m_staffRoles, group);
			HashSet<long> blocked = await m_social.BlockedEitherWay(db, author);
			IEnumerable<long> reachable = lobby?.OutsideStartedMatchOf(author, audience) ?? audience;
			Int64[] recipients = reachable.Where(id => id == author || !blocked.Contains(id)).ToArray();
			Int64[] groupMembers = audience.ToArray();
			return (new ChatRoute("group", groupID, (context, mentions) => m_messages.InsertGroupMessage(context, groupID, author, storedType, content, mentions),
				message => m_delivery.ToUsersAsync(recipients, message), () => groupMembers), null);
		}

		// Staff who have written from the portal count on one object of their own from then on, in the game too, so the game and the portal are one budget and not two
		// One entry per staff member who used the portal chat, until the service restarts
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, object> s_portalLimitKeys = new();

		// The first line from the portal takes over the game connection as the object when there is one, with what was counted on it
		public static object PortalLimitKey(long user, SharedUserData? connection) => s_portalLimitKeys.GetOrAdd(user, _ => connection ?? new object());

		public static object LimitKey(long user, SharedUserData connection) => s_portalLimitKeys.TryGetValue(user, out object? key) ? key : connection;

		// limitKey is the object the channel rate limit and the slow mode of a room count on: LimitKey for a connection and PortalLimitKey for the portal
		internal async Task<Result<SendMessageData>> SendAsync(ChatRoute route, Int64 author, string displayName, int nameTag, MessageType type, string content, object limitKey)
		{
			bool channel = route.Kind == "channel";
			Sanction? mute;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				mute = await m_sanctions.GetActiveMute(db, author)
					?? (channel ? await m_sanctions.GetActiveRoomMute(db, author, route.TargetID) : null);
			}
			if (mute != null)
			{
				return RealtimeHub.MutedFailure(mute);
			}

			if (channel && RealtimeHub.RoomRefusal(m_staffRoles, m_rooms.Current.Of(route.TargetID), author, limitKey, Environment.TickCount64) is Failure roomRefused)
			{
				return roomRefused;
			}

			// only the public channel chat is rate limited, lobby hosts can kick and direct and group messages go to friends
			if (channel && !ChatRateLimiter.Channel.TryConsume(limitKey, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.ChatRateLimited, new { RetryAfterMs = retryAfterMs });
			}

			// the text rules may block the message, the text itself is stored and delivered as written
			if (m_textRules.Current.ChatRefusal(content, author) is Failure refused)
			{
				return refused;
			}

			// stored before delivery, so the wire id and created_at are the stored ones and history never misses a delivered message
			ChatMessage stored;
			long[] mentions;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				// mentions resolve on the text as stored and delivered
				mentions = await ChatMentions.ResolveAsync(db, m_liveNames, content, route.Mentionable(), outsidersByTag: channel);
				stored = await route.Store(db, mentions);

				// ids only, the audit row never holds the chat text
				if (route.StaffRecipient is Int64 staffTarget)
				{
					await m_audit.LogAction(db, SanctionActions.ActorOf(author), ModerationActions.StaffMessage, AuditTargetKinds.User, staffTarget, null, new { message_id = stored.ID });
				}
			}

			string messageID = stored.ID.ToString(CultureInfo.InvariantCulture);
			Message message = new Message
			{
				Id = messageID,
				ChannelId = RealtimeHub.ConversationIDOf(stored, author),
				Type = type,
				Author = m_cards.Of(author, displayName, null, nameTag),
				Content = content,
				Mentions = ChatMentions.OrNull(mentions),
				CreatedAt = stored.CreatedAt
			};
			await route.Deliver(message);

			if (channel || route.Kind == "lobby")
			{
				m_translation.Fire(stored, route.TranslationAudience);
			}

			if (channel && mentions.Length > 0)
			{
				await m_delivery.MentionedAsync(author, route.TargetID, message, mentions, () => BlockedOfAsync(author));
			}

			if (channel && m_discord != null)
			{
				RealtimeOut.Fire(m_discord.SendNetworkRoomChat((int)route.TargetID, author, displayName, content));
			}

			return Result.Success(new SendMessageData { MessageId = messageID });
		}

		private enum DirectAccess { Denied, UnknownUser, Friend, Staff, Reply }

		// Mutual friends without a block, staff holding chat.message_anyone to anyone, and a user answering staff who wrote to them
		private async Task<DirectAccess> DirectAccessAsync(Int64 author, Int64 recipient, Func<string, Task<Failure?>> requirePermission)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();

			bool friends = await m_social.AreFriends(db, author, recipient);
			bool blocked = await m_social.IsBlockedEitherWay(db, author, recipient);
			if (friends && !blocked)
			{
				return DirectAccess.Friend;
			}

			if (await requirePermission(Permissions.ChatMessageAnyone) == null)
			{
				return await m_users.Exists(db, recipient) ? DirectAccess.Staff : DirectAccess.UnknownUser;
			}

			// the user answers staff for as long as the conversation holds a stored message from them
			if (!blocked && m_staffRoles.HasPermission(recipient, Permissions.ChatMessageAnyone) && await m_messages.HasDirectMessage(db, recipient, author))
			{
				return DirectAccess.Reply;
			}
			return DirectAccess.Denied;
		}

		// Users blocked either way with the author, read from the database so a block made through any copy counts on every copy
		private async Task<long[]> BlockedOfAsync(Int64 author)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return (await m_social.BlockedEitherWay(db, author)).ToArray();
		}
	}
}
