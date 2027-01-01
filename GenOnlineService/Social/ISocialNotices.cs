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
	// Told after a friend request, friendship or block is stored: the lists kept for connected players change first, then the players hear of it.
	// Each reaches both players on every copy
	public interface ISocialNotices
	{
		Task RequestSentAsync(long from, long to);

		// Withdrawn or declined, which nobody is told
		Task RequestRemovedAsync(long from, long to);

		// A block drops the waiting requests between two players before it is stored, only their lists change
		void RequestsDropped(long userID, long otherID);

		Task FriendsAsync(long acceptedBy, long askedBy);
		Task FriendRemovedAsync(long userID, long otherID);

		// Also sent again for an unchanged block, so a copy that missed the first message catches up
		Task BlockChangedAsync(long userID, long otherID, bool blocked);
	}
}
