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

using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The decisions of each staff member over a period
	public sealed class ModeratorStatsService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, Names.LiveNames liveNames, ModeratorStatsRepository stats)
	{
		public async Task<ModeratorStatsResponse> GetAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<Database.ModeratorStats> rows = await stats.For(db, start, end, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, rows.Select(r => r.StaffID));
			return new ModeratorStatsResponse
			{
				From = start,
				To = end,
				Staff = rows.Select(r => new ModeratorStatsRow
				{
					Staff = cards.StaffOf(r.StaffID, names),
					CasesDecided = r.CasesDecided,
					CasesNoAction = r.CasesNoAction,
					Sanctions = r.SanctionsByType,
					Overturned = r.Overturned,
					EditedLater = r.EditedLater,
					EscalatedLater = r.EscalatedLater,
					ReportsDecided = r.ReportsDecided,
					MedianReportToDecisionS = r.MedianReportToDecisionSeconds is double seconds ? (long)Math.Round(seconds) : null
				}).ToArray()
			};
		}
	}
}
