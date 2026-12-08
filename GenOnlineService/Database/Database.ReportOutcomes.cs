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

public static class ReportOutcomes
{
	public const string Open = "open";
	public const string ActionTaken = "action_taken";
	public const string NoAction = "no_action";
}

namespace Database
{
	// What a reporter may learn about their own report: never the sanction, the note, the staff member or the reported player
	public sealed record ReporterReport(long ID, long ReporterID, string Category, DateTime CreatedAt, string Outcome, DateTime? DecidedAt);

	public static class ReportOutcomeQueries
	{
		public const int ListLimit = 100;

		// The outcome stays as decided, so a later appeal, edit or escalation tells the reporter nothing about the sanction
		private static IQueryable<ReporterReport> Project(IQueryable<PlayerReport> reports) =>
			reports.Select(r => new ReporterReport(r.ID, r.ReporterID, r.Category, r.CreatedAt,
				r.Status == PlayerReportStatuses.Actioned ? ReportOutcomes.ActionTaken : r.Status == PlayerReportStatuses.Dismissed ? ReportOutcomes.NoAction : ReportOutcomes.Open,
				r.Status == PlayerReportStatuses.Open ? null : r.ResolvedAt));

		public static Task<List<ReporterReport>> Mine(AppDbContext db, long reporterID, int limit = ListLimit, CancellationToken cancellationToken = default) =>
			Project(db.PlayerReports.AsNoTracking().Where(r => r.ReporterID == reporterID)
				.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.ID).Take(limit)).ToListAsync(cancellationToken);

		public static Task<List<ReporterReport>> DecidedBy(AppDbContext db, long caseID, CancellationToken cancellationToken = default) =>
			Project(db.PlayerReports.AsNoTracking().Where(r => r.CaseID == caseID && r.Status != PlayerReportStatuses.Open).OrderBy(r => r.ID)).ToListAsync(cancellationToken);
	}
}
