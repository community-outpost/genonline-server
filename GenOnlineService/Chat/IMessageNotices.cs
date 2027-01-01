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
	// What the readers of a conversation hear about its stored lines, on every copy
	public interface IMessageNotices
	{
		// groupMembers are the current audience of a group line, no other kind needs them
		Task DeletedAsync(ChatMessage message, IReadOnlyCollection<long> groupMembers);

		Task DeletedInRoomAsync(long roomID, IEnumerable<long> messageIDs);

		// The other clients of the same player clear their unread mark
		Task ReadAsync(long userID, string conversation);
	}
}
