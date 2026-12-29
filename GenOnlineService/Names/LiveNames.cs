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
namespace GenOnlineService.Names
{
	// The names shown for players, whether they are online or not
	public sealed class LiveNames(SessionRegistry sessions, DisplayNameRepository rows)
	{
		// Live names of online users, stored names of the others
		public async Task<Dictionary<long, (string Name, int Tag)>> OfAsync(AppDbContext db, IEnumerable<long> userIDs)
		{
			Dictionary<long, (string Name, int Tag)> names = new();
			List<long> offline = new();
			foreach (long userID in userIDs.Distinct())
			{
				SharedUserData? live = sessions.GetSharedDataForUser(userID);
				if (live != null)
				{
					names[userID] = (live.m_strDisplayName, live.m_NameTag);
				}
				else
				{
					offline.Add(userID);
				}
			}

			if (offline.Count > 0)
			{
				foreach ((long userID, (string Name, int Tag) name) in await rows.GetBulk(db, offline))
				{
					names[userID] = name;
				}
			}
			return names;
		}
	}
}
