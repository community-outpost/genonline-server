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
	// The reports players send from the feedback screen of the game, and how often staff kept those of a sender
	public sealed class FeedbackRepository
	{
		public async Task<long> Add(AppDbContext db, FeedbackReport report, CancellationToken cancellationToken = default)
		{
			report.CreatedAt = new DateTime(DateTime.UtcNow.Ticks - (DateTime.UtcNow.Ticks % 10), DateTimeKind.Utc);
			db.FeedbackReports.Add(report);
			try
			{
				await db.SaveChangesAsync(cancellationToken);
				return report.ID;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		private IQueryable<FeedbackReport> Where(AppDbContext db, global::Database.Feedback.Filter filter)
		{
			IQueryable<FeedbackReport> query = db.FeedbackReports.AsNoTracking();
			if (filter.Category != null)
			{
				query = query.Where(r => r.Category == filter.Category);
			}
			if (filter.Game != null)
			{
				query = query.Where(r => r.Game == filter.Game);
			}
			if (filter.Faction != null)
			{
				query = query.Where(r => r.Faction == filter.Faction);
			}
			if (filter.ClientVersion != null)
			{
				query = query.Where(r => r.ClientVersion == filter.ClientVersion);
			}
			if (filter.ReporterID is long reporter)
			{
				query = query.Where(r => r.ReporterID == reporter);
			}
			if (filter.MatchID is long match)
			{
				query = query.Where(r => r.MatchID == match);
			}
			query = filter.Status != null ? query.Where(r => r.Status == filter.Status) : query.Where(r => r.Status != FeedbackStatuses.Spam);
			if (filter.Search != null)
			{
				string search = filter.Search.ToLowerInvariant();
				query = query.Where(r => r.Description.ToLower().Contains(search) || (r.Map != null && r.Map.ToLower().Contains(search)));
			}
			return query;
		}

		// Newest first
		public Task<List<FeedbackReport>> List(AppDbContext db, global::Database.Feedback.Filter filter, int skip, int take, CancellationToken cancellationToken = default) =>
			Where(db, filter).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.ID).Skip(skip).Take(take).ToListAsync(cancellationToken);

		public Task<int> Count(AppDbContext db, global::Database.Feedback.Filter filter, CancellationToken cancellationToken = default) =>
			Where(db, filter).CountAsync(cancellationToken);

		public Task<FeedbackReport?> Get(AppDbContext db, long id, CancellationToken cancellationToken = default) =>
			db.FeedbackReports.AsNoTracking().FirstOrDefaultAsync(r => r.ID == id, cancellationToken);

		// Returns false when there is no such report, and open clears the reviewer and the time
		public async Task<bool> SetStatus(AppDbContext db, long id, string status, long reviewer, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			bool open = status == FeedbackStatuses.Open;
			long? reviewedBy = open ? null : reviewer;
			DateTime? reviewedAt = open ? null : new DateTime(utcNow.Ticks - (utcNow.Ticks % 10), DateTimeKind.Utc);
			int changed = await db.FeedbackReports.Where(r => r.ID == id)
				.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.ReviewedBy, reviewedBy).SetProperty(r => r.ReviewedAt, reviewedAt), cancellationToken);
			return changed > 0;
		}

		// The times of the newest reports of a sender inside the window, newest first and at most take of them
		public Task<List<DateTime>> RecentTimes(AppDbContext db, long reporterID, DateTime since, int take, CancellationToken cancellationToken = default) =>
			db.FeedbackReports.AsNoTracking().Where(r => r.ReporterID == reporterID && r.CreatedAt > since).OrderByDescending(r => r.CreatedAt).Take(take).Select(r => r.CreatedAt).ToListAsync(cancellationToken);

		// The client versions reports came from, newest first, for the version filter
		public Task<List<string>> ClientVersions(AppDbContext db, int take = 30, CancellationToken cancellationToken = default) =>
			db.FeedbackReports.AsNoTracking().Where(r => r.ClientVersion != "").GroupBy(r => r.ClientVersion)
				.Select(g => new { Version = g.Key, Last = g.Max(r => r.CreatedAt) }).OrderByDescending(v => v.Last).Take(take).Select(v => v.Version).ToListAsync(cancellationToken);

		public async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - global::Database.Feedback.Retention;
			return await db.FeedbackReports.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		// A report counts once staff kept it or marked it as spam, and a sender without one is missing from the result
		public async Task<Dictionary<long, global::Database.FeedbackSenderScore>> SenderScores(AppDbContext db, IReadOnlyCollection<long> reporterIDs, CancellationToken cancellationToken = default)
		{
			long[] ids = reporterIDs.Distinct().ToArray();
			if (ids.Length == 0)
			{
				return [];
			}

			var counts = await db.FeedbackReports.AsNoTracking()
				.Where(r => ids.Contains(r.ReporterID) && (r.Status == FeedbackStatuses.Kept || r.Status == FeedbackStatuses.Spam))
				.GroupBy(r => r.ReporterID)
				.Select(g => new { Reporter = g.Key, Kept = g.Count(r => r.Status == FeedbackStatuses.Kept), Decided = g.Count() })
				.ToListAsync(cancellationToken);
			return counts.ToDictionary(c => c.Reporter, c => new global::Database.FeedbackSenderScore(c.Kept, c.Decided));
		}

		public Task<int> DeleteOf(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.FeedbackReports.Where(e => e.ReporterID == userId).ExecuteDeleteAsync(cancellationToken);
	}
}
