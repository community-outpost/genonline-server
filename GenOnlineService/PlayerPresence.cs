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

namespace GenOnlineService
{
	// Who is online on this backend, whichever copy holds the connection. Today one copy holds them all, so its sessions answer.
	// Code that needs the connection itself or its live data asks the SessionRegistry: having none here does not mean offline.
	public sealed class PlayerPresence(SessionRegistry sessions)
	{
		public bool IsOnline(long userID) => sessions.GetSharedDataForUser(userID) != null;

		public IReadOnlySet<long> OnlineIDs() => sessions.GetUserDataCache().Values.SelectMany(byUser => byUser.Keys).Where(IsOnline).ToHashSet();

		// Sessions in each chat room
		public IReadOnlyDictionary<long, int> RoomCounts() => sessions.AllSessions().Where(s => s.networkRoomID >= 0).GroupBy(s => (long)s.networkRoomID).ToDictionary(g => g.Key, g => g.Count());

		// Every session counts, so a player with the game and the launcher open counts twice
		public int SessionCount => sessions.GetNumberOfUsersOnline();
	}
}
