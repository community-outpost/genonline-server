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
	public sealed record StaffGroupChange(long GroupID, IReadOnlyList<long> Gained, IReadOnlyList<long> Lost);

	// A role grant or revoke moves players in and out of the staff groups the role is linked to, on the reconcile tick that reads it
	public static class StaffGroupAudience
	{
		private static readonly ILogger s_log = AppLog.For(typeof(StaffGroupAudience));
		private static readonly object s_gate = new();

		// The linked roles each staff group had at the last reload, null before the first one
		private static Dictionary<long, HashSet<string>>? s_linked;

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

		// The linked roles of a group changed through its action, so the next reload does not announce the same change again on this copy
		public static void NoteLinked(long groupID, IEnumerable<string> roles)
		{
			lock (s_gate)
			{
				if (s_linked != null)
				{
					s_linked[groupID] = roles.ToHashSet(StringComparer.Ordinal);
				}
			}
		}

		// Called by StaffRoles.Reload after it swaps the role maps. Each copy sends to its own connections only.
		public static async Task PublishChangesAsync(AppDbContext db, IReadOnlyDictionary<long, HashSet<string>> previousRoles, IReadOnlyDictionary<long, HashSet<string>> nextRoles)
		{
			try
			{
				Dictionary<long, StaffGroupState> groups = await Database.GroupStore.LoadStaffGroups(db);
				Dictionary<long, HashSet<string>> now = groups.ToDictionary(g => g.Key, g => g.Value.Roles.ToHashSet(StringComparer.Ordinal));
				Dictionary<long, HashSet<string>> previousLinked;
				lock (s_gate)
				{
					previousLinked = s_linked ?? now;
					s_linked = now;
				}

				foreach (StaffGroupChange change in Changes(previousRoles, nextRoles, previousLinked, groups))
				{
					await PublishAsync(db, change);
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Staff group audiences were not announced after the role reload");
			}
		}

		private static async Task PublishAsync(AppDbContext db, StaffGroupChange change)
		{
			List<UserSession> gained = change.Gained.SelectMany(RealtimeOut.Sessions.GetAllDataFromUser).ToList();
			List<UserSession> lost = change.Lost.SelectMany(RealtimeOut.Sessions.GetAllDataFromUser).ToList();
			if (gained.Count == 0 && lost.Count == 0)
			{
				return;
			}

			foreach (UserSession session in lost)
			{
				RealtimeOut.Fire(RealtimeOut.Session(session).GroupRemoved(new GroupRemovedEvent { GroupId = change.GroupID, Reason = GroupRemovedReason.Removed }));
			}
			if (gained.Count > 0)
			{
				Database.GroupInfo? group = await Database.Chat.GetGroup(db, change.GroupID);
				if (group != null)
				{
					Group wire = RealtimeHub.ToWireGroup(group, await RealtimeHub.NamesAsync(db, group.MemberIDs));
					foreach (UserSession session in gained)
					{
						RealtimeOut.Fire(RealtimeOut.Session(session).GroupCreate(new GroupEvent { Group = wire }));
					}
				}
			}
		}
	}
}
