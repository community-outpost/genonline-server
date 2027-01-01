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

namespace GenOnlineService.Realtime
{
	public sealed class RealtimeLobbyClients : ILobbyClients
	{
		private readonly SessionRegistry m_sessions;
		private readonly RoomMembers m_members;
		private readonly RealtimePresence m_presence;

		public RealtimeLobbyClients(SessionRegistry sessions, RoomMembers members, RealtimePresence presence)
		{
			m_sessions = sessions;
			m_members = members;
			m_presence = presence;
		}

		public IRealtimeClient Of(UserSession? session) => RealtimeOut.Session(m_sessions, session);

		public IRealtimeClient Game(long userID) => RealtimeOut.UserGame(userID);

		public IRealtimeClient Everyone(long lobbyID) => RealtimeOut.Lobby(lobbyID);

		public Task EnterAsync(UserSession session, long lobbyID) =>
			m_sessions.ConnectionOf(session) is string connectionID ? RealtimeOut.AddToGroupAsync(connectionID, RealtimeGroups.Lobby(lobbyID)) : Task.CompletedTask;

		public Task LeaveAsync(UserSession session, long lobbyID) =>
			m_sessions.ConnectionOf(session) is string connectionID ? RealtimeOut.RemoveFromGroupAsync(connectionID, RealtimeGroups.Lobby(lobbyID)) : Task.CompletedTask;

		public void LeftRoom(UserSession session, short oldRoom) => m_members.LeaveForLobby(session, oldRoom);

		public void PresenceChanged(long userID) => m_presence.Publish(userID);

		public void Send(Task send) => RealtimeOut.Fire(send);
	}
}
