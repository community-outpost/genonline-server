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

namespace GenOnlineService.Realtime
{
	public sealed class RealtimeChatDelivery : IChatDelivery
	{
		private readonly SessionRegistry m_sessions;
		private readonly ILogger<RealtimeChatDelivery> m_log;

		public RealtimeChatDelivery(SessionRegistry sessions, ILogger<RealtimeChatDelivery> log)
		{
			m_sessions = sessions;
			m_log = log;
		}

		public async Task<Func<Message, Task>> ToRoomAsync(long roomID, long author, Func<Task<long[]>> blockedOf)
		{
			string group = RealtimeGroups.Channel(roomID);
			if (RealtimeFanout.IsShared)
			{
				return await SharedAsync(group, blockedOf);
			}

			IEnumerable<UserSession> members = RealtimeAudience.AllSessions().Where(s => s.networkRoomID == roomID);
			List<string> excluded;
			if (SocialState.Of(author) != null)
			{
				excluded = RealtimeHub.BlockedConnections(author, members);
			}
			else
			{
				// staff who write from the portal have no block list in memory, so theirs is read from the database
				HashSet<long> blocked = (await blockedOf()).ToHashSet();
				excluded = members.Where(s => blocked.Contains(s.m_UserID)).Select(RealtimeAudience.ConnectionOf).OfType<string>().ToList();
			}
			return message => RealtimeOut.GroupExcept(group, excluded).MessageCreate(message);
		}

		public async Task<Func<Message, Task>> ToLobbyAsync(long lobbyID, long author, IReadOnlyCollection<long> members, Func<Task<long[]>> blockedOf)
		{
			string group = RealtimeGroups.Lobby(lobbyID);
			if (RealtimeFanout.IsShared)
			{
				return await SharedAsync(group, blockedOf);
			}

			List<string> excluded = RealtimeHub.BlockedConnections(author, members.Select(id => m_sessions.GetSessionFromUser(id, EUserSessionType.GameClient)).OfType<UserSession>());
			return message => RealtimeOut.GroupExcept(group, excluded).MessageCreate(message);
		}

		// Every copy leaves out its own connections of the skipped users
		private static async Task<Func<Message, Task>> SharedAsync(string group, Func<Task<long[]>> blockedOf)
		{
			long[] skipped = await blockedOf();
			return message => RealtimeFanout.SendAsync(group, message, skipped);
		}

		public async Task DirectAsync(long author, long recipient, Message message)
		{
			await RealtimeOut.User(author).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(recipient) });
			await RealtimeOut.User(recipient).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(author) });
		}

		public Task ToUsersAsync(IReadOnlyList<long> users, Message message) => RealtimeOut.Users(users).MessageCreate(message);

		// an invisible member is not in the room list of the author, so a bare @name does not find them either
		public IEnumerable<long> RoomMembersSeenBy(long roomID, long author) =>
			RealtimeAudience.AllSessions().Where(s => s.networkRoomID == roomID && RealtimeAudience.ConnectionOf(s) != null
				&& RealtimeHub.ChannelVisibleTo(author, s.m_UserID, RealtimePresence.StatusOf(s.m_UserID))).Select(s => s.m_UserID);

		public async Task MentionedAsync(long author, long roomID, Message message, long[] mentions, Func<Task<long[]>> blockedOf)
		{
			try
			{
				// every outsider spends the author's budget; the block read is spent only when someone could be notified
				Dictionary<long, MentionPresence> presence = mentions.Where(id => id != author).Distinct().ToDictionary(id => id, id => MentionNotices.PresenceOf(id, roomID));
				if (presence.Values.All(p => p == MentionPresence.InChannel))
				{
					return;
				}

				HashSet<long> blocked = presence.Values.Any(p => p == MentionPresence.Outside) ? (await blockedOf()).ToHashSet() : new HashSet<long>();
				long[] recipients = MentionNotices.Recipients(author, roomID, mentions, id => presence.GetValueOrDefault(id, MentionPresence.InChannel), blocked, MentionNotices.Throttle);
				await MentionNotices.SendAsync(message, recipients, RealtimeOut.User);
			}
			catch (Exception ex)
			{
				m_log.LogWarning(ex, "MentionCreate for message {MessageId} failed", message.Id);
			}
		}
	}
}
