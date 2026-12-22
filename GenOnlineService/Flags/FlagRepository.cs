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

namespace GenOnlineService.Flags
{
	// The flag column's rows and revisions; every method works in the caller's unit of work and holds no rules
	public sealed class FlagRepository
	{
		public Task<List<FlagRow>> Rows(AppDbContext db) => db.Flags.AsNoTracking().ToListAsync();

		public Task<List<FlagRow>> RowsByKey(AppDbContext db) => db.Flags.AsNoTracking().OrderBy(f => f.Key).ToListAsync();

		// every stored flag, tracked so the caller can change them in its transaction
		public Task<List<FlagRow>> TrackedRows(AppDbContext db) => db.Flags.AsTracking().ToListAsync();

		public Task<FlagRow?> Get(AppDbContext db, string key) => db.Flags.AsNoTracking().FirstOrDefaultAsync(f => f.Key == key);

		public Task<FlagRow?> GetTracked(AppDbContext db, string key) => db.Flags.AsTracking().FirstOrDefaultAsync(f => f.Key == key);

		public void Add(AppDbContext db, FlagRow row) => db.Flags.Add(row);

		public Task<FlagRevision?> Current(AppDbContext db) => db.FlagRevisions.AsNoTracking().OrderByDescending(r => r.Number).FirstOrDefaultAsync();

		public Task<FlagRevision?> GetRevision(AppDbContext db, int number) => db.FlagRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Number == number);

		// 0 before the first publish
		public async Task<int> LatestRevisionNumber(AppDbContext db) => await db.FlagRevisions.AsNoTracking().Select(r => (int?)r.Number).MaxAsync() ?? 0;

		public Task<string> RevisionDocument(AppDbContext db, int number) => db.FlagRevisions.AsNoTracking().Where(r => r.Number == number).Select(r => r.Document).SingleAsync();

		public async Task<bool> IsSeeded(AppDbContext db) => await db.Flags.AnyAsync() || await db.FlagRevisions.AnyAsync();

		public async Task<(List<FlagRevision> Page, int Total)> RevisionPage(AppDbContext db, int skip, int take)
		{
			int total = await db.FlagRevisions.CountAsync();
			List<FlagRevision> page = await db.FlagRevisions.AsNoTracking().OrderByDescending(r => r.Number).Skip(skip).Take(take)
				.Select(r => new FlagRevision { Number = r.Number, CreatedAt = r.CreatedAt, CreatedBy = r.CreatedBy, Comment = r.Comment, RollbackOf = r.RollbackOf })
				.ToListAsync();
			return (page, total);
		}

		public void AddRevision(AppDbContext db, FlagRevision revision) => db.FlagRevisions.Add(revision);
	}
}
