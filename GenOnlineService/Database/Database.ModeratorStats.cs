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
using System.Text.Json;

namespace Database
{
	public sealed record ModeratorStats(long StaffID)
	{
		public int CasesDecided { get; set; }
		public int CasesNoAction { get; set; }
		public SortedDictionary<string, int> SanctionsByType { get; } = new(StringComparer.Ordinal);
		public int Overturned { get; set; }
		public int EditedLater { get; set; }
		public int EscalatedLater { get; set; }
		public int ReportsDecided { get; set; }
		public double? MedianReportToDecisionSeconds { get; set; }
	}

	// Counted on read from the cases, sanctions, appeals and audit log, and only for human staff
	public static class ModeratorStatsQueries
	{
		public static readonly TimeSpan MaximumPeriod = TimeSpan.FromDays(366);

		public static async Task<List<ModeratorStats>> For(AppDbContext db, DateTime from, DateTime to, CancellationToken cancellationToken = default)
		{
			Dictionary<long, ModeratorStats> stats = new();
			ModeratorStats Of(long staffID) => stats.TryGetValue(staffID, out ModeratorStats? row) ? row : stats[staffID] = new ModeratorStats(staffID);

			var cases = await db.ModerationCases.AsNoTracking()
				.Where(c => c.Status == ModerationCaseStatuses.Closed && c.ClosedByID != null && c.ClosedAt >= from && c.ClosedAt < to)
				.Select(c => new { c.ID, Staff = c.ClosedByID!.Value, c.Outcome }).ToListAsync(cancellationToken);
			foreach (var c in cases)
			{
				ModeratorStats row = Of(c.Staff);
				row.CasesDecided++;
				row.CasesNoAction += c.Outcome == ModerationCaseOutcomes.NoAction ? 1 : 0;
			}

			// a report outlives its decision by 30 days only, so the median covers what the purge kept
			long[] caseIDs = cases.Select(c => c.ID).ToArray();
			Dictionary<long, long> closedBy = cases.ToDictionary(c => c.ID, c => c.Staff);
			var reports = await db.PlayerReports.AsNoTracking()
				.Where(r => r.CaseID != null && caseIDs.Contains(r.CaseID.Value) && r.ResolvedAt != null)
				.Select(r => new { Case = r.CaseID!.Value, r.CreatedAt, ResolvedAt = r.ResolvedAt!.Value }).ToListAsync(cancellationToken);
			foreach (var g in reports.GroupBy(r => closedBy[r.Case]))
			{
				ModeratorStats row = Of(g.Key);
				row.ReportsDecided = g.Count();
				row.MedianReportToDecisionSeconds = Median(g.Select(r => (r.ResolvedAt - r.CreatedAt).TotalSeconds).ToList());
			}

			var sanctions = await db.Sanctions.AsNoTracking()
				.Where(s => s.Source == AuthoritySources.Local && s.CreatedByKind == AuditActorKinds.User && s.CreatedByID != null && s.CreatedAt >= from && s.CreatedAt < to)
				.Select(s => new { s.ID, s.UserID, Staff = s.CreatedByID!.Value, s.Type }).ToListAsync(cancellationToken);
			long[] sanctionIDs = sanctions.Select(s => s.ID).ToArray();
			long[] players = sanctions.Select(s => s.UserID).Distinct().ToArray();
			HashSet<long> overturned = (await db.Appeals.AsNoTracking()
				.Where(a => sanctionIDs.Contains(a.SanctionID) && (a.Status == AppealStatuses.Lifted || a.Status == AppealStatuses.Shortened))
				.Select(a => a.SanctionID).ToListAsync(cancellationToken)).ToHashSet();
			// an escalated mute is replaced by a ban, which a moderator does on purpose and which is never an overturn
			HashSet<long> escalated = (await db.Sanctions.AsNoTracking()
				.Where(s => s.ReplacesID != null && sanctionIDs.Contains(s.ReplacesID.Value))
				.Select(s => s.ReplacesID!.Value).ToListAsync(cancellationToken)).ToHashSet();
			// the edit names its sanction in the details only, and an edit by the one who gave it is a correction of their own
			var edits = await db.AuditLog.AsNoTracking()
				.Where(e => e.Action == ModerationActions.SanctionEdit && e.TargetKind == AuditTargetKinds.User && e.TargetID != null && players.Contains(e.TargetID.Value) && e.CreatedAt >= from && e.Details != null)
				.Select(e => new { e.ActorID, e.Details }).ToListAsync(cancellationToken);
			Dictionary<long, long> givenBy = sanctions.ToDictionary(s => s.ID, s => s.Staff);
			HashSet<long> edited = edits.Select(e => (e.ActorID, Sanction: SanctionOf(e.Details!)))
				.Where(e => e.Sanction is long id && givenBy.TryGetValue(id, out long staff) && e.ActorID != staff)
				.Select(e => e.Sanction!.Value).ToHashSet();

			foreach (var s in sanctions)
			{
				ModeratorStats row = Of(s.Staff);
				row.SanctionsByType[s.Type] = row.SanctionsByType.GetValueOrDefault(s.Type) + 1;
				row.Overturned += overturned.Contains(s.ID) ? 1 : 0;
				row.EscalatedLater += escalated.Contains(s.ID) ? 1 : 0;
				row.EditedLater += edited.Contains(s.ID) ? 1 : 0;
			}

			return stats.Values.OrderByDescending(r => r.CasesDecided + r.SanctionsByType.Values.Sum()).ThenBy(r => r.StaffID).ToList();
		}

		internal static double? Median(List<double> values)
		{
			if (values.Count == 0)
			{
				return null;
			}
			values.Sort();
			int middle = values.Count / 2;
			return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
		}

		private static long? SanctionOf(string details)
		{
			try
			{
				return JsonDocument.Parse(details).RootElement.TryGetProperty("sanction_id", out JsonElement id) && id.TryGetInt64(out long value) ? value : null;
			}
			catch (JsonException)
			{
				return null;
			}
		}
	}
}
