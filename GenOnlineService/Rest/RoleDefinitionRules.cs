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

using GenOnlineService.Realtime;

namespace GenOnlineService.Rest
{
	public sealed record RoleChange(string Name, string DisplayName, string? Color, string? Description, int Position, IReadOnlySet<string> Permissions, string? Tag = null);

	// The hierarchy rules of editing roles, as in Discord: a caller manages only roles below their own highest role, puts a role only
	// below it, and adds or removes only permissions they hold themselves. Only an owner edits the owner role, which keeps its
	// protected permissions and is never deleted, built-in roles stay, and owner, admin and everyone never move.
	public static class RoleDefinitionRules
	{
		public static Failure? ValidateFields(RoleChange wanted)
		{
			if (String.IsNullOrWhiteSpace(wanted.DisplayName) || wanted.DisplayName.Length > RoleCatalog.DisplayNameMaxLength) return Result.Invalid("display_name");
			if (wanted.Color != null && !RoleCatalog.IsValidColor(wanted.Color)) return Result.Invalid("color");
			if (!String.IsNullOrEmpty(wanted.Tag) && !RoleCatalog.IsValidTag(wanted.Tag)) return Result.Invalid("tag");
			if (wanted.Description != null && wanted.Description.Length > RoleCatalog.DescriptionMaxLength) return Result.Invalid("description");
			return null;
		}

		// A new role sits between the bottom and the owner, strictly below the caller, on a position no other role uses
		private static Failure? CheckPosition(RoleCatalog catalog, int callerPosition, string name, int position, string? keepsPositionOf)
		{
			if (position < 1 || position >= RoleCatalog.OwnerPosition) return Result.Invalid("position");
			if (position >= callerPosition) return Result.Fail(RestCodes.RoleRank, new { Role = name });
			if (catalog.Roles.Values.Any(r => r.Position == position && r.Name != keepsPositionOf)) return Result.Fail(RestCodes.RolePositionTaken, new { Position = position });
			return null;
		}

		// Machine and unknown permissions never go on a human role, and the caller needs every permission they hand out or take away
		private static Failure? CheckPermissions(string role, int callerPosition, IReadOnlySet<string> before, IReadOnlySet<string> wanted, IReadOnlySet<string> callerPermissions)
		{
			if (wanted.Any(p => !Permissions.IsRoleAssignable(p))) return Result.Invalid("permissions");

			foreach (string permission in wanted.Except(before).Concat(before.Except(wanted)).Order(StringComparer.Ordinal))
			{
				// A bot permission skips anticheat, so only an owner moves it and never onto the everyone role
				if (Permissions.Bot.Contains(permission))
				{
					if (callerPosition < RoleCatalog.OwnerPosition || (role == RoleCatalog.Everyone && wanted.Contains(permission)))
					{
						return Result.Fail(RestCodes.RolePermissionNotHeld, new { Permission = permission });
					}
				}
				else if (!callerPermissions.Contains(permission))
				{
					return Result.Fail(RestCodes.RolePermissionNotHeld, new { Permission = permission });
				}
			}
			return null;
		}

		public static Failure? CheckCreate(RoleCatalog catalog, int callerPosition, IReadOnlySet<string> callerPermissions, RoleChange wanted)
		{
			if (!RoleCatalog.IsValidName(wanted.Name)) return Result.Invalid("name");
			if (catalog.Roles.ContainsKey(wanted.Name)) return Result.Fail(RestCodes.RoleExists, new { Role = wanted.Name });

			Failure? failure = ValidateFields(wanted) ?? CheckPosition(catalog, callerPosition, wanted.Name, wanted.Position, null);
			return failure ?? CheckPermissions(wanted.Name, callerPosition, new HashSet<string>(StringComparer.Ordinal), wanted.Permissions, callerPermissions);
		}

		public static Failure? CheckUpdate(RoleCatalog catalog, int callerPosition, IReadOnlySet<string> callerPermissions, RoleDefinition existing, RoleChange wanted)
		{
			bool isOwnerRole = existing.Name == RoleCatalog.Owner;

			// everyone is the baseline of every player, so only an owner changes it
			int needed = isOwnerRole || existing.Name == RoleCatalog.Everyone ? RoleCatalog.OwnerPosition : existing.Position + 1;
			if (callerPosition < needed) return Result.Fail(RestCodes.RoleRank, new { Role = existing.Name });

			if (wanted.Name != existing.Name) return Result.Invalid("name");

			Failure? failure = ValidateFields(wanted);
			if (failure != null) return failure;

			if (RoleCatalog.HasFixedPosition(existing.Name))
			{
				if (wanted.Position != existing.Position) return Result.Invalid("position");
			}
			else if (wanted.Position != existing.Position)
			{
				failure = CheckPosition(catalog, callerPosition, existing.Name, wanted.Position, existing.Name);
				if (failure != null) return failure;
			}

			if (isOwnerRole)
			{
				string? dropped = RoleCatalog.OwnerProtected.Except(wanted.Permissions).Order(StringComparer.Ordinal).FirstOrDefault();
				if (dropped != null) return Result.Fail(RestCodes.RolePermissionProtected, new { Permission = dropped });

				// an owner may give the owner role back a permission it dropped, so rank decides here and not the permissions held
				callerPermissions = Permissions.Human;
			}

			return CheckPermissions(existing.Name, callerPosition, existing.Permissions, wanted.Permissions, callerPermissions);
		}

		public static Failure? CheckDelete(int callerPosition, RoleDefinition existing)
		{
			if (existing.Name == RoleCatalog.Owner) return Result.Fail(RestCodes.RoleLocked, new { Role = existing.Name });
			if (existing.BuiltIn) return Result.Fail(RestCodes.RoleBuiltIn, new { Role = existing.Name });
			if (existing.Position >= callerPosition) return Result.Fail(RestCodes.RoleRank, new { Role = existing.Name });
			return null;
		}

