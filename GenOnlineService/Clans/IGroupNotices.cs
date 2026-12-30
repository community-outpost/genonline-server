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
	// What players hear about a change of a group, sent after the change is stored; a connected player hears it on every copy
	public interface IGroupNotices
	{
		Task CreatedAsync(IEnumerable<long> users, Database.GroupInfo group, IReadOnlyDictionary<long, (string Name, int Tag)> names);
		Task UpdatedAsync(IEnumerable<long> users, Database.GroupInfo group, IReadOnlyDictionary<long, (string Name, int Tag)> names);
		Task RemovedAsync(IEnumerable<long> users, long groupID, GroupRemovedReason reason);
		Task InvitedAsync(ChatGroupInvite invite, ChatGroup group, IReadOnlyDictionary<long, (string Name, int Tag)> names);
		Task InviteRemovedAsync(IEnumerable<long> users, long groupID, GroupInviteRemovedReason reason);

		// The clan shown beside a player's name, null when the player is in none
		void ClanChanged(long userID, ClanRef? clan);

		// Called with the stored roles before the change is announced, so the next role reload does not announce it again
		void RolesLinked(long groupID, IReadOnlyCollection<string> roles);
	}
}
