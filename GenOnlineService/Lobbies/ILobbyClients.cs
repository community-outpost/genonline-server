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

namespace GenOnlineService
{
	// Whom a lobby or the matchmaking queue sends to. The events themselves are the wire contract of IRealtimeClient
	public interface ILobbyClients
	{
		// One session, nobody when it no longer owns a connection
		IRealtimeClient Of(UserSession? session);

		// The game client of a player
		IRealtimeClient Game(long userID);

		// Every connection in the lobby
		IRealtimeClient Everyone(long lobbyID);

		// The connection of the session hears what is sent to the lobby from now on, or no longer. Without a connection nothing happens
		Task EnterAsync(UserSession session, long lobbyID);
		Task LeaveAsync(UserSession session, long lobbyID);

		// The player left the chat room for a lobby
		void LeftRoom(UserSession session, short oldRoom);

		// Friends hear where the player is now
		void PresenceChanged(long userID);

		// Starts a send without waiting for it, a failure is only logged
		void Send(Task send);
	}
}
