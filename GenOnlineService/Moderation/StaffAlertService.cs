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

using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// Finds the players new to the inbox since the last check
	public sealed class StaffAlertService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, StaffAlertRepository alerts, CaseRepository caseRows, DisplayNameRepository nameRows)
	{
		private static readonly string[] s_kinds = [CaseSignalKinds.Report, .. CaseSignalKinds.AntiCheat, CaseSignalKinds.RuleMatch];

		// Null when nothing is new, when the watermark was set or reset, or when another copy moved it first
		public async Task<StaffAlert?> CheckAsync(DateTime now, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (await alerts.MoveWatermarkAsync(db, now, cancellationToken) is not DateTime since)
			{
				return null;
			}

			List<Database.CaseQueueEntry> fresh = (await caseRows.Queue(db, s_kinds, cancellationToken)).Values
				.Where(e => e.FirstAt is DateTime first && first > since && first <= now)
				.OrderByDescending(e => e.FirstAt).ToList();
			if (fresh.Count == 0)
			{
				return null;
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, fresh.Take(StaffAlerts.Named).Select(e => e.UserID).ToHashSet());
			return new StaffAlert(fresh.Count, fresh.Take(StaffAlerts.Named).Select(e => cards.Of(e.UserID, names)).Select(m => m.Tag == null ? m.Name : m.Name + "#" + m.Tag).ToArray());
		}
	}
}
