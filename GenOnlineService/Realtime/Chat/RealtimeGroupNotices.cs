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
	public sealed class RealtimeGroupNotices(ClanDirectory clans, PlayerCards cards, StaffGroupLinks links, Names.INameNotices members) : IGroupNotices
	{
		public Task CreatedAsync(IEnumerable<long> users, Database.GroupInfo group, IReadOnlyDictionary<long, (string Name, int Tag)> names) =>
			RealtimeOut.Users(users).GroupCreate(new GroupEvent { Group = RealtimeHub.ToWireGroup(cards, group, names) });

		public Task UpdatedAsync(IEnumerable<long> users, Database.GroupInfo group, IReadOnlyDictionary<long, (string Name, int Tag)> names) =>
			RealtimeOut.Users(users).GroupUpdate(new GroupEvent { Group = RealtimeHub.ToWireGroup(cards, group, names) });

		public Task RemovedAsync(IEnumerable<long> users, long groupID, GroupRemovedReason reason) =>
			RealtimeOut.Users(users).GroupRemoved(new GroupRemovedEvent { GroupId = groupID, Reason = reason });

		public Task InvitedAsync(ChatGroupInvite invite, ChatGroup group, IReadOnlyDictionary<long, (string Name, int Tag)> names) =>
			RealtimeOut.User(invite.UserID).GroupInviteCreate(new GroupInviteCreateEvent { Invite = RealtimeHub.ToWireInvite(cards, invite, group, names) });

		public Task InviteRemovedAsync(IEnumerable<long> users, long groupID, GroupInviteRemovedReason reason) =>
			RealtimeOut.Users(users).GroupInviteRemove(new GroupInviteRemoveEvent { GroupId = groupID, Reason = reason });

		// The clan is part of the member, so it refreshes for everyone who sees the name
		public void ClanChanged(long userID, ClanRef? clan)
		{
			clans.Set(userID, clan);
			members.MemberChanged(userID);
		}

		public void RolesLinked(long groupID, IReadOnlyCollection<string> roles) => links.Note(groupID, roles);
	}
}
