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
	// What became of the reports of a player: the outcome the reporter may read and the score reviewers see
	public sealed class ReporterRepository
	{
		// The sanctions an appeal lifted, apart from a mute an escalation replaced with a ban, which was upheld even when an appeal against it is decided as lifted afterwards
		public async Task<HashSet<long>> LiftedOnAppeal(AppDbContext db, IReadOnlyCollection<long> sanctionIDs, CancellationToken cancellationToken = default) =>
			(await db.Appeals.AsNoTracking().Where(a => sanctionIDs.Contains(a.SanctionID) && a.Status == AppealStatuses.Lifted
					&& !db.Sanctions.Any(s => s.ID == a.SanctionID && s.LiftReason == Database.SanctionRules.EscalatedLiftReason))
				.Select(a => a.SanctionID).ToListAsync(cancellationToken)).ToHashSet();

		public async Task<Dictionary<long, Database.ReporterScore>> For(AppDbContext db, IReadOnlyCollection<long> reporterIDs, CancellationToken cancellationToken = default)
		{
			long[] ids = reporterIDs.Distinct().ToArray();
			if (ids.Length == 0)
			{
				return [];
			}

			var reports = await db.PlayerReports.AsNoTracking().Where(r => ids.Contains(r.ReporterID) && r.Status != PlayerReportStatuses.Open)
				.Select(r => new { Reporter = r.ReporterID, Reported = r.ReportedUserID, Match = r.MatchID ?? 0, r.CaseID, At = r.CreatedAt, Actioned = r.Status == PlayerReportStatuses.Actioned })
				.ToListAsync(cancellationToken);
			var witnesses = await (from w in db.AnticheatEacWitnesses.AsNoTracking()
								   join f in db.AnticheatEacFindings.AsNoTracking() on w.FindingId equals f.ReportId
								   where ids.Contains(w.ReporterId) && f.CaseID != null && f.UserId != w.ReporterId
								   select new { Reporter = w.ReporterId, Reported = f.UserId, Match = f.MatchId, f.CaseID, At = f.CreatedAt }).ToListAsync(cancellationToken);

			long[] caseIDs = reports.Select(r => r.CaseID).Concat(witnesses.Select(w => w.CaseID)).OfType<long>().Distinct().ToArray();
			Dictionary<long, ModerationCase> cases = (await db.ModerationCases.AsNoTracking().Where(c => caseIDs.Contains(c.ID)).ToListAsync(cancellationToken)).ToDictionary(c => c.ID);
			long[] reportedIDs = reports.Select(r => r.Reported).Concat(witnesses.Select(w => w.Reported)).Distinct().ToArray();
			// the sanctions the reported players got, so a sanction given elsewhere upholds a report the case closed without one
			DateTime earliest = reports.Select(r => r.At).Concat(witnesses.Select(w => w.At)).DefaultIfEmpty(DateTime.MaxValue).Min();
			var given = (await db.Sanctions.AsNoTracking().Where(s => reportedIDs.Contains(s.UserID) && s.CreatedAt >= earliest).ToListAsync(cancellationToken))
				.Where(Database.ReporterScores.Standing).ToLookup(s => s.UserID, s => new { s.ID, s.CreatedAt });
			long[] sanctionIDs = cases.Values.Select(c => c.SanctionID).OfType<long>().Concat(given.SelectMany(g => g).Select(s => s.ID)).Distinct().ToArray();
			HashSet<long> won = await LiftedOnAppeal(db, sanctionIDs, cancellationToken);

			bool Upheld(long caseID, long reported, DateTime at) => cases.TryGetValue(caseID, out ModerationCase? c)
				&& (c.Outcome == ModerationCaseOutcomes.Sanctioned && c.SanctionID is long sanction && !won.Contains(sanction)
					|| c.ClosedAt is DateTime closed && given[reported].Any(s => s.CreatedAt >= at && s.CreatedAt <= closed && !won.Contains(s.ID)));

			// a case closed as handled elsewhere counts only when it is upheld
			bool Neutral(long? caseID, long reported, DateTime at) => caseID is long id && cases.TryGetValue(id, out ModerationCase? c) && c.Outcome == ModerationCaseOutcomes.HandledElsewhere && !Upheld(id, reported, at);

			// one decision per reporter, player, match and case, and a report without a match never merges
			Dictionary<(long, long, long, long), (long Reporter, bool Upheld)> decisions = [];
			long unmatched = 0;
			void Add(long reporter, long reported, long match, long? caseID, bool upheld)
			{
				var key = (reporter, reported, match > 0 ? match : --unmatched, caseID ?? 0);
				decisions[key] = (reporter, upheld || (decisions.TryGetValue(key, out var seen) && seen.Upheld));
			}
			foreach (var r in reports)
			{
				if (!Neutral(r.CaseID, r.Reported, r.At))
				{
					Add(r.Reporter, r.Reported, r.Match, r.CaseID, r.CaseID is long caseID && cases.ContainsKey(caseID) ? Upheld(caseID, r.Reported, r.At) : r.Actioned);
				}
			}
			foreach (var w in witnesses)
			{
				if (!Neutral(w.CaseID, w.Reported, w.At))
				{
					Add(w.Reporter, w.Reported, w.Match, w.CaseID, Upheld(w.CaseID!.Value, w.Reported, w.At));
				}
			}

			return decisions.Values.GroupBy(d => d.Reporter).ToDictionary(g => g.Key, g => new Database.ReporterScore(g.Count(d => d.Upheld), g.Count()));
		}

		// The outcome stays as decided, so a later appeal, edit or escalation tells the reporter nothing about the sanction
		private static IQueryable<Database.ReporterReport> Project(IQueryable<PlayerReport> reports) =>
			reports.Select(r => new Database.ReporterReport(r.ID, r.ReporterID, r.Category, r.CreatedAt,
				r.Status == PlayerReportStatuses.Actioned ? ReportOutcomes.ActionTaken : r.Status == PlayerReportStatuses.Dismissed ? ReportOutcomes.NoAction : ReportOutcomes.Open,
				r.Status == PlayerReportStatuses.Open ? null : r.ResolvedAt));

		public Task<List<Database.ReporterReport>> Mine(AppDbContext db, long reporterID, int limit = Database.ReportOutcomeQueries.ListLimit, CancellationToken cancellationToken = default) =>
			Project(db.PlayerReports.AsNoTracking().Where(r => r.ReporterID == reporterID)
				.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.ID).Take(limit)).ToListAsync(cancellationToken);

		public Task<List<Database.ReporterReport>> DecidedBy(AppDbContext db, long caseID, CancellationToken cancellationToken = default) =>
			Project(db.PlayerReports.AsNoTracking().Where(r => r.CaseID == caseID && r.Status != PlayerReportStatuses.Open).OrderBy(r => r.ID)).ToListAsync(cancellationToken);
	}
}
