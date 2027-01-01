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
	// The service accounts of integrations, their members, permissions and tokens
	public sealed class IntegrationRepository
	{
		public Task<bool> IsMember(AppDbContext db, long userID) => db.ServiceAccountMembers.AsNoTracking().AnyAsync(m => m.UserID == userID);

		public Task<List<string>> PermissionsOf(AppDbContext db, long serviceAccountID) =>
			db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == serviceAccountID).Select(p => p.Permission).OrderBy(p => p).ToListAsync();

		public Task<string> NameOf(AppDbContext db, Int64 serviceAccountID) =>
			db.ServiceAccounts.AsNoTracking().Where(a => a.ID == serviceAccountID).Select(a => a.Name).FirstAsync();

		public Task<bool> NameTaken(AppDbContext db, string name) => db.ServiceAccounts.AnyAsync(a => a.Name == name);

		public void Add(AppDbContext db, ServiceAccount account) => db.ServiceAccounts.Add(account);

		public Task<List<ServiceAccount>> All(AppDbContext db) => db.ServiceAccounts.AsNoTracking().ToListAsync();

		public Task<List<ServiceAccountPermission>> AllPermissions(AppDbContext db) => db.ServiceAccountPermissions.AsNoTracking().ToListAsync();

		public Task<int> Count(AppDbContext db) => db.ServiceAccounts.CountAsync();

		public Task<List<ServiceAccount>> PageByName(AppDbContext db, int skip, int take) =>
			db.ServiceAccounts.AsNoTracking().OrderBy(a => a.Name).Skip(skip).Take(take).ToListAsync();

		public Task<ServiceAccount?> Get(AppDbContext db, Int64 serviceAccountID) => db.ServiceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == serviceAccountID);

		public Task<ServiceAccount?> GetTracked(AppDbContext db, Int64 serviceAccountID) => db.ServiceAccounts.AsTracking().FirstOrDefaultAsync(a => a.ID == serviceAccountID);

		public Task<List<ServiceAccountPermission>> PermissionsAmong(AppDbContext db, List<Int64> serviceAccountIDs) =>
			db.ServiceAccountPermissions.AsNoTracking().Where(p => serviceAccountIDs.Contains(p.ServiceAccountID)).ToListAsync();

		public Task<bool> HasPermission(AppDbContext db, Int64 serviceAccountID, string permission) =>
			db.ServiceAccountPermissions.AnyAsync(p => p.ServiceAccountID == serviceAccountID && p.Permission == permission);

		public Task<ServiceAccountPermission?> GetPermissionTracked(AppDbContext db, Int64 serviceAccountID, string permission) =>
			db.ServiceAccountPermissions.AsTracking().FirstOrDefaultAsync(p => p.ServiceAccountID == serviceAccountID && p.Permission == permission);

		public void AddPermission(AppDbContext db, ServiceAccountPermission permission) => db.ServiceAccountPermissions.Add(permission);

		public void RemovePermission(AppDbContext db, ServiceAccountPermission permission) => db.ServiceAccountPermissions.Remove(permission);

		public Task<bool> Exists(AppDbContext db, Int64 serviceAccountID) => db.ServiceAccounts.AsNoTracking().AnyAsync(a => a.ID == serviceAccountID);

		public void Remove(AppDbContext db, ServiceAccount account) => db.ServiceAccounts.Remove(account);

		public Task<List<ServiceAccountMember>> MembersOf(AppDbContext db, Int64 serviceAccountID) =>
			db.ServiceAccountMembers.AsNoTracking().Where(m => m.ServiceAccountID == serviceAccountID).OrderBy(m => m.AddedAt).ThenBy(m => m.UserID).ToListAsync();

		public Task<bool> IsMemberOf(AppDbContext db, Int64 serviceAccountID, long userID) =>
			db.ServiceAccountMembers.AsNoTracking().AnyAsync(m => m.ServiceAccountID == serviceAccountID && m.UserID == userID);

		// The integrations the user is linked to, by name
		public Task<List<ServiceAccount>> OfMember(AppDbContext db, long userID) =>
			db.ServiceAccounts.AsNoTracking().Where(a => db.ServiceAccountMembers.Any(m => m.ServiceAccountID == a.ID && m.UserID == userID)).OrderBy(a => a.Name).ToListAsync();

		public Task<int> MemberCount(AppDbContext db, Int64 serviceAccountID) => db.ServiceAccountMembers.CountAsync(m => m.ServiceAccountID == serviceAccountID);

		public void AddMember(AppDbContext db, ServiceAccountMember member) => db.ServiceAccountMembers.Add(member);

		public Task<ServiceAccountMember?> GetMemberTracked(AppDbContext db, Int64 serviceAccountID, long userID) =>
			db.ServiceAccountMembers.AsTracking().FirstOrDefaultAsync(m => m.ServiceAccountID == serviceAccountID && m.UserID == userID);

		public void RemoveMember(AppDbContext db, ServiceAccountMember member) => db.ServiceAccountMembers.Remove(member);

		// One page of the audit rows about the integration, its tokens and its clients, newest first, and how many there are
		public async Task<(List<AuditLogEntry> Rows, int Total)> AuditPage(AppDbContext db, long integrationID, int skip, int take)
		{
			List<long> tokens = await db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == integrationID).Select(t => t.ID).ToListAsync();
			List<long> clients = await db.Clients.AsNoTracking().Where(c => c.IntegrationID == integrationID).Select(c => c.ID).ToListAsync();

			IQueryable<AuditLogEntry> entries = db.AuditLog.AsNoTracking()
				.Where(e => e.TargetID != null && ((e.TargetKind == AuditTargetKinds.ServiceAccount && e.TargetID == integrationID)
					|| (e.TargetKind == AuditTargetKinds.Token && tokens.Contains(e.TargetID.Value))
					|| (e.TargetKind == AuditTargetKinds.Client && clients.Contains(e.TargetID.Value))));
			int total = await entries.CountAsync();
			List<AuditLogEntry> rows = await entries.OrderByDescending(e => e.ID).Skip(skip).Take(take).ToListAsync();
			return (rows, total);
		}

		// The latest switch-off and update audit rows of a client, newest first
		public Task<List<AuditLogEntry>> ClientChanges(AppDbContext db, long clientRowID, int take) =>
			db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.Client && e.TargetID == clientRowID && (e.Action == "client_disable" || e.Action == "client_update"))
				.OrderByDescending(e => e.ID)
				.Take(take)
				.ToListAsync();

		// Tokens of the service account that still work, newest first
		public Task<List<ApiToken>> LiveTokensOf(AppDbContext db, long serviceAccountID, DateTime now) =>
			db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == serviceAccountID && t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now)).OrderByDescending(t => t.ID).ToListAsync();
	}
}
