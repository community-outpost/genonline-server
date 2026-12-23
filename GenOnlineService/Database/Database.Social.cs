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

// One row per pair, stored with the lower user id first
public class Friendship
{
	public long UserIdLow { get; set; }
	public long UserIdHigh { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class FriendRequest
{
	public long FromUserId { get; set; }
	public long ToUserId { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class UserBlock
{
	public long UserId { get; set; }
	public long BlockedUserId { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class FriendshipConfiguration : IEntityTypeConfiguration<Friendship>
{
	public void Configure(EntityTypeBuilder<Friendship> builder)
	{
		builder.ToTable("friendships");

		builder.HasKey(f => new { f.UserIdLow, f.UserIdHigh });
		builder.HasIndex(f => f.UserIdHigh).HasDatabaseName("ix_friendships_user_id_high");

		builder.Property(f => f.UserIdLow).HasColumnName("user_id_low");
		builder.Property(f => f.UserIdHigh).HasColumnName("user_id_high");
		builder.Property(f => f.CreatedAt).HasColumnName("created_at");
	}
}

public class FriendRequestConfiguration : IEntityTypeConfiguration<FriendRequest>
{
	public void Configure(EntityTypeBuilder<FriendRequest> builder)
	{
		builder.ToTable("friend_requests");

		builder.HasKey(f => new { f.FromUserId, f.ToUserId });
		builder.HasIndex(f => f.ToUserId).HasDatabaseName("ix_friend_requests_to_user_id");

		builder.Property(f => f.FromUserId).HasColumnName("from_user_id");
		builder.Property(f => f.ToUserId).HasColumnName("to_user_id");
		builder.Property(f => f.CreatedAt).HasColumnName("created_at");
	}
}

public class UserBlockConfiguration : IEntityTypeConfiguration<UserBlock>
{
	public void Configure(EntityTypeBuilder<UserBlock> builder)
	{
		builder.ToTable("blocks");

		builder.HasKey(f => new { f.UserId, f.BlockedUserId });
		// "who blocked me" lookups (chat, history, groups) filter on the second key column
		builder.HasIndex(f => new { f.BlockedUserId, f.UserId }).HasDatabaseName("ix_blocks_blocked_user_id");

		builder.Property(f => f.UserId).HasColumnName("user_id");
		builder.Property(f => f.BlockedUserId).HasColumnName("blocked_user_id");
		builder.Property(f => f.CreatedAt).HasColumnName("created_at");
	}
}

namespace Database
{
	public static class Social
	{
		// shortcut: the queries live on SocialRepository; these forward to one shared instance for the callers that do not
		// take it by constructor yet (clans, sessions, chat history, realtime blocks), deleted per caller, gone by phase 11
		private static readonly SocialRepository s_rows = new();

		public static Task<HashSet<long>> GetFriends(AppDbContext db, long userId) => s_rows.GetFriends(db, userId);

		public static Task<Dictionary<long, DateTime>> GetFriendsSince(AppDbContext db, long userId) => s_rows.GetFriendsSince(db, userId);

		public static Task<HashSet<long>> GetPendingFriendsRequests(AppDbContext db, long targetUserId) => s_rows.GetPendingFriendsRequests(db, targetUserId);

		public static Task<HashSet<long>> GetBlocked(AppDbContext db, long sourceUserId) => s_rows.GetBlocked(db, sourceUserId);

		public static Task<UserSocialContainer> SetsOf(AppDbContext db, long userID) => s_rows.SetsOf(db, userID);

		public static Task<HashSet<long>> BlockersOf(AppDbContext db, long targetID, IReadOnlyCollection<long> userIDs) => s_rows.BlockersOf(db, targetID, userIDs);

		public static Task<HashSet<long>> FriendsAmong(AppDbContext db, long userID, IReadOnlyCollection<long> userIDs) => s_rows.FriendsAmong(db, userID, userIDs);

		public static Task<List<(long UserId, long BlockedUserId)>> BlocksAmong(AppDbContext db, IReadOnlyCollection<long> userIDs) => s_rows.BlocksAmong(db, userIDs);
	}
}
