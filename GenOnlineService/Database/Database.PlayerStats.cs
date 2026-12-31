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

public class PlayerStat
{
	public long UserId { get; set; }
	public string Stats { get; set; } = "{}";
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerStatConfiguration : IEntityTypeConfiguration<PlayerStat>
{
	public void Configure(EntityTypeBuilder<PlayerStat> builder)
	{
		builder.ToTable("player_stats");

		builder.HasKey(x => x.UserId);

		builder.Property(x => x.UserId)
			.HasColumnName("user_id")
			.ValueGeneratedNever();

		builder.Property(x => x.Stats)
			.HasColumnName("stats")
			.IsRequired();

		builder.Property(x => x.UpdatedAt)
			.HasColumnName("updated_at");
	}
}
