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

using GenOnlineService.Identity;
using GenOnlineService.Names;

namespace GenOnlineService
{
	// Reads the clan tags and the hidden profiles again on the reconcile tick
	public sealed class MemberDirectories
	{
		private readonly ClanDirectory m_clans;
		private readonly UndercoverDirectory m_undercover;
		private readonly GroupRepository m_groups;
		private readonly UserRepository m_users;
		private readonly INameNotices m_notices;

		public MemberDirectories(ClanDirectory clans, UndercoverDirectory undercover, GroupRepository groups, UserRepository users, INameNotices notices)
		{
			m_clans = clans;
			m_undercover = undercover;
			m_groups = groups;
			m_users = users;
			m_notices = notices;
		}

		// A change made on another service copy shows here at the reload, so the players of this copy hear the member update then.
		// A change made on this copy is already in the directories and is not announced twice.
		public async Task ReloadAsync(AppDbContext db)
		{
			Announce(m_clans.Replace(await m_groups.LoadClanMemberships(db)));
			Announce(m_undercover.Replace(await m_users.UndercoverUsers(db)));
		}

		private void Announce(IReadOnlyList<long> changed)
		{
			foreach (long userID in changed)
			{
				m_notices.MemberChanged(userID);
			}
		}
	}
}
