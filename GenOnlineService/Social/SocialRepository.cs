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
	// Friendships, friend requests and blocks; every method works on the caller's context
	public sealed class SocialRepository
	{
		private static readonly ILogger s_log = AppLog.For(typeof(SocialRepository));

		// Requests to the player from accounts that still exist
		public Task<int> IncomingRequestCount(AppDbContext db, long userID) =>
			db.FriendRequests.AsNoTracking().CountAsync(r => r.ToUserId == userID && db.Users.Any(u => u.ID == r.FromUserId));

		// Requests to and from the player
		public Task<List<FriendRequest>> RequestsOf(AppDbContext db, long userID) =>
			db.FriendRequests.AsNoTracking().Where(r => r.ToUserId == userID || r.FromUserId == userID).ToListAsync();

		// When the player blocked each account they block
		public Task<Dictionary<long, DateTime>> BlockedAtOf(AppDbContext db, long userID) =>
			db.Blocks.AsNoTracking().Where(b => b.UserId == userID).ToDictionaryAsync(b => b.BlockedUserId, b => b.CreatedAt);

		// Plain queries, not static EF compiled queries: a compiled query is bound to the first model it runs against, which mattered
		// while the tests ran two providers in one process. EF caches the plan of a plain query per model

		public async Task<HashSet<long>> GetFriends(AppDbContext db, long userId)
		{
			HashSet<long> result = new();

			try
			{
				await foreach (var f in db.Friendships.Where(f => f.UserIdLow == userId || f.UserIdHigh == userId).AsAsyncEnumerable())
				{
					result.Add(f.UserIdLow == userId ? f.UserIdHigh : f.UserIdLow);
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetFriends failed");
			}

			return result;
		}

		// Friend ids with the time the friendship started
		public async Task<Dictionary<long, DateTime>> GetFriendsSince(AppDbContext db, long userId)
		{
			Dictionary<long, DateTime> result = new();

			try
			{
				await foreach (var f in db.Friendships.AsNoTracking().Where(f => f.UserIdLow == userId || f.UserIdHigh == userId).AsAsyncEnumerable())
				{
					result[f.UserIdLow == userId ? f.UserIdHigh : f.UserIdLow] = f.CreatedAt;
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetFriendsSince failed");
			}

			return result;
		}

		public async Task<int> CountFriends(AppDbContext db, long userId)
		{
			try
			{
				return await db.Friendships.AsNoTracking().CountAsync(f => f.UserIdLow == userId || f.UserIdHigh == userId);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "CountFriends failed");

				// Treat an unreadable count as full so the friends limit is never bypassed.
				return int.MaxValue;
			}
		}

		public async Task<HashSet<long>> GetBlocked(AppDbContext db, long sourceUserId)
		{
			HashSet<long> result = new();

			try
			{
				await foreach (var id in db.Blocks.Where(b => b.UserId == sourceUserId).Select(b => b.BlockedUserId).AsAsyncEnumerable())
					result.Add(id);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetBlocked failed");
			}

			return result;
		}

		public async Task<HashSet<long>> GetPendingFriendsRequests(AppDbContext db, long targetUserId)
		{
			HashSet<long> result = new();

			try
			{
				await foreach (var id in db.FriendRequests.Where(r => r.ToUserId == targetUserId).Select(r => r.FromUserId).AsAsyncEnumerable())
					result.Add(id);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetPendingFriendsRequests failed");
			}

			return result;
		}

		public async Task RemovePendingFriendRequest(AppDbContext db, long sourceUserId, long targetUserId)
		{
			try
			{
				await db.FriendRequests
					.Where(r =>
						(r.FromUserId == sourceUserId && r.ToUserId == targetUserId) ||
						(r.FromUserId == targetUserId && r.ToUserId == sourceUserId))
					.ExecuteDeleteAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RemovePendingFriendRequest failed");
			}
		}

		public async Task CreateFriendship(AppDbContext db, long userId1, long userId2)
		{
			try
			{
				long low = Math.Min(userId1, userId2);
				long high = Math.Max(userId1, userId2);

				// Duplicate calls are expected; the pair key makes one row
				if (await db.Friendships.AnyAsync(f => f.UserIdLow == low && f.UserIdHigh == high))
					return;

				db.Friendships.Add(new Friendship
				{
					UserIdLow = low,
					UserIdHigh = high,
					CreatedAt = DateTime.UtcNow
				});

				await db.SaveChangesAsync();
			}
			catch (Exception ex)
			{
				if (DbHelpers.IsUniqueViolation(ex))
					return;

				s_log.LogError(ex, "CreateFriendship failed");
			}
		}

		public async Task RemoveFriendship(AppDbContext db, long userId1, long userId2)
		{
			try
			{
				long low = Math.Min(userId1, userId2);
				long high = Math.Max(userId1, userId2);

				await db.Friendships
					.Where(f => f.UserIdLow == low && f.UserIdHigh == high)
					.ExecuteDeleteAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RemoveFriendship failed");
			}
		}

		public async Task AddBlock(AppDbContext db, long sourceUserId, long targetUserId)
		{
			try
			{
				db.Blocks.Add(new UserBlock
				{
					UserId = sourceUserId,
					BlockedUserId = targetUserId,
					CreatedAt = DateTime.UtcNow
				});

				await db.SaveChangesAsync();
			}
			catch (Exception ex)
			{
				// a repeated block request finds the row already there
				if (DbHelpers.IsUniqueViolation(ex))
					return;

				s_log.LogError(ex, "AddBlock failed");
			}
		}

		public async Task RemoveBlock(AppDbContext db, long sourceUserId, long targetUserId)
		{
			try
			{
				await db.Blocks
					.Where(b => b.UserId == sourceUserId && b.BlockedUserId == targetUserId)
					.ExecuteDeleteAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RemoveBlock failed");
			}
		}

		public async Task<HashSet<long>> GetOutgoingFriendRequests(AppDbContext db, long sourceUserId)
		{
			HashSet<long> result = new();

			try
			{
				List<long> ids = await db.FriendRequests.AsNoTracking().Where(r => r.FromUserId == sourceUserId).Select(r => r.ToUserId).ToListAsync();
				result.UnionWith(ids);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetOutgoingFriendRequests failed");
			}

			return result;
		}

		public async Task<bool> HasFriendRequest(AppDbContext db, long fromUserId, long toUserId)
		{
			return await db.FriendRequests.AsNoTracking().AnyAsync(r => r.FromUserId == fromUserId && r.ToUserId == toUserId);
		}

		public async Task RemoveFriendRequest(AppDbContext db, long fromUserId, long toUserId)
		{
			try
			{
				await db.FriendRequests
					.Where(r => r.FromUserId == fromUserId && r.ToUserId == toUserId)
					.ExecuteDeleteAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RemoveFriendRequest failed");
			}
		}

		public async Task<bool> IsBlocked(AppDbContext db, long userId, long blockedUserId)
		{
			return await db.Blocks.AsNoTracking().AnyAsync(b => b.UserId == userId && b.BlockedUserId == blockedUserId);
		}

		// Users the viewer blocked and users who blocked the viewer, read from the database so offline users count too
		public async Task<HashSet<long>> BlockedEitherWay(AppDbContext db, long userID)
		{
			List<long> ids = await db.Blocks.AsNoTracking()
				.Where(b => b.UserId == userID || b.BlockedUserId == userID)
				.Select(b => b.UserId == userID ? b.BlockedUserId : b.UserId)
				.ToListAsync();
			return ids.ToHashSet();
		}

		public Task<bool> IsBlockedEitherWay(AppDbContext db, long userId, long otherUserId) =>
			db.Blocks.AnyAsync(b => (b.UserId == userId && b.BlockedUserId == otherUserId) || (b.UserId == otherUserId && b.BlockedUserId == userId));

		public async Task<bool> AreFriends(AppDbContext db, long userId, long otherUserId)
		{
			long low = Math.Min(userId, otherUserId);
			long high = Math.Max(userId, otherUserId);
			return await db.Friendships.AsNoTracking().AnyAsync(f => f.UserIdLow == low && f.UserIdHigh == high);
		}

		public async Task AddPendingFriendRequest(AppDbContext db, long sourceUserId, long targetUserId)
		{
			try
			{
				db.FriendRequests.Add(new FriendRequest
				{
					FromUserId = sourceUserId,
					ToUserId = targetUserId,
					CreatedAt = DateTime.UtcNow
				});

				await db.SaveChangesAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "AddPendingFriendRequest failed");
			}
		}

		// The three sets a session or lobby host caches; throws when a read fails, so a cache is never replaced with a partial answer
		public async Task<UserSocialContainer> SetsOf(AppDbContext db, long userID) => new UserSocialContainer
		{
			Blocked = (await db.Blocks.AsNoTracking().Where(b => b.UserId == userID).Select(b => b.BlockedUserId).ToListAsync()).ToHashSet(),
			Friends = (await db.Friendships.AsNoTracking().Where(f => f.UserIdLow == userID || f.UserIdHigh == userID)
				.Select(f => f.UserIdLow == userID ? f.UserIdHigh : f.UserIdLow).ToListAsync()).ToHashSet(),
			PendingRequests = (await db.FriendRequests.AsNoTracking().Where(r => r.ToUserId == userID).Select(r => r.FromUserId).ToListAsync()).ToHashSet()
		};

		// Which of the users block the target
		public async Task<HashSet<long>> BlockersOf(AppDbContext db, long targetID, IReadOnlyCollection<long> userIDs) =>
			(await db.Blocks.AsNoTracking().Where(b => b.BlockedUserId == targetID && userIDs.Contains(b.UserId)).Select(b => b.UserId).ToListAsync()).ToHashSet();

		// Which of the users are friends of the user
		public async Task<HashSet<long>> FriendsAmong(AppDbContext db, long userID, IReadOnlyCollection<long> userIDs) =>
			(await db.Friendships.AsNoTracking()
				.Where(f => (f.UserIdLow == userID && userIDs.Contains(f.UserIdHigh)) || (f.UserIdHigh == userID && userIDs.Contains(f.UserIdLow)))
				.Select(f => f.UserIdLow == userID ? f.UserIdHigh : f.UserIdLow).ToListAsync()).ToHashSet();

		// Every block between two of the users
		public async Task<List<(long UserId, long BlockedUserId)>> BlocksAmong(AppDbContext db, IReadOnlyCollection<long> userIDs)
		{
			var rows = await db.Blocks.AsNoTracking().Where(b => userIDs.Contains(b.UserId) && userIDs.Contains(b.BlockedUserId))
				.Select(b => new { b.UserId, b.BlockedUserId }).ToListAsync();
			return rows.Select(row => (row.UserId, row.BlockedUserId)).ToList();
		}
	}
}
