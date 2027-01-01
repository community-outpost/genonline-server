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
using System.Globalization;

namespace GenOnlineService.Realtime
{
	public sealed class RealtimeMessageNotices : IMessageNotices
	{
		public async Task DeletedAsync(ChatMessage message, IReadOnlyCollection<long> groupMembers)
		{
			string id = message.ID.ToString(CultureInfo.InvariantCulture);
			switch (message.Kind)
			{
				case ChatMessageKinds.Channel:
				{
					string channel = Database.Chat.ChannelConversationKey(message.ChannelID ?? -1);
					await RealtimeOut.Group(RealtimeGroups.Channel(message.ChannelID ?? -1)).MessageDelete(new MessageRefEvent { ChannelId = channel, MessageId = id });
					break;
				}
				case ChatMessageKinds.Lobby:
				{
					Int64 lobbyID = message.LobbyID ?? -1;
					await RealtimeOut.Lobby(lobbyID).MessageDelete(new MessageRefEvent { ChannelId = RealtimeGroups.Lobby(lobbyID), MessageId = id });
					break;
				}
				case ChatMessageKinds.Match:
				{
					// the lobby group only reaches players while the lobby exists, the match line has no other audience
					if (message.LobbyID is Int64 matchLobby)
					{
						await RealtimeOut.Lobby(matchLobby).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.MatchConversationKey(message.MatchID ?? -1), MessageId = id });
					}
					break;
				}
				case ChatMessageKinds.Group:
				{
					// the current audience, a member who left lost the history with the group
					await RealtimeOut.Users(groupMembers).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.GroupConversationKey(message.GroupID ?? -1), MessageId = id });
					break;
				}
				default:
				{
					Int64 recipient = message.RecipientID ?? -1;
					await RealtimeOut.User(message.SenderID).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.DirectConversationKey(recipient), MessageId = id });
					await RealtimeOut.User(recipient).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.DirectConversationKey(message.SenderID), MessageId = id });
					break;
				}
			}
		}

		public async Task DeletedInRoomAsync(long roomID, IEnumerable<long> messageIDs)
		{
			string channel = Database.Chat.ChannelConversationKey(roomID);
			foreach (long id in messageIDs)
			{
				await RealtimeOut.Group(RealtimeGroups.Channel(roomID)).MessageDelete(new MessageRefEvent { ChannelId = channel, MessageId = id.ToString(CultureInfo.InvariantCulture) });
			}
		}

		public Task ReadAsync(long userID, string conversation) => RealtimeOut.User(userID).ReadMarker(new ReadMarkerEvent { ChannelId = conversation });
	}
}
