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
	// The roles before and after a reload
	public sealed record RolesChange(RoleCatalog PreviousCatalog, IReadOnlyDictionary<Int64, HashSet<string>> PreviousRoles, IReadOnlyDictionary<Int64, HashSet<string>> PreviousPermissions,
		RoleCatalog Catalog, IReadOnlyDictionary<Int64, HashSet<string>> Roles, IReadOnlyDictionary<Int64, HashSet<string>> Permissions);

	// Tells the connected players of this copy what a reload changed for them; every copy reloads, so each tells only its own
	public interface IRoleNotices
	{
		Task ChangedAsync(AppDbContext db, RolesChange change);
	}

	// Reads the roles again after a change and on the reconcile tick, so one made in the database applies without a restart
	public sealed class StaffRoleReload(StaffRoleMap map, RoleRepository rows, IRoleNotices notices, ILogger<StaffRoleReload> log)
	{
		private string m_lastUnknownRoles = String.Empty;

		public async Task RunAsync(AppDbContext db)
		{
			RoleCatalog catalog = await rows.LoadCatalogAsync(db);
			List<UserRole> held = await rows.All(db);
			RolesChange change = map.Apply(catalog, held);

			// the warning repeats only when the set of unknown roles changes, not on every reload
			string unknown = string.Join(", ", held.Select(r => r.Role).Where(r => !catalog.IsKnown(r)).Distinct().OrderBy(r => r, StringComparer.Ordinal));
			if (unknown.Length > 0 && unknown != m_lastUnknownRoles)
			{
				log.LogWarning("Ignoring unknown role(s) {Roles} in user_roles", unknown);
			}
			m_lastUnknownRoles = unknown;

			// every role source writes user_roles, so this is the one place a feature or permission list changes
			await notices.ChangedAsync(db, change);
		}
	}
}
