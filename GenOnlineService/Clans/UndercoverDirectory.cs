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

namespace GenOnlineService
{
	// The users who chose to hide their clan tag and role badges, so a Member is built without a query. Reloaded on the reconcile tick, a change made on this copy is applied at once.
	public sealed class UndercoverDirectory
	{
		private readonly ConcurrentDictionary<long, bool> m_users = new();

		public bool Is(long userID) => m_users.ContainsKey(userID);

		public void Set(long userID, bool undercover)
		{
			if (undercover)
			{
				m_users[userID] = true;
			}
			else
			{
				m_users.TryRemove(userID, out _);
			}
		}

		// Users of the list are set and every other user is dropped. Returns the users whose state differs from before.
		public IReadOnlyList<long> Replace(IEnumerable<long> userIDs)
		{
			HashSet<long> next = userIDs.ToHashSet();
			List<long> changed = m_users.Keys.Where(id => !next.Contains(id)).ToList();
			foreach (long userID in changed)
			{
				m_users.TryRemove(userID, out _);
			}
			foreach (long userID in next)
			{
				if (m_users.TryAdd(userID, true))
				{
					changed.Add(userID);
				}
			}
			return changed;
		}
	}
}
