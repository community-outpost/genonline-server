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
	// The rows of the offence list, and the sanctions a player got for one
	public sealed class OffenceRepository
	{
		public Task<Dictionary<Int64, string>> TitlesByID(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.SanctionOffences.AsNoTracking().ToDictionaryAsync(o => o.ID, o => o.Title, cancellationToken);

		public Task<List<SanctionOffence>> ListAsync(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.SanctionOffences.AsNoTracking().OrderBy(o => o.Position).ThenBy(o => o.ID).ToListAsync(cancellationToken);

		public Task<SanctionOffence?> GetEnabled(AppDbContext db, Int64 offenceID) => db.SanctionOffences.AsNoTracking().FirstOrDefaultAsync(o => o.ID == offenceID && o.Enabled);

		public Task<SanctionOffence?> GetTracked(AppDbContext db, Int64 offenceID) => db.SanctionOffences.AsTracking().FirstOrDefaultAsync(o => o.ID == offenceID);

		public Task<List<SanctionOffence>> AllTracked(AppDbContext db) => db.SanctionOffences.AsTracking().ToListAsync();

		public Task<int?> LastPosition(AppDbContext db) => db.SanctionOffences.MaxAsync(o => (int?)o.Position);

		public Task<bool> IsUsed(AppDbContext db, Int64 offenceID) => db.Sanctions.AnyAsync(s => s.OffenceID == offenceID);

		public async Task<OffenceSuggestion> SuggestAsync(AppDbContext db, SanctionOffence offence, Int64 userID, DateTime now, CancellationToken cancellationToken = default)
		{
			DateTime since = now.AddDays(-offence.LookbackDays);
			var rows = await db.Sanctions.AsNoTracking()
				.Where(s => s.UserID == userID && s.OffenceID == offence.ID && s.CreatedAt >= since)
				.Select(s => new { Sanction = s, Appeal = db.Appeals.Where(a => a.SanctionID == s.ID).Select(a => a.Status).FirstOrDefault() })
				.ToListAsync(cancellationToken);
			return Database.Offences.Suggest(Database.Offences.LadderOf(offence).Count, offence.LookbackDays, offence.ID, rows.Select(r => (r.Sanction, (string?)r.Appeal)), now);
		}
	}
}
