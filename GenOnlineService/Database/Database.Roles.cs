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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public class StoredRole
{
	// The key, lowercase and fixed once created because user_roles refers to it by name
	public string Name { get; set; } = String.Empty;
	public string DisplayName { get; set; } = String.Empty;

	public string? Color { get; set; }
	public string? Tag { get; set; }
	public string? Description { get; set; }

	// A higher position outranks a lower one, and no two roles share one
	public int Position { get; set; }

	public bool BuiltIn { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;

	public string? UpdatedBy { get; set; }
}

public class StoredRolePermission
{
	public string Role { get; set; } = String.Empty;
	public string Permission { get; set; } = String.Empty;
}

public class StoredRoleConfiguration : IEntityTypeConfiguration<StoredRole>
{
	public void Configure(EntityTypeBuilder<StoredRole> builder)
	{
		builder.ToTable("roles");

		builder.HasKey(e => e.Name);
		builder.HasIndex(e => e.Position).IsUnique().HasDatabaseName("ux_roles_position");

		builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(RoleCatalog.NameMaxLength);
		builder.Property(e => e.DisplayName).HasColumnName("display_name").HasMaxLength(RoleCatalog.DisplayNameMaxLength);
		builder.Property(e => e.Color).HasColumnName("color").HasMaxLength(7);
		builder.Property(e => e.Tag).HasColumnName("tag").HasMaxLength(RoleCatalog.TagMaxLength);
		builder.Property(e => e.Description).HasColumnName("description").HasMaxLength(RoleCatalog.DescriptionMaxLength);
		builder.Property(e => e.Position).HasColumnName("position");
		builder.Property(e => e.BuiltIn).HasColumnName("built_in");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
		builder.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
	}
}

public class StoredRolePermissionConfiguration : IEntityTypeConfiguration<StoredRolePermission>
{
	public void Configure(EntityTypeBuilder<StoredRolePermission> builder)
	{
		builder.ToTable("role_permissions");

		builder.HasKey(e => new { e.Role, e.Permission });
		builder.HasOne<StoredRole>().WithMany().HasForeignKey(e => e.Role).OnDelete(DeleteBehavior.Cascade);

		builder.Property(e => e.Role).HasColumnName("role").HasMaxLength(RoleCatalog.NameMaxLength);
		builder.Property(e => e.Permission).HasColumnName("permission").HasMaxLength(64);
	}
}
