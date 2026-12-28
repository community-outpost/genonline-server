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
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService
{
	// Up to when the staff alerts have looked at the inbox
	public sealed class StaffAlertRepository
	{
		// The time of the last check, or null when the watermark was set or reset, or when another copy moved it first
		public async Task<DateTime?> MoveWatermarkAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken = default)
		{
			// the value column holds JSON
			string stamp = JsonSerializer.Serialize(now.ToString("O", CultureInfo.InvariantCulture));
			ApplicationSetting? mark = await db.ApplicationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == StaffAlerts.WatermarkKey, cancellationToken);
			if (mark == null)
			{
				db.ApplicationSettings.Add(new ApplicationSetting { Key = StaffAlerts.WatermarkKey, Value = stamp, UpdatedBy = "staff_alerts", UpdatedAt = now });
				try
				{
					await db.SaveChangesAsync(cancellationToken);
				}
				catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
				{
				}
				db.ChangeTracker.Clear();
				return null;
			}

			int moved = await db.ApplicationSettings.Where(s => s.Key == StaffAlerts.WatermarkKey && s.Value == mark.Value)
				.ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, stamp).SetProperty(s => s.UpdatedAt, now), cancellationToken);
			if (moved == 0 || !DateTime.TryParse(JsonSerializer.Deserialize<string>(mark.Value), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime since) || now - since > StaffAlerts.Stale)
			{
				return null;
			}
			return since;
		}
	}
}
