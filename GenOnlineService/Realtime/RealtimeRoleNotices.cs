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
	// The linked roles each staff group had at the last reload, shared by the reload and the action that edits them
	public sealed class StaffGroupLinks
	{
		private readonly object m_gate = new();

		// null before the first reload
		private Dictionary<long, HashSet<string>>? m_linked;

		// The linked roles of a group changed through its action, so the next reload does not announce the same change again on this copy
		public void Note(long groupID, IEnumerable<string> roles)
		{
			lock (m_gate)
			{
				if (m_linked != null)
				{
					m_linked[groupID] = roles.ToHashSet(StringComparer.Ordinal);
				}
			}
		}

		// Answers what was linked at the last reload, the first one compares with itself
		public Dictionary<long, HashSet<string>> Replace(Dictionary<long, HashSet<string>> now)
		{
			lock (m_gate)
			{
				Dictionary<long, HashSet<string>> previous = m_linked ?? now;
				m_linked = now;
				return previous;
			}
		}
	}

	public sealed class RealtimeRoleNotices(PlayerCards cards, SessionRegistry sessions, Names.LiveNames liveNames, GroupRepository groups, StaffGroupLinks links, ILogger<RealtimeRoleNotices> log) : IRoleNotices
	{
		public async Task ChangedAsync(AppDbContext db, RolesChange change)
		{
			foreach ((Int64 userID, IReadOnlyList<string> features) in ClientFeatures.Changes(change))
			{
				Tell(userID, nameof(IRealtimeClient.FeaturesUpdate), client => client.FeaturesUpdate(new FeaturesUpdateEvent { Features = features }));
			}

			IEnumerable<Int64> online = sessions.GetUserDataCache().Values.SelectMany(byUser => byUser.Keys);
			foreach ((Int64 userID, IReadOnlyList<string> permissions) in PermissionUpdates.Changes(change.PreviousCatalog, change.PreviousPermissions, change.Catalog, change.Permissions, online))
			{
				Tell(userID, nameof(IRealtimeClient.PermissionsUpdate), client => client.PermissionsUpdate(new PermissionsUpdateEvent { Permissions = permissions }));
			}

			TellBadges(change);
			await TellStaffGroupsAsync(db, change);
		}

		// one user's failure never costs the others their update, the role maps are already swapped
		private void Tell(Int64 userID, string update, Func<IRealtimeClient, Task> send)
		{
			try
			{
				foreach (UserSession session in sessions.GetAllDataFromUser(userID))
				{
					RealtimeOut.Fire(send(RealtimeOut.Session(sessions, session)));
				}
			}
			catch (Exception ex)
			{
				log.LogWarning(ex, "{Update} for user {UserID} failed", update, userID);
			}
		}

		private void TellBadges(RolesChange change)
		{
			IReadOnlyDictionary<string, BadgeDefinition> next = RealtimeBadges.Definitions(change.Catalog);
			IReadOnlyDictionary<string, BadgeDefinition> old = RealtimeBadges.Definitions(change.PreviousCatalog);
			if (old.Count == next.Count && old.All(b => next.TryGetValue(b.Key, out BadgeDefinition? d) && d == b.Value))
			{
				return;
			}

			BadgesUpdateEvent update = new BadgesUpdateEvent { Badges = next };
			foreach (UserSession session in sessions.GetUserDataCache().Values.SelectMany(byUser => byUser.Values).ToList())
			{
				try
				{
					RealtimeOut.Fire(RealtimeOut.Session(sessions, session).BadgesUpdate(update));
				}
				catch (Exception ex)
				{
					log.LogWarning(ex, "BadgesUpdate for user {UserID} failed", session.m_UserID);
				}
			}
		}

		private async Task TellStaffGroupsAsync(AppDbContext db, RolesChange change)
		{
			try
			{
				Dictionary<long, StaffGroupState> staffGroups = await groups.LoadStaffGroups(db);
				Dictionary<long, HashSet<string>> previousLinked = links.Replace(staffGroups.ToDictionary(g => g.Key, g => g.Value.Roles.ToHashSet(StringComparer.Ordinal)));
				foreach (StaffGroupChange moved in StaffGroupAudience.Changes(change.PreviousRoles, change.Roles, previousLinked, staffGroups))
				{
					await TellStaffGroupAsync(db, moved);
				}
			}
			catch (Exception ex)
			{
				log.LogWarning(ex, "Staff group audiences were not announced after the role reload");
			}
		}

		private async Task TellStaffGroupAsync(AppDbContext db, StaffGroupChange change)
		{
			List<UserSession> gained = change.Gained.SelectMany(sessions.GetAllDataFromUser).ToList();
			List<UserSession> lost = change.Lost.SelectMany(sessions.GetAllDataFromUser).ToList();
			foreach (UserSession session in lost)
			{
				RealtimeOut.Fire(RealtimeOut.Session(sessions, session).GroupRemoved(new GroupRemovedEvent { GroupId = change.GroupID, Reason = GroupRemovedReason.Removed }));
			}
			if (gained.Count > 0 && await groups.GetGroup(db, change.GroupID) is Database.GroupInfo group)
			{
				Group wire = RealtimeHub.ToWireGroup(cards, group, await liveNames.OfAsync(db, group.MemberIDs));
				foreach (UserSession session in gained)
				{
					RealtimeOut.Fire(RealtimeOut.Session(sessions, session).GroupCreate(new GroupEvent { Group = wire }));
				}
			}
		}
	}
}
