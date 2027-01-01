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

namespace GenOnlineService
{
	// Carries a stored line to its readers. Room and lobby lines hand back the send: who is left out is settled before the line is stored.
	// blockedOf reads the users blocked either way with the author and runs only when that list is needed
	public interface IChatDelivery
	{
		Task<Func<Message, Task>> ToRoomAsync(long roomID, long author, Func<Task<long[]>> blockedOf);

		Task<Func<Message, Task>> ToLobbyAsync(long lobbyID, long author, IReadOnlyCollection<long> members, Func<Task<long[]>> blockedOf);

		// Each side sees the conversation as dm:<the other user>
		Task DirectAsync(long author, long recipient, Message message);

		Task ToUsersAsync(IReadOnlyList<long> users, Message message);

		// The connected members of a room the author can see, whom a bare @name can mean
		IEnumerable<long> RoomMembersSeenBy(long roomID, long author);

		// Tells the mentioned users who are online outside the room. The line is already delivered, so a failure loses only this
		Task MentionedAsync(long author, long roomID, Message message, long[] mentions, Func<Task<long[]>> blockedOf);
	}
}
