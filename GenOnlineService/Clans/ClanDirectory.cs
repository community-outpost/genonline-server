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
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// The clan of every clan member, so a Member is built without a query. Reloaded on the reconcile tick, a change made on this copy is applied at once.
	public static class ClanDirectory
	{
		private static readonly ConcurrentDictionary<long, ClanRef> s_byUser = new();

		public static ClanRef? Of(long userID) => s_byUser.TryGetValue(userID, out ClanRef? clan) ? clan : null;

		public static void Set(long userID, ClanRef? clan)
		{
			if (clan == null)
			{
				s_byUser.TryRemove(userID, out _);
			}
			else
			{
				s_byUser[userID] = clan;
			}
		}

		// Users of the rows are set and every other user is dropped. Returns the users whose clan or tag differs from before.
		public static IReadOnlyList<long> Replace(IEnumerable<Database.GroupStore.ClanMembership> rows)
		{
			Dictionary<long, ClanRef> next = rows.ToDictionary(r => r.UserID, r => new ClanRef { Id = r.GroupID, Tag = r.Tag });
			List<long> changed = new();
			foreach (long userID in s_byUser.Keys.Where(id => !next.ContainsKey(id)).ToList())
			{
				s_byUser.TryRemove(userID, out _);
				changed.Add(userID);
			}
			foreach ((long userID, ClanRef clan) in next)
			{
				if (!s_byUser.TryGetValue(userID, out ClanRef? old) || old != clan)
				{
					changed.Add(userID);
				}
				s_byUser[userID] = clan;
			}
			return changed;
		}

		// A change made on another service copy shows here at the reload, so the players of this copy hear the member update then.
		// A change made on this copy is already in the directory and is not announced twice.
		public static async Task Reload(AppDbContext db)
		{
			foreach (long userID in Replace(await Database.GroupStore.LoadClanMemberships(db)))
			{
				RealtimeNames.RefreshMember(userID);
			}
		}

		// Members of one clan known to this copy
		public static IReadOnlyList<long> MembersOf(long clanID) => s_byUser.Where(p => p.Value.Id == clanID).Select(p => p.Key).ToList();
	}
}
