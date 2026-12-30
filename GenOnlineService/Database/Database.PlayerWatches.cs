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

// The feed shows what happened to the player since the watch began
public class PlayerWatch
{
	public Int64 UserID { get; set; }
	public Int64 AddedByID { get; set; }
	public string Reason { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerWatchConfiguration : IEntityTypeConfiguration<PlayerWatch>
{
	public void Configure(EntityTypeBuilder<PlayerWatch> builder)
	{
		builder.ToTable("player_watches");

		builder.HasKey(e => e.UserID);

		builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(e => e.AddedByID).HasColumnName("added_by_id");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

namespace Database
{
	public static class WatchFeedKinds
	{
		public const string Report = "report";
		public const string Sanction = "sanction";
		public const string SignIn = "sign_in";
	}

	// One event of a watched player. Report, Sanction or SignIn is set by Kind
	public sealed record WatchFeedRow(string Kind, long UserID, DateTime At, long ID, PlayerReport? Report = null, Sanction? Sanction = null, SessionEvent? SignIn = null);

	public static class PlayerWatches
	{
		public const int FeedMax = 100;
	}
}
