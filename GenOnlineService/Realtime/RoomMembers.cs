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
	// The member lists of the chat rooms: who joined, left or changed status, told to everyone in the room
	public sealed class RoomMembers(SessionRegistry sessions, RealtimePresence presence)
	{
		// Each copy sends only to its own connections, so no connection hears the change twice
		public async Task PublishRoomsAsync(RoomCatalogData catalog)
		{
			ChannelsUpdateEvent update = new() { Channels = catalog.Channels() };
			foreach (UserSession session in sessions.AllSessions().ToList())
			{
				try
				{
					if (sessions.ConnectionOf(session) != null)
					{
						RealtimeOut.Fire(RealtimeOut.Session(sessions, session).ChannelsUpdate(update));
					}
					await MoveFromHiddenRoomAsync(session, catalog);
				}
				catch (Exception ex)
				{
					AppLog.For(typeof(RealtimeHub)).LogWarning(ex, "ChannelsUpdate for user {UserID} failed", session.m_UserID);
				}
			}
		}

		// A player who joins a lobby leaves the room for the others until the client joins a room again
		public void LeaveForLobby(UserSession session, Int16 oldChannel)
		{
			if (oldChannel < 0)
			{
				return;
			}

			string? connectionID = sessions.ConnectionOf(session);
			if (connectionID != null)
			{
				RealtimeOut.Fire(RealtimeOut.RemoveFromGroupAsync(connectionID, RealtimeGroups.Channel(oldChannel)));
			}
			RealtimeOut.Fire(LeaveAsync(session, oldChannel));
			presence.Publish(session.m_UserID);
		}

		// A session in a room that is no longer listed moves to the default of its parent, the way a channel join does
		private async Task MoveFromHiddenRoomAsync(UserSession session, RoomCatalogData catalog)
		{
			Int16 oldChannel = session.networkRoomID;
			if (session.selectedNetworkRoomID >= 0)
			{
				session.selectedNetworkRoomID = (Int16)catalog.FallbackRoomID(session.selectedNetworkRoomID);
			}
			if (oldChannel < 0)
			{
				return;
			}

			Int16 newChannel = (Int16)catalog.FallbackRoomID(oldChannel);
			if (newChannel == oldChannel)
			{
				return;
			}

			session.networkRoomID = newChannel;
			string? connectionID = sessions.ConnectionOf(session);
			if (connectionID != null)
			{
				await RealtimeOut.RemoveFromGroupAsync(connectionID, RealtimeGroups.Channel(oldChannel));
			}
			await LeaveAsync(session, oldChannel);

			if (newChannel >= 0 && connectionID != null)
			{
				await JoinAsync(session, newChannel);
				await RealtimeOut.AddToGroupAsync(connectionID, RealtimeGroups.Channel(newChannel));
				RealtimeOut.Fire(SendAsync(RealtimeOut.Session(sessions, session), session, newChannel));
			}
			presence.Publish(session.m_UserID);
		}

		public async Task JoinAsync(UserSession session, Int16 channelID)
		{
			if (presence.StatusOf(session.m_UserID) != PresenceStatus.Invisible)
			{
				string channel = RealtimeGroups.Channel(channelID);
				await RealtimeOut.Group(channel).MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(sessions, session) });
			}
		}

		// MemberRemove carries only the user id, so the user's sessions still in the channel are added again
		public async Task LeaveAsync(UserSession leaving, Int16 channelID)
		{
			// an invisible user was never announced to the others
			if (presence.StatusOf(leaving.m_UserID) == PresenceStatus.Invisible)
			{
				return;
			}

			string channel = RealtimeGroups.Channel(channelID);
			IRealtimeClient audience = RealtimeOut.Group(channel);
			await audience.MemberRemove(new MemberRemoveEvent { ChannelId = channel, UserId = leaving.m_UserID });

			foreach (UserSession remaining in sessions.GetAllDataFromUser(leaving.m_UserID))
			{
				if (!ReferenceEquals(remaining, leaving) && remaining.networkRoomID == channelID && sessions.ConnectionOf(remaining) != null)
				{
					await audience.MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(sessions, remaining) });
				}
			}
		}

		// Going invisible removes the user from the lists of the others and coming back adds them again, their own connections keep their list
		public async Task StatusChangedAsync(Int64 userID)
		{
			foreach (UserSession session in sessions.GetAllDataFromUser(userID))
			{
				if (session.networkRoomID < 0 || sessions.ConnectionOf(session) == null)
				{
					continue;
				}

				await RealtimeOut.Group(RealtimeGroups.Channel(session.networkRoomID)).MemberUpdate(new MemberUpdateEvent { Member = RealtimeMembers.Of(sessions, session) });
			}
		}

		public async Task VisibilityChangedAsync(Int64 userID, bool visible)
		{
			List<string> own = new();
			foreach (UserSession session in sessions.GetAllDataFromUser(userID))
			{
				string? connectionID = sessions.ConnectionOf(session);
				if (connectionID != null)
				{
					own.Add(connectionID);
				}
			}

			foreach (UserSession session in sessions.GetAllDataFromUser(userID))
			{
				if (session.networkRoomID < 0 || sessions.ConnectionOf(session) == null)
				{
					continue;
				}

				string channel = RealtimeGroups.Channel(session.networkRoomID);
				IRealtimeClient audience = RealtimeOut.GroupExcept(channel, own);
				if (visible)
				{
					await audience.MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(sessions, session) });
				}
				else
				{
					await audience.MemberRemove(new MemberRemoveEvent { ChannelId = channel, UserId = userID });
				}
			}
		}

		public async Task SendAsync(IRealtimeClient client, UserSession session, Int16 channelID)
		{
			foreach (ChannelMembersEvent part in SnapshotChunks.Split(ListOf(channelID, session.m_UserID), sessions.GetWebSocketForSession(session)?.JoinsSnapshotParts ?? false))
			{
				await client.ChannelMembers(part);
			}
		}

		private ChannelMembersEvent ListOf(Int16 channelID, Int64 viewerID)
		{
			List<Member> members = new();
			foreach (UserSession session in sessions.AllSessions())
			{
				if (session.networkRoomID == channelID && sessions.ConnectionOf(session) != null
					&& RealtimeHub.ChannelVisibleTo(viewerID, session.m_UserID, presence.StatusOf(session.m_UserID)))
				{
					members.Add(RealtimeMembers.Of(sessions, session));
				}
			}

			return new ChannelMembersEvent { ChannelId = channelID, Members = members };
		}
	}
}
