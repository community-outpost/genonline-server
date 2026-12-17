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

namespace GenOnlineService.Rest
{
	public sealed record PermissionEntry
	{
		public string Name { get; init; } = "";
		public string Area { get; init; } = "";
		public string Label { get; init; } = "";
		public string Description { get; init; } = "";

		public bool Held { get; init; }
	}

	public sealed record PermissionsResponse
	{
		public IReadOnlyList<PermissionEntry> Permissions { get; init; } = [];
	}

	public sealed record RoleResponse
	{
		public string Name { get; init; } = "";
		public string DisplayName { get; init; } = "";
		public string? Color { get; init; }

		// The name prefix the game shows in brackets before the player name
		public string? Tag { get; init; }
		public string? Description { get; init; }
		public int Position { get; init; }
		public bool BuiltIn { get; init; }

		// When true the position is the holders' staff rank, otherwise the role gives permissions only
		public bool Ranked { get; init; } = true;

		// Owner: never deleted, renamed or moved
		public bool Locked { get; init; }

		// Permissions the role always keeps, so a save that drops one is refused
		public IReadOnlyList<string> ProtectedPermissions { get; init; } = [];

		public bool Manageable { get; init; }
		public IReadOnlyList<string> Permissions { get; init; } = [];

		// People who hold it (every source), 0 for everyone, which every player has
		public int MemberCount { get; init; }
	}

	public sealed record RoleListResponse
	{
		public IReadOnlyList<RoleResponse> Roles { get; init; } = [];
	}

	// Create takes every field. Update takes the fields to change: Name cannot change, "" clears Color, Tag and Description, and Position
	// or Above (the role to sit directly above) moves a custom role.
	public sealed record RoleWriteRequest
	{
		public string? Name { get; init; }
		public string? DisplayName { get; init; }
		public string? Color { get; init; }
		public string? Tag { get; init; }
		public string? Description { get; init; }
		public int? Position { get; init; }
		public string? Above { get; init; }

		// Whether the position is its holders' staff rank: true unless set, kept on an update that leaves it out
		public bool? Ranked { get; init; }
		public IReadOnlyList<string?>? Permissions { get; init; }
	}

	public sealed record RoleMemberResponse
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";

		// local or upstream:<provider>
		public string Source { get; init; } = "";
		public DateTime GrantedAt { get; init; }
		public string? GrantedBy { get; init; }
	}

	public sealed record RoleMembersResponse
	{
		public int Total { get; init; }
		public IReadOnlyList<RoleMemberResponse> Members { get; init; } = [];
	}

	public static class PermissionCatalog
	{
		// The permissions a role may carry, in the registry's order (Permissions.Registry)
		public static readonly IReadOnlyList<(string Name, string Area, string Label, string Description)> Entries =
			Permissions.Registry.Where(p => Permissions.IsRoleAssignable(p.Name)).Select(p => (p.Name, p.Area, p.Label, p.Description)).ToList();

		public static IReadOnlyList<PermissionEntry> For(IReadOnlySet<string> held) =>
			Entries.Select(e => new PermissionEntry { Name = e.Name, Area = e.Area, Label = e.Label, Description = e.Description, Held = held.Contains(e.Name) }).ToList();
	}
}