		// The new positions of the moved roles for a full order, top first and without everyone. Owner, admin and the roles at or
		// above the caller keep their place and their order, the others go in the gaps between them and strictly below the caller.
		// Only the roles that changed place get a new position.
		public static (Dictionary<string, int> Positions, Failure? Failure) PlanOrder(RoleCatalog catalog, int callerPosition, IReadOnlyList<string> order)
		{
			var positions = new Dictionary<string, int>(StringComparer.Ordinal);
			List<RoleDefinition> current = catalog.Roles.Values.Where(r => r.Name != RoleCatalog.Everyone).OrderByDescending(r => r.Position).ToList();
			if (order.Count != current.Count || order.Distinct(StringComparer.Ordinal).Count() != order.Count || order.Any(n => !catalog.IsKnown(n)))
			{
				return (positions, Result.Invalid("roles"));
			}

			bool Stays(RoleDefinition role) => RoleCatalog.HasFixedPosition(role.Name) || role.Position >= callerPosition;
			List<string> staying = current.Where(Stays).Select(r => r.Name).ToList();
			List<string> wanted = order.Where(n => Stays(catalog.Roles[n])).ToList();
			string? swapped = staying.Zip(wanted).Where(p => p.First != p.Second).Select(p => p.Second).FirstOrDefault();
			if (swapped != null)
			{
				return (positions, RoleCatalog.HasFixedPosition(swapped) ? Result.Fail(RestCodes.RoleBuiltIn, new { Role = swapped }) : Result.Fail(RestCodes.RoleRank, new { Role = swapped }));
			}

			var gap = new List<RoleDefinition>();
			int? upper = null;
			foreach (RoleDefinition role in order.Select(n => catalog.Roles[n]).Append(catalog.EveryoneRole))
			{
				if (!Stays(role))
				{
					gap.Add(role);
					continue;
				}

				if (gap.Count > 0)
				{
					// owner always stays, so a role before it would sit above every role
					if (upper is not int top) return (positions, Result.Fail(RestCodes.RoleRank, new { Role = gap[0].Name }));
					int bottom = role.Position;
					if (top - bottom <= gap.Count) return (positions, Result.Fail(RestCodes.RolePositionTaken, new { Position = bottom }));

					int[] placed = Place(gap.Select(r => r.Position).ToList(), top, bottom);
					for (int i = 0; i < gap.Count; i++)
					{
						int position = placed[i];
						if (position >= callerPosition) return (positions, Result.Fail(RestCodes.RoleRank, new { Role = gap[i].Name }));
						if (position != gap[i].Position) positions[gap[i].Name] = position;
					}
					gap.Clear();
				}
				upper = role.Position;
			}
			return (positions, null);
		}

		// Keeps the longest run of roles whose positions are already in order and spreads the others evenly between the kept ones, or
		// spreads the whole gap evenly when a stretch between kept roles has no room. The caller checks that the gap has room.
		private static int[] Place(IReadOnlyList<int> current, int top, int bottom)
		{
			int count = current.Count;
			int[] length = new int[count];
			int[] previous = new int[count];
			int best = -1;
			for (int i = 0; i < count; i++)
			{
				previous[i] = -1;
				if (current[i] >= top || current[i] <= bottom)
				{
					continue;
				}
				length[i] = 1;
				for (int j = 0; j < i; j++)
				{
					if (length[j] > 0 && current[j] > current[i] && length[j] + 1 > length[i])
					{
						length[i] = length[j] + 1;
						previous[i] = j;
					}
				}
				if (best < 0 || length[i] > length[best])
				{
					best = i;
				}
			}

			var kept = new bool[count];
			for (int i = best; i >= 0; i = previous[i])
			{
				kept[i] = true;
			}

			int[] placed = new int[count];
			int start = 0;
			int high = top;
			for (int i = 0; i <= count; i++)
			{
				if (i < count && !kept[i])
				{
					continue;
				}
				int low = i < count ? current[i] : bottom;
				int between = i - start;
				if (high - low <= between)
				{
					return Enumerable.Range(0, count).Select(s => top - (int)((long)(s + 1) * (top - bottom) / (count + 1))).ToArray();
				}
				for (int s = 0; s < between; s++)
				{
					placed[start + s] = high - (int)((long)(s + 1) * (high - low) / (between + 1));
				}
				if (i < count)
				{
					placed[i] = current[i];
					high = current[i];
				}
				start = i + 1;
			}
			return placed;
		}

		public static bool CanManage(int callerPosition, RoleDefinition role)
		{
			return role.Name == RoleCatalog.Everyone || role.Name == RoleCatalog.Owner ? callerPosition >= RoleCatalog.OwnerPosition : role.Position < callerPosition;
		}

		// The position that places a role directly above another one: halfway to the next role above it, never reaching the caller.
		// Everyone is a valid anchor: the role then becomes the lowest one. Null when the two have no room between them.
		public static int? PositionAbove(RoleCatalog catalog, string aboveRole, int callerPosition)
		{
			if (!catalog.Roles.TryGetValue(aboveRole, out RoleDefinition? below))
			{
				return null;
			}

			int lower = below.Position;
			int upper = Math.Min(callerPosition, catalog.Roles.Values.Where(r => r.Position > lower).Select(r => r.Position).DefaultIfEmpty(RoleCatalog.OwnerPosition).Min());
			int middle = lower + (upper - lower) / 2;
			return middle > lower && middle < upper ? middle : null;
		}
	}
}
