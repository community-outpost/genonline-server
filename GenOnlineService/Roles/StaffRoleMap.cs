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

namespace GenOnlineService
{
	// Who holds which role and what each role may do, the in-memory copy every check reads; swapped by StaffRoleReload only
	public sealed class StaffRoleMap
	{
		private volatile RoleCatalog m_catalog = RoleCatalog.Defaults;
		private volatile Dictionary<Int64, HashSet<string>> m_permissionsByUser = new();
		private volatile Dictionary<Int64, HashSet<string>> m_rolesByUser = new();

		public RoleCatalog Catalog => m_catalog;

		public IReadOnlyCollection<string> All => m_catalog.Assignable.Select(r => r.Name).ToList();

		public bool IsKnown(string role) => m_catalog.IsKnown(role);

		public bool NeedsTwoFactor(string role) => m_catalog.NeedsTwoFactor(role);

		public bool ExemptFromAutomation(IEnumerable<string> roles) => m_catalog.ExemptFromAutomation(roles);

		public bool HasPermission(Int64 userID, string permission)
		{
			return m_permissionsByUser.TryGetValue(userID, out HashSet<string>? permissions)
				? permissions.Contains(permission)
				: m_catalog.EveryoneRole.Permissions.Contains(permission);
		}

		// Only users with a role row, so a permission of the everyone role lists nobody
		public IEnumerable<Int64> HoldersOf(string permission) => m_permissionsByUser.Where(p => p.Value.Contains(permission)).Select(p => p.Key);

		public IReadOnlyCollection<string> PermissionsOf(Int64 userID)
		{
			return m_permissionsByUser.TryGetValue(userID, out HashSet<string>? permissions) ? permissions : m_catalog.EveryoneRole.Permissions;
		}

		public int Rank(Int64 userID) => RankOf(RolesOf(userID));

		public int RankOf(IEnumerable<string> roles) => m_catalog.PositionOf(roles);

		public int PositionOf(IEnumerable<string> roles) => m_catalog.PositionOf(roles);

		// Only a strictly higher rank may act on a user, so nobody acts on their peers or seniors
		public bool Outranks(int actorRank, Int64 targetID) => actorRank > Rank(targetID);

		public bool CanModerate(Int64 actorID, Int64 targetID) => actorID != targetID && Outranks(Rank(actorID), targetID);

		// True when either user holds chat.message_anyone, a block then does not hide their direct conversation
		public bool IsStaffConversation(Int64 userA, Int64 userB) => HasPermission(userA, Permissions.ChatMessageAnyone) || HasPermission(userB, Permissions.ChatMessageAnyone);

		// The roles of every user who holds one, as the last reload read them
		public IReadOnlyDictionary<Int64, HashSet<string>> RolesByUser => m_rolesByUser;

		public IReadOnlyCollection<string> RolesOf(Int64 userID)
		{
			return m_rolesByUser.TryGetValue(userID, out HashSet<string>? roles) ? roles : Array.Empty<string>();
		}

		// A role the service does not know grants nothing, so a typo in the database never widens access. Every player also
		// holds the everyone role.
		public HashSet<string> PermissionsFor(IEnumerable<string> roles) => m_catalog.PermissionsFor(roles);

		// Swaps in what the database holds and answers what was there before, so the callers told of the change see both sides
		internal RolesChange Apply(RoleCatalog catalog, IReadOnlyCollection<UserRole> rows)
		{
			// the definitions go first, so the user maps below are built with the roles as they are now
			RoleCatalog previousCatalog = m_catalog;
			m_catalog = catalog;
			Dictionary<Int64, HashSet<string>> next = rows
				.GroupBy(r => r.UserID)
				.ToDictionary(g => g.Key, g => PermissionsFor(g.Select(r => r.Role)));

			Dictionary<Int64, HashSet<string>> previousRoles = m_rolesByUser;
			Dictionary<Int64, HashSet<string>> previousPermissions = m_permissionsByUser;
			// ranks go first, so a new permission holder is never moderatable as a player while the swap runs
			Dictionary<Int64, HashSet<string>> roles = rows
				.Where(r => IsKnown(r.Role))
				.GroupBy(r => r.UserID)
				.ToDictionary(g => g.Key, g => new HashSet<string>(g.Select(r => r.Role), StringComparer.Ordinal));
			m_rolesByUser = roles;
			m_permissionsByUser = next;
			return new RolesChange(previousCatalog, previousRoles, previousPermissions, catalog, roles, next);
		}
	}
}
