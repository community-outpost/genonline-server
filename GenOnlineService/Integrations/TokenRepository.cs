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

namespace GenOnlineService.Rest
{
	// Personal access tokens of users and service accounts
	public sealed class TokenRepository
	{
		private static IQueryable<ApiToken> OwnedBy(AppDbContext db, bool bService, Int64 ownerID) =>
			bService ? db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == ownerID) : db.ApiTokens.AsNoTracking().Where(t => t.OwnerUserID == ownerID);

		public Task<int> LiveCountOf(AppDbContext db, bool bService, Int64 ownerID, DateTime now) =>
			OwnedBy(db, bService, ownerID).CountAsync(t => t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now));

		// One page of the owner's tokens, newest first, and how many the owner has
		public async Task<(int Total, List<ApiToken> Page)> PageOf(AppDbContext db, bool bService, Int64 ownerID, int skip, int take)
		{
			IQueryable<ApiToken> query = OwnedBy(db, bService, ownerID);
			return (await query.CountAsync(), await query.OrderByDescending(t => t.ID).Skip(skip).Take(take).ToListAsync());
		}

		public Task<ApiToken?> Get(AppDbContext db, Int64 tokenID) => db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.ID == tokenID);

		public Task<ApiToken?> GetTrackedOfUser(AppDbContext db, Int64 tokenID, Int64 userID) =>
			db.ApiTokens.AsTracking().FirstOrDefaultAsync(t => t.ID == tokenID && t.OwnerUserID == userID);

		public Task<ApiToken?> GetTrackedOfService(AppDbContext db, Int64 tokenID, Int64 serviceAccountID) =>
			db.ApiTokens.AsTracking().FirstOrDefaultAsync(t => t.ID == tokenID && t.OwnerServiceID == serviceAccountID);

		public void Add(AppDbContext db, ApiToken token) => db.ApiTokens.Add(token);

		public Task<List<ApiToken>> TrackedOfService(AppDbContext db, Int64 serviceAccountID) =>
			db.ApiTokens.AsTracking().Where(t => t.OwnerServiceID == serviceAccountID).ToListAsync();

		public void RemoveRange(AppDbContext db, List<ApiToken> tokens) => db.ApiTokens.RemoveRange(tokens);

		public Task<List<ApiToken>> Live(AppDbContext db, DateTime now) =>
			db.ApiTokens.AsNoTracking().Where(t => t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now)).ToListAsync();

		// The users among these whose tokens work: active and not banned
		public async Task<HashSet<Int64>> ActiveOwnersAmong(AppDbContext db, List<Int64> userIDs, DateTime now)
		{
			HashSet<Int64> active = (await db.Users.AsNoTracking().Where(u => userIDs.Contains(u.ID) && u.State == UserStates.Active).Select(u => u.ID).ToListAsync()).ToHashSet();
			active.ExceptWith(await SanctionRepository.ActiveSanctions(db, SanctionTypes.Ban, now).Where(s => userIDs.Contains(s.UserID)).Select(s => s.UserID).ToListAsync());
			return active;
		}

		public Task SetLastUsed(AppDbContext db, Int64 tokenID, DateTime at, string ip) =>
			db.ApiTokens.Where(t => t.ID == tokenID).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, at).SetProperty(t => t.LastUsedIP, ip));

		// The rows of tokens that expired or were revoked before the cutoff, returns how many
		public Task<int> DeleteEndedBefore(AppDbContext db, DateTime cutoff) =>
			db.ApiTokens.Where(t => (t.RevokedAt != null && t.RevokedAt < cutoff) || t.ExpiresAt < cutoff).ExecuteDeleteAsync();

		// Expiry, revocation and last use of every token the service accounts own
		public async Task<List<(Int64 Owner, DateTime ExpiresAt, DateTime? RevokedAt, DateTime? LastUsedAt)>> UsageOfServices(AppDbContext db, List<Int64> serviceAccountIDs)
		{
			var rows = await db.ApiTokens.AsNoTracking()
				.Where(t => t.OwnerServiceID != null && serviceAccountIDs.Contains(t.OwnerServiceID.Value))
				.Select(t => new { Owner = t.OwnerServiceID!.Value, t.ExpiresAt, t.RevokedAt, t.LastUsedAt })
				.ToListAsync();
			return rows.Select(r => (r.Owner, r.ExpiresAt, r.RevokedAt, r.LastUsedAt)).ToList();
		}
	}
}
