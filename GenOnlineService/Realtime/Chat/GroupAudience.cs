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

using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Realtime
{
	// Who a group's chat reaches: the explicit members, and for a staff group also every holder of a linked role
	public static class GroupAudience
	{
		public static IReadOnlySet<long> HoldersOf(IReadOnlyDictionary<long, HashSet<string>> rolesByUser, IReadOnlyCollection<string> linkedRoles)
		{
			if (linkedRoles.Count == 0)
			{
				return new HashSet<long>();
			}
			return rolesByUser.Where(p => p.Value.Overlaps(linkedRoles)).Select(p => p.Key).ToHashSet();
		}

		public static IReadOnlyList<long> Of(IEnumerable<long> explicitMembers, IReadOnlyDictionary<long, HashSet<string>> rolesByUser, IReadOnlyCollection<string> linkedRoles)
		{
			return explicitMembers.Concat(HoldersOf(rolesByUser, linkedRoles)).Distinct().ToList();
		}

		// Only staff groups have linked roles, so the others reach their members
		public static IReadOnlyList<long> Of(StaffRoleMap staffRoles, Database.GroupInfo group)
		{
			return group.Group.Kind == GroupKind.Staff ? Of(group.MemberIDs, staffRoles.RolesByUser, group.LinkedRoles) : group.MemberIDs;
		}

		public static bool Contains(Database.GroupInfo group, long userId, IReadOnlyCollection<string> userRoles)
		{
			return group.MemberIDs.Contains(userId) || (group.Group.Kind == GroupKind.Staff && userRoles.Any(group.LinkedRoles.Contains));
		}

		public static bool Contains(StaffRoleMap staffRoles, Database.GroupInfo group, long userId) => Contains(group, userId, staffRoles.RolesOf(userId));

		// The check behind sending, reading history and marking read: an explicit member, or a holder of a role linked to the staff group
		public static async Task<bool> IsAudienceAsync(StaffRoleMap staffRoles, GroupRepository groups, AppDbContext db, long groupId, long userId)
		{
			if (await groups.IsGroupMember(db, groupId, userId))
			{
				return true;
			}

			string[] roles = staffRoles.RolesOf(userId).ToArray();
			return roles.Length > 0 && await groups.IsLinkedToAny(db, groupId, roles);
		}
	}
}
