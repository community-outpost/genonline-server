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

using System.Collections.Concurrent;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// The users who chose to hide their clan tag and role badges, so a Member is built without a query. Reloaded on the reconcile tick, a change made on this copy is applied at once.
	public static class UndercoverDirectory
	{
		private static readonly ConcurrentDictionary<long, bool> s_users = new();

		public static bool Is(long userID) => s_users.ContainsKey(userID);

		public static void Set(long userID, bool undercover)
		{
			if (undercover)
			{
				s_users[userID] = true;
			}
			else
			{
				s_users.TryRemove(userID, out _);
			}
		}

		// Users of the list are set and every other user is dropped. Returns the users whose state differs from before.
		public static IReadOnlyList<long> Replace(IEnumerable<long> userIDs)
		{
			HashSet<long> next = userIDs.ToHashSet();
			List<long> changed = s_users.Keys.Where(id => !next.Contains(id)).ToList();
			foreach (long userID in changed)
			{
				s_users.TryRemove(userID, out _);
			}
			foreach (long userID in next)
			{
				if (s_users.TryAdd(userID, true))
				{
					changed.Add(userID);
				}
			}
			return changed;
		}

		// A change made on another service copy shows here at the reload, so the players of this copy hear the member update then
		public static async Task Reload(AppDbContext db)
		{
			foreach (long userID in Replace(await Database.Users.UndercoverUsers(db)))
			{
				RealtimeNames.RefreshMember(userID);
			}
		}
	}
}
