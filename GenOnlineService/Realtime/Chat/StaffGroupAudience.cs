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

namespace GenOnlineService.Realtime
{
	public sealed record StaffGroupChange(long GroupID, IReadOnlyList<long> Gained, IReadOnlyList<long> Lost);

	// A role grant or revoke moves players in and out of the staff groups the role is linked to, on the reconcile tick that reads it
	public static class StaffGroupAudience
	{
		// Only the holders of roles change here: explicit members count on both sides, their changes are announced by the action that made them.
		// A group created since the last reload counts with its current roles on both sides.
		public static IReadOnlyList<StaffGroupChange> Changes(IReadOnlyDictionary<long, HashSet<string>> previousRoles, IReadOnlyDictionary<long, HashSet<string>> nextRoles,
			IReadOnlyDictionary<long, HashSet<string>> previousLinked, IReadOnlyDictionary<long, StaffGroupState> groups)
		{
			List<StaffGroupChange> changes = new();
			foreach ((long groupID, StaffGroupState state) in groups)
			{
				IReadOnlyCollection<string> before = previousLinked.TryGetValue(groupID, out HashSet<string>? linked) ? linked : state.Roles.ToArray();
				IReadOnlySet<long> holdersBefore = GroupAudience.HoldersOf(previousRoles, before);
				IReadOnlySet<long> holdersAfter = GroupAudience.HoldersOf(nextRoles, state.Roles.ToArray());

				long[] gained = holdersAfter.Where(id => !holdersBefore.Contains(id) && !state.Explicit.Contains(id)).Order().ToArray();
				long[] lost = holdersBefore.Where(id => !holdersAfter.Contains(id) && !state.Explicit.Contains(id)).Order().ToArray();
				if (gained.Length > 0 || lost.Length > 0)
				{
					changes.Add(new StaffGroupChange(groupID, gained, lost));
				}
			}
			return changes;
		}

		// The users whose audience of one group changed between two lists of recipients, for the action that edits the roles or members
		public static (IReadOnlyList<long> Gained, IReadOnlyList<long> Lost) Between(IReadOnlyCollection<long> before, IReadOnlyCollection<long> after)
		{
			return (after.Where(id => !before.Contains(id)).Distinct().ToList(), before.Where(id => !after.Contains(id)).Distinct().ToList());
		}
	}
}
