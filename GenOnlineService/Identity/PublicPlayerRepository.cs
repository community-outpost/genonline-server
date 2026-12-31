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

namespace GenOnlineService.Identity
{
	// The accounts any caller may see
	public sealed class PublicPlayerRepository
	{
		public Task<Database.PublicPlayer?> Get(AppDbContext db, long userID)
		{
			return Database.PublicPlayers.Visible(db)
				.Where(u => u.ID == userID)
				.Select(u => (Database.PublicPlayer?)new Database.PublicPlayer(u.ID, u.Username, u.NameTag, u.CreatedAt))
				.FirstOrDefaultAsync();
		}

		public Task<Dictionary<long, Database.PublicPlayer>> GetBulk(AppDbContext db, IReadOnlyCollection<long> userIDs) =>
			Database.PublicPlayers.Visible(db)
				.Where(u => userIDs.Contains(u.ID))
				.Select(u => new Database.PublicPlayer(u.ID, u.Username, u.NameTag, u.CreatedAt))
				.ToDictionaryAsync(u => u.ID);

		// Case-insensitive prefix match on the normalized name; StartsWith becomes an escaped LIKE
		public async Task<(int Total, List<Database.PublicPlayer> Page)> Search(AppDbContext db, string prefix, int skip, int take)
		{
			string normalized = NameNormalizer.Normalize(prefix);
			IQueryable<User> matches = Database.PublicPlayers.Visible(db).Where(u => u.UsernameNormalized.StartsWith(normalized));
			int total = await matches.CountAsync();
			List<Database.PublicPlayer> page = await matches
				.OrderBy(u => u.UsernameNormalized)
				.ThenBy(u => u.ID)
				.Skip(skip)
				.Take(take)
				.Select(u => new Database.PublicPlayer(u.ID, u.Username, u.NameTag, u.CreatedAt))
				.ToListAsync();
			return (total, page);
		}

		// The one player holding Name#tag: the name as the prefix search normalises it, the tag as a number
		public async Task<(int Total, List<Database.PublicPlayer> Page)> ByNameAndTag(AppDbContext db, string name, int tag, int skip, int take)
		{
			string normalized = NameNormalizer.Normalize(name);
			IQueryable<User> matches = Database.PublicPlayers.Visible(db).Where(u => u.UsernameNormalized == normalized && u.NameTag == tag);
			int total = await matches.CountAsync();
			List<Database.PublicPlayer> page = await matches
				.OrderBy(u => u.ID)
				.Skip(skip)
				.Take(take)
				.Select(u => new Database.PublicPlayer(u.ID, u.Username, u.NameTag, u.CreatedAt))
				.ToListAsync();
			return (total, page);
		}
	}
}
