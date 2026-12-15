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
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenIddict.EntityFrameworkCore.Models;
using System.Text;

public class ApplicationSetting
{
	public string Key { get; set; } = String.Empty;
	public string Value { get; set; } = "null";
	public string UpdatedBy { get; set; } = String.Empty;
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

public class ApplicationSettingConfiguration : IEntityTypeConfiguration<ApplicationSetting>
{
	public void Configure(EntityTypeBuilder<ApplicationSetting> builder)
	{
		builder.ToTable("application_settings");

		builder.HasKey(e => e.Key);

		builder.Property(e => e.Key).HasColumnName("key").HasMaxLength(64);
		builder.Property(e => e.Value).HasColumnName("value");
		builder.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
	}
}

public static class OpenIddictModel
{
	public static void Configure(ModelBuilder modelBuilder)
	{
		modelBuilder.UseOpenIddict();

		// the daily prune finds old tokens by creation date; without it every batch read the whole table (Identity/SessionAccess.cs)
		modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken>().HasIndex(e => e.CreationDate);

		Rename(modelBuilder.Entity<OpenIddictEntityFrameworkCoreApplication>().Metadata, "oauth_applications");
		Rename(modelBuilder.Entity<OpenIddictEntityFrameworkCoreAuthorization>().Metadata, "oauth_authorizations");
		Rename(modelBuilder.Entity<OpenIddictEntityFrameworkCoreScope>().Metadata, "oauth_scopes");
		Rename(modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken>().Metadata, "oauth_tokens");

		// the subject is a user id, so 64 characters hold it; the limit dates from MySQL, where the default 400 pushed OpenIddict's composite indexes past the key limit
		modelBuilder.Entity<OpenIddictEntityFrameworkCoreAuthorization>().Property(e => e.Subject).HasMaxLength(64);
		modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken>().Property(e => e.Subject).HasMaxLength(64);
	}

	private static void Rename(IMutableEntityType entity, string table)
	{
		entity.SetTableName(table);

		foreach (IMutableProperty property in entity.GetProperties())
		{
			property.SetColumnName(SnakeCase(property.Name));
		}

		foreach (IMutableIndex index in entity.GetIndexes())
		{
			index.SetDatabaseName("ix_" + table + "_" + String.Join("_", index.Properties.Select(p => SnakeCase(p.Name))));
		}
	}

	private static string SnakeCase(string name)
	{
		var result = new StringBuilder(name.Length + 8);
		for (int i = 0; i < name.Length; i++)
		{
			if (Char.IsUpper(name[i]) && i > 0 && !Char.IsUpper(name[i - 1]))
			{
				result.Append('_');
			}

			result.Append(Char.ToLowerInvariant(name[i]));
		}

		return result.ToString();
	}
}
