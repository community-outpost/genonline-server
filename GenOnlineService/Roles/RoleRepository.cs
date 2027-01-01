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

namespace GenOnlineService
{
	// The rows of the role definitions and of who holds them
	public sealed class RoleRepository(StaffRoleMap staffRoles)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(RoleRepository));

		public Task<List<string>> NamesOf(AppDbContext db, Int64 userID) => db.UserRoles.Where(r => r.UserID == userID).Select(r => r.Role).ToListAsync();

		// Every source counts, so an upstream grant and a local grant of the same role read as one role
		public async Task<List<string>> DistinctNamesOf(AppDbContext db, Int64 userID)
		{
			try
			{
				return await db.UserRoles.AsNoTracking().Where(r => r.UserID == userID).Select(r => r.Role).Distinct().ToListAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "DistinctNamesOf failed");
				return new List<string>();
			}
		}

		// The roles in the database decide, so a role granted on another copy counts at once
		public async Task<bool> IsExemptFromAutomationAsync(AppDbContext db, Int64 userID) => staffRoles.ExemptFromAutomation(await DistinctNamesOf(db, userID));

		// The roles as the checks read them, the built-in defaults while the tables are empty
		public async Task<RoleCatalog> LoadCatalogAsync(AppDbContext db, CancellationToken cancellationToken = default)
		{
			List<StoredRole> roles = await db.StoredRoles.AsNoTracking().ToListAsync(cancellationToken);
			if (roles.Count == 0)
			{
				return RoleCatalog.Defaults;
			}

			List<StoredRolePermission> permissions = await db.StoredRolePermissions.AsNoTracking().ToListAsync(cancellationToken);
			ILookup<string, string> byRole = permissions.ToLookup(p => p.Role, p => p.Permission, StringComparer.Ordinal);
			return RoleCatalog.From(roles.Select(r => new RoleDefinition(r.Name, r.DisplayName, r.Color, r.Description, r.Position, r.BuiltIn,
				new HashSet<string>(byRole[r.Name], StringComparer.Ordinal), r.Tag)));
		}

		public async Task<Dictionary<string, int>> MemberCountsAsync(AppDbContext db, CancellationToken cancellationToken = default)
		{
			var counts = await db.UserRoles.AsNoTracking().GroupBy(r => r.Role).Select(g => new { Role = g.Key, Count = g.Select(r => r.UserID).Distinct().Count() }).ToListAsync(cancellationToken);
			return counts.ToDictionary(c => c.Role, c => c.Count, StringComparer.Ordinal);
		}

		public async Task<bool> CreateAsync(AppDbContext db, RoleChange role, Database.ModerationActor actor, DateTime now, CancellationToken cancellationToken = default)
		{
			db.StoredRoles.Add(new StoredRole
			{
				Name = role.Name,
				DisplayName = role.DisplayName,
				Color = role.Color,
				Tag = role.Tag,
				Description = role.Description,
				Position = role.Position,
				BuiltIn = false,
				CreatedAt = now,
				UpdatedAt = now,
				UpdatedBy = actor.Name
			});
			db.StoredRolePermissions.AddRange(role.Permissions.Select(p => new StoredRolePermission { Role = role.Name, Permission = p }));
			db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.RoleCreate, AuditTargetKinds.Role, null, null,
				new { role = role.Name, display_name = role.DisplayName, color = role.Color, tag = role.Tag, position = role.Position, permissions = role.Permissions.Order(StringComparer.Ordinal).ToArray() }, now));
			return await SaveOrConflictAsync(db, cancellationToken);
		}

		// Writes the changed fields and the permission difference with one audit row; false when the position was taken meanwhile
		public async Task<bool> UpdateAsync(AppDbContext db, RoleDefinition before, RoleChange wanted, Database.ModerationActor actor, DateTime now, CancellationToken cancellationToken = default)
		{
			StoredRole? row = await db.StoredRoles.AsTracking().FirstOrDefaultAsync(r => r.Name == before.Name, cancellationToken);
			if (row == null)
			{
				return false;
			}

			List<StoredRolePermission> current = await db.StoredRolePermissions.AsTracking().Where(p => p.Role == before.Name).ToListAsync(cancellationToken);
			string[] added = wanted.Permissions.Except(before.Permissions).Order(StringComparer.Ordinal).ToArray();
			string[] removed = before.Permissions.Except(wanted.Permissions).Order(StringComparer.Ordinal).ToArray();

			db.StoredRolePermissions.RemoveRange(current.Where(p => removed.Contains(p.Permission) || !Permissions.IsRoleAssignable(p.Permission)));
			db.StoredRolePermissions.AddRange(added.Select(p => new StoredRolePermission { Role = before.Name, Permission = p }));

			row.DisplayName = wanted.DisplayName;
			row.Color = wanted.Color;
			row.Tag = wanted.Tag;
			row.Description = wanted.Description;
			row.Position = wanted.Position;
			row.UpdatedAt = now;
			row.UpdatedBy = actor.Name;

			db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.RoleUpdate, AuditTargetKinds.Role, null, null, new
			{
				role = before.Name,
				display_name = wanted.DisplayName != before.DisplayName ? wanted.DisplayName : null,
				color_changed = wanted.Color != before.Color,
				tag_changed = wanted.Tag != before.Tag,
				description_changed = wanted.Description != before.Description,
				position = wanted.Position != before.Position ? wanted.Position : (int?)null,
				added,
				removed
			}, now));
			return await SaveOrConflictAsync(db, cancellationToken);
		}

		// Moves the roles to their new positions in one transaction with one audit row; false when the roles or their positions differ from the planned catalog
		public async Task<bool> ReorderAsync(AppDbContext db, RoleCatalog planned, IReadOnlyList<string> order, IReadOnlyDictionary<string, int> positions, Database.ModerationActor actor, DateTime now, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			List<StoredRole> all = await db.StoredRoles.AsTracking().ToListAsync(cancellationToken);
			if (all.Count != planned.Roles.Count || all.Any(r => !planned.Roles.TryGetValue(r.Name, out RoleDefinition? plan) || plan.Position != r.Position))
			{
				return false;
			}
			List<StoredRole> rows = all.Where(r => positions.ContainsKey(r.Name)).ToList();

			var moved = rows.Select(r => new { role = r.Name, from = r.Position, to = positions[r.Name] }).OrderByDescending(m => m.to).ToArray();
			try
			{
				// the unique position index checks each row on its own, so the moved roles step aside to free positions first
				int parked = 0;
				foreach (StoredRole row in rows)
				{
					row.Position = -++parked;
				}
				await db.SaveChangesAsync(cancellationToken);

				foreach (StoredRole row in rows)
				{
					row.Position = positions[row.Name];
					row.UpdatedAt = now;
					row.UpdatedBy = actor.Name;
				}
				db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.RoleReorder, AuditTargetKinds.Role, null, null, new { order, moved }, now));
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return true;
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				db.ChangeTracker.Clear();
				return false;
			}
		}

		// Takes the role away from everyone who held it, then removes the role with its permissions; returns how many people held it
		public async Task<int> DeleteAsync(AppDbContext db, RoleDefinition role, Database.ModerationActor actor, DateTime now, CancellationToken cancellationToken = default)
		{
			// one transaction, so a failure never leaves the members stripped from a role that still exists
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			int members = await db.UserRoles.Where(r => r.Role == role.Name).Select(r => r.UserID).Distinct().CountAsync(cancellationToken);
			await db.UserRoles.Where(r => r.Role == role.Name).ExecuteDeleteAsync(cancellationToken);
			await db.StoredRoles.Where(r => r.Name == role.Name).ExecuteDeleteAsync(cancellationToken);

			db.AuditLog.Add(Database.AuditEntries.Of(actor, ModerationActions.RoleDelete, AuditTargetKinds.Role, null, null,
				new { role = role.Name, members_removed = members, permissions = role.Permissions.Order(StringComparer.Ordinal).ToArray() }, now));
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return members;
		}

		private async Task<bool> SaveOrConflictAsync(AppDbContext db, CancellationToken cancellationToken)
		{
			try
			{
				await db.SaveChangesAsync(cancellationToken);
				return true;
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				db.ChangeTracker.Clear();
				return false;
			}
		}

		// Adds the built-in roles that are missing and never changes one that exists, so staff edits survive a restart
		public async Task EnsureSeedAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken = default)
		{
			HashSet<string> present = (await db.StoredRoles.AsNoTracking().Select(r => r.Name).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

			foreach (RoleDefinition builtIn in RoleCatalog.BuiltInDefinitions.Where(b => !present.Contains(b.Name)))
			{
				db.StoredRoles.Add(new StoredRole
				{
					Name = builtIn.Name,
					DisplayName = builtIn.DisplayName,
					Color = builtIn.Color,
					Tag = builtIn.Tag,
					Description = builtIn.Description,
					Position = builtIn.Position,
					BuiltIn = true,
					CreatedAt = now,
					UpdatedAt = now,
					UpdatedBy = "system"
				});
				db.StoredRolePermissions.AddRange(builtIn.Permissions.Select(p => new StoredRolePermission { Role = builtIn.Name, Permission = p }));
			}

			// an owner role nobody edited follows the permissions of the code, so a new permission reaches owners
			if (await db.StoredRoles.AsNoTracking().AnyAsync(r => r.Name == RoleCatalog.Owner && r.UpdatedBy == "system", cancellationToken))
			{
				HashSet<string> held = (await db.StoredRolePermissions.AsNoTracking().Where(p => p.Role == RoleCatalog.Owner).Select(p => p.Permission).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
				db.StoredRolePermissions.AddRange(Permissions.Human.Except(held).Select(p => new StoredRolePermission { Role = RoleCatalog.Owner, Permission = p }));
			}

			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another copy seeded at the same moment
				db.ChangeTracker.Clear();
			}
		}

		public async Task<List<UserRole>> All(AppDbContext db)
		{
			return await db.UserRoles.AsNoTracking().ToListAsync();
		}

		public async Task<List<UserRole>> Of(AppDbContext db, Int64 userID)
		{
			return await db.UserRoles.AsNoTracking().Where(r => r.UserID == userID).OrderBy(r => r.Role).ThenBy(r => r.Source).ToListAsync();
		}

		// The role row and its audit row are saved together, so the log never misses a change
		public async Task<bool> Grant(AppDbContext db, Int64 userID, string role, string source, string reason, Database.ModerationActor actor)
		{
			if (await db.UserRoles.AnyAsync(r => r.UserID == userID && r.Role == role && r.Source == source))
			{
				return false;
			}

			DateTime now = DateTime.UtcNow;
			db.UserRoles.Add(new UserRole { UserID = userID, Role = role, Source = source, GrantedBy = actor.Name, GrantedAt = now, Reason = String.IsNullOrEmpty(reason) ? null : reason });
			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, ModerationActions.RoleGrant, userID, reason, new { role, source }, now));

			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// a concurrent grant of the same role won, so this one changes nothing and logs nothing
				db.ChangeTracker.Clear();
				return false;
			}

			return true;
		}

		public async Task<bool> Revoke(AppDbContext db, Int64 userID, string role, string source, string reason, Database.ModerationActor actor)
		{
			UserRole? existing = await db.UserRoles.AsTracking().FirstOrDefaultAsync(r => r.UserID == userID && r.Role == role && r.Source == source);
			if (existing == null)
			{
				return false;
			}

			db.UserRoles.Remove(existing);
			db.AuditLog.Add(Database.AuditEntries.OfUser(actor, ModerationActions.RoleRevoke, userID, reason, new { role, source }, DateTime.UtcNow));
			await db.SaveChangesAsync();
			return true;
		}

		// The holders of a role, newest first, with their names
		public async Task<(int Total, List<UserRole> Rows, Dictionary<long, string> Names)> MembersAsync(AppDbContext db, string role, int skip, int take)
		{
			int total = await db.UserRoles.AsNoTracking().Where(r => r.Role == role).CountAsync();
			List<UserRole> rows = await db.UserRoles.AsNoTracking().Where(r => r.Role == role).OrderByDescending(r => r.GrantedAt).ThenBy(r => r.UserID).Skip(skip).Take(take).ToListAsync();
			List<long> ids = rows.Select(r => r.UserID).Distinct().ToList();
			Dictionary<long, string> names = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).Select(u => new { u.ID, u.Username }).ToListAsync()).ToDictionary(u => u.ID, u => u.Username);
			return (total, rows, names);
		}
	}
}
