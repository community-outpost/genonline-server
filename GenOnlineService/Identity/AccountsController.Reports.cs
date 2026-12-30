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


using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Text;

namespace GenOnlineService.Identity
{
	// The same outcome the game shows, and nothing about the sanction or the reported player
	public sealed partial class AccountsController
	{
		public const string ReportsPath = "/profile/reports";

		[HttpGet("~" + ReportsPath)]
		public async Task<IActionResult> ReportsPage()
		{
			(User? user, IActionResult? redirect) = await SocialUser(ReportsPath);
			if (user == null)
			{
				return redirect!;
			}

			List<Database.ReporterReport> reports;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				reports = await Database.ReportOutcomeQueries.Mine(db, user.ID);
			}

			var body = new StringBuilder();
			body.Append(PortalLook.Intro(T("Reports.Intro")));
			string content = reports.Count == 0
				? PortalLook.Empty("flag", T("Reports.EmptyTitle"), T("Reports.EmptyBody"))
				: String.Concat(reports.Select(r => PortalLook.Row(T("Reports.Category." + r.Category) + " · " + Day(r.CreatedAt),
					PortalLook.Badge(T("Reports.Outcome." + r.Outcome), muted: r.Outcome != ReportOutcomes.ActionTaken))));
			body.Append(PortalLook.Card(T("Reports.List.Title"), T("Reports.List.Description"), content));
			return await AccountDocument(200, user, T("Reports.Title"), ReportsPath, body.ToString());
		}
	}
}
