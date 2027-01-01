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

namespace GenOnlineService.Settings
{
	// The application settings rows, read and written by key
	public sealed class ApplicationSettingRepository
	{
		public Task<string?> GetAsync(AppDbContext db, string key) =>
			db.ApplicationSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync();

		// The row lock makes another write of the setting wait until the caller's transaction ends
		public async Task<string?> GetForUpdateAsync(AppDbContext db, string key) =>
			(await db.ApplicationSettings.FromSqlRaw("SELECT * FROM application_settings WHERE key = {0} FOR UPDATE", key).AsNoTracking().ToListAsync()).FirstOrDefault()?.Value;

		public Task<List<string>> KeysAsync(AppDbContext db, string prefix) =>
			db.ApplicationSettings.AsNoTracking().Where(s => s.Key.StartsWith(prefix)).Select(s => s.Key).ToListAsync();

		public Task<int> CountAsync(AppDbContext db, string prefix) => db.ApplicationSettings.CountAsync(s => s.Key.StartsWith(prefix));

		// False when another copy added the row at the same moment
		public async Task<bool> TryAddAsync(AppDbContext db, string key, string jsonValue, string updatedBy)
		{
			db.ApplicationSettings.Add(new ApplicationSetting { Key = key, Value = jsonValue, UpdatedBy = updatedBy, UpdatedAt = DateTime.UtcNow });
			try
			{
				await db.SaveChangesAsync();
				return true;
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				db.ChangeTracker.Clear();
				return false;
			}
		}

		public async Task SetAsync(AppDbContext db, string key, string jsonValue, string updatedBy)
		{
			ApplicationSetting? row = await db.ApplicationSettings.AsTracking().FirstOrDefaultAsync(s => s.Key == key);
			if (row == null)
			{
				db.ApplicationSettings.Add(new ApplicationSetting { Key = key, Value = jsonValue, UpdatedBy = updatedBy, UpdatedAt = DateTime.UtcNow });
			}
			else
			{
				row.Value = jsonValue;
				row.UpdatedBy = updatedBy;
				row.UpdatedAt = DateTime.UtcNow;
			}

			await db.SaveChangesAsync();
		}

		public async Task<bool> DeleteAsync(AppDbContext db, string key)
		{
			ApplicationSetting? row = await db.ApplicationSettings.AsTracking().FirstOrDefaultAsync(s => s.Key == key);
			if (row == null)
			{
				return false;
			}

			db.ApplicationSettings.Remove(row);
			await db.SaveChangesAsync();
			return true;
		}
	}
}
