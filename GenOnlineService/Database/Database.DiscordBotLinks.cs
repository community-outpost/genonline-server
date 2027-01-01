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
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// The Discord account the bot treats as this GenOnline account, set by staff and read only by the bot's staff commands, never a
// sign-in identity
public class DiscordBotLink
{
	public Int64 UserID { get; set; }
	public Int64 DiscordUserID { get; set; }

	// An actor label such as "cli" or "user:42"
	public string? LinkedBy { get; set; }

	public DateTime LinkedAt { get; set; } = DateTime.UnixEpoch;
}

public class DiscordBotLinkConfiguration : IEntityTypeConfiguration<DiscordBotLink>
{
	public void Configure(EntityTypeBuilder<DiscordBotLink> builder)
	{
		builder.ToTable("discord_bot_links");

		builder.HasKey(e => e.UserID);
		builder.HasIndex(e => e.DiscordUserID).IsUnique().HasDatabaseName("ux_discord_bot_links_discord_user_id");

		builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(e => e.DiscordUserID).HasColumnName("discord_user_id");
		builder.Property(e => e.LinkedBy).HasColumnName("linked_by").HasMaxLength(64);
		builder.Property(e => e.LinkedAt).HasColumnName("linked_at");
	}
}

namespace Database
{
	public enum DiscordBotLinkOutcome
	{
		Linked,
		Unchanged,
		InUse
	}
}
