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
	// The service accounts of integrations, their members, permissions and tokens
	public static class Integrations
	{
		public static Task<bool> IsMember(AppDbContext db, long userID) => db.ServiceAccountMembers.AsNoTracking().AnyAsync(m => m.UserID == userID);

		public static Task<List<string>> PermissionsOf(AppDbContext db, long serviceAccountID) =>
			db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == serviceAccountID).Select(p => p.Permission).OrderBy(p => p).ToListAsync();

		// Tokens of the service account that still work, newest first
		public static Task<List<ApiToken>> LiveTokensOf(AppDbContext db, long serviceAccountID, DateTime now) =>
			db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == serviceAccountID && t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now)).OrderByDescending(t => t.ID).ToListAsync();
	}
}
