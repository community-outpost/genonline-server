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

public static class RatingKinds
{
	public const string AllTime = "all_time";
	public const string Monthly = "monthly";
}

public class PlayerRating
{
	public Int64 UserID { get; set; }
	public string Game { get; set; } = ClientGames.ZeroHour;
	public string Kind { get; set; } = RatingKinds.AllTime;
	public int Rating { get; set; } = EloConfig.BaseRating;
	public int MatchesPlayed { get; set; }
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

// Lobby favourites; null means the player never chose one
public class PlayerPreference
{
	public const int MapMaxLength = 128;

	public Int64 UserID { get; set; }
	public int? Color { get; set; }
	public int? Side { get; set; }
	public string? Map { get; set; }
	public int? StartingMoney { get; set; }
	public bool? LimitSuperweapons { get; set; }
	// Hides the clan tag and the role badges from everyone who sees the player
	public bool Undercover { get; set; }
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerNetwork
{
	public Int64 UserID { get; set; }
	public string? RelayRegion { get; set; }
	public string? PortMapping { get; set; }
	public string? Ipv4 { get; set; }
	public string? Ipv6 { get; set; }
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerRatingConfiguration : IEntityTypeConfiguration<PlayerRating>
{
	public void Configure(EntityTypeBuilder<PlayerRating> builder)
	{
		builder.ToTable("player_ratings");

		builder.HasKey(e => new { e.UserID, e.Game, e.Kind });

		builder.Property(e => e.UserID).HasColumnName("user_id");
		// The default keeps the inserts of a release without games working while both run
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16).HasDefaultValue(ClientGames.ZeroHour);
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16);
		builder.Property(e => e.Rating).HasColumnName("rating");
		builder.Property(e => e.MatchesPlayed).HasColumnName("matches_played");
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

		builder.HasIndex(e => new { e.Game, e.Kind, e.Rating, e.UserID })
			.IsDescending(false, false, true, false)
			.HasDatabaseName("ix_player_ratings_leaderboard");
	}
}

public class PlayerPreferenceConfiguration : IEntityTypeConfiguration<PlayerPreference>
{
	public void Configure(EntityTypeBuilder<PlayerPreference> builder)
	{
		builder.ToTable("player_preferences");

		builder.HasKey(e => e.UserID);

		builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(e => e.Color).HasColumnName("color");
		builder.Property(e => e.Side).HasColumnName("side");
		builder.Property(e => e.Map).HasColumnName("map").HasMaxLength(PlayerPreference.MapMaxLength);
		builder.Property(e => e.StartingMoney).HasColumnName("starting_money");
		builder.Property(e => e.LimitSuperweapons).HasColumnName("limit_superweapons");
		builder.Property(e => e.Undercover).HasColumnName("undercover").HasDefaultValue(false);
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
	}
}

public class PlayerNetworkConfiguration : IEntityTypeConfiguration<PlayerNetwork>
{
	public void Configure(EntityTypeBuilder<PlayerNetwork> builder)
	{
		builder.ToTable("player_network");

		builder.HasKey(e => e.UserID);

		builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(e => e.RelayRegion).HasColumnName("relay_region").HasMaxLength(16);
		builder.Property(e => e.PortMapping).HasColumnName("port_mapping").HasMaxLength(16);
		builder.Property(e => e.Ipv4).HasColumnName("ipv4").HasMaxLength(15);
		builder.Property(e => e.Ipv6).HasColumnName("ipv6").HasMaxLength(45);
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
	}
}

namespace Database
{
	public readonly record struct PublicPlayer(long ID, string Name, int NameTag, DateTime CreatedAt);

	public readonly record struct RankedRating(long UserID, int Rating, int Matches);

	// Accounts other players may see: blocked and deactivated accounts are hidden, a play ban does not hide an account
	public static class PublicPlayers
	{
		public static IQueryable<User> Visible(AppDbContext db) => db.Users.AsNoTracking().Where(u => u.State == UserStates.Active);
	}
}
