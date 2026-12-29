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
		private readonly SocialSets m_sets;
		private readonly RealtimePresence m_presence;
		private readonly ILogger<RealtimeChatDelivery> m_log;

		public RealtimeChatDelivery(SessionRegistry sessions, SocialSets sets, RealtimePresence presence, ILogger<RealtimeChatDelivery> log)
		{
			m_sessions = sessions;
			m_sets = sets;
			m_presence = presence;
			m_log = log;
		}

		public async Task<Func<Message, Task>> ToRoomAsync(long roomID, long author, Func<Task<long[]>> blockedOf)
		{
			string group = RealtimeGroups.Channel(roomID);
			if (RealtimeFanout.IsShared)
			{
				return await SharedAsync(group, blockedOf);
			}

			IEnumerable<UserSession> members = m_sessions.AllSessions().Where(s => s.networkRoomID == roomID);
			List<string> excluded;
			if (m_sets.OfSession(author) != null)
			{
				excluded = BlockedConnections(author, members);
			}
			else
			{
				// staff who write from the portal have no block list in memory, so theirs is read from the database
				HashSet<long> blocked = (await blockedOf()).ToHashSet();
				excluded = members.Where(s => blocked.Contains(s.m_UserID)).Select(m_sessions.ConnectionOf).OfType<string>().ToList();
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

			List<string> excluded = BlockedConnections(author, members.Select(id => m_sessions.GetSessionFromUser(id, EUserSessionType.GameClient)).OfType<UserSession>());
			return message => RealtimeOut.GroupExcept(group, excluded).MessageCreate(message);
		}

		// Connections of the given sessions whose user blocked the author or was blocked by them, exact for one copy only
		private List<string> BlockedConnections(Int64 author, IEnumerable<UserSession> sessions)
		{
			List<string> excluded = new();
			foreach (UserSession session in sessions)
			{
				if (session.m_UserID == author || !m_sets.BlockedEitherWay(author, session.m_UserID))
				{
					continue;
				}

				string? connectionID = m_sessions.ConnectionOf(session);
				if (connectionID != null)
				{
					excluded.Add(connectionID);
				}
			}
			return excluded;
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
			m_sessions.AllSessions().Where(s => s.networkRoomID == roomID && m_sessions.ConnectionOf(s) != null
				&& RealtimeHub.ChannelVisibleTo(author, s.m_UserID, m_presence.StatusOf(s.m_UserID))).Select(s => s.m_UserID);

		public async Task MentionedAsync(long author, long roomID, Message message, long[] mentions, Func<Task<long[]>> blockedOf)
		{
			try
			{
				// every outsider spends the author's budget; the block read is spent only when someone could be notified
				Dictionary<long, MentionPresence> presence = mentions.Where(id => id != author).Distinct().ToDictionary(id => id, id => MentionNotices.PresenceOf(m_sessions, id, roomID));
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
