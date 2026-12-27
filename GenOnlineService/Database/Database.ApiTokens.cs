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

namespace Database
{
	// Personal access tokens of users and service accounts
	public static class Tokens
	{
		private static IQueryable<ApiToken> OwnedBy(AppDbContext db, bool bService, Int64 ownerID) =>
			bService ? db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == ownerID) : db.ApiTokens.AsNoTracking().Where(t => t.OwnerUserID == ownerID);

		public static Task<int> LiveCountOf(AppDbContext db, bool bService, Int64 ownerID, DateTime now) =>
			OwnedBy(db, bService, ownerID).CountAsync(t => t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now));

		// One page of the owner's tokens, newest first, and how many the owner has
		public static async Task<(int Total, List<ApiToken> Page)> PageOf(AppDbContext db, bool bService, Int64 ownerID, int skip, int take)
		{
			IQueryable<ApiToken> query = OwnedBy(db, bService, ownerID);
			return (await query.CountAsync(), await query.OrderByDescending(t => t.ID).Skip(skip).Take(take).ToListAsync());
		}

		public static Task<ApiToken?> Get(AppDbContext db, Int64 tokenID) => db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.ID == tokenID);

		public static Task<ApiToken?> GetTrackedOfUser(AppDbContext db, Int64 tokenID, Int64 userID) =>
			db.ApiTokens.AsTracking().FirstOrDefaultAsync(t => t.ID == tokenID && t.OwnerUserID == userID);

		public static Task<ApiToken?> GetTrackedOfService(AppDbContext db, Int64 tokenID, Int64 serviceAccountID) =>
			db.ApiTokens.AsTracking().FirstOrDefaultAsync(t => t.ID == tokenID && t.OwnerServiceID == serviceAccountID);

		public static void Add(AppDbContext db, ApiToken token) => db.ApiTokens.Add(token);

		public static Task<List<ApiToken>> TrackedOfService(AppDbContext db, Int64 serviceAccountID) =>
			db.ApiTokens.AsTracking().Where(t => t.OwnerServiceID == serviceAccountID).ToListAsync();

		public static void RemoveRange(AppDbContext db, List<ApiToken> tokens) => db.ApiTokens.RemoveRange(tokens);

		// Expiry, revocation and last use of every token the service accounts own
		public static async Task<List<(Int64 Owner, DateTime ExpiresAt, DateTime? RevokedAt, DateTime? LastUsedAt)>> UsageOfServices(AppDbContext db, List<Int64> serviceAccountIDs)
		{
			var rows = await db.ApiTokens.AsNoTracking()
				.Where(t => t.OwnerServiceID != null && serviceAccountIDs.Contains(t.OwnerServiceID.Value))
				.Select(t => new { Owner = t.OwnerServiceID!.Value, t.ExpiresAt, t.RevokedAt, t.LastUsedAt })
				.ToListAsync();
			return rows.Select(r => (r.Owner, r.ExpiresAt, r.RevokedAt, r.LastUsedAt)).ToList();
		}
	}
}
