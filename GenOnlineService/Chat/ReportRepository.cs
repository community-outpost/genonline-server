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

using Database;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The reports players file about messages and players; every method works on the caller's context
	public sealed class ReportRepository
	{
		// Reports whose evidence text matches the PostgreSQL regular expression
		public Task<List<PlayerReport>> ReportsWithEvidenceMatching(AppDbContext db, string pattern, int take, CancellationToken cancellationToken = default) =>
			db.PlayerReports.FromSql($"SELECT * FROM player_reports WHERE evidence::text ~ {pattern}").AsNoTracking().Take(take).ToListAsync(cancellationToken);

		// The id is 0 for a duplicate.
		public async Task<(ReportResult Result, long ReportID)> CreateReport(AppDbContext db, ChatMessage message, long reporterId, string? reason, CancellationToken cancellationToken = default)
		{
			if (reason != null && reason.Length > Chat.MaximumReasonLength)
			{
				throw new ArgumentOutOfRangeException(nameof(reason));
			}

			if (await db.PlayerReports.AnyAsync(r => r.MessageID == message.ID && r.ReporterID == reporterId, cancellationToken))
			{
				return (ReportResult.Duplicate, 0);
			}

			List<ChatMessage> context = await ChatRepository.ConversationOf(db, message).Where(m => m.ID < message.ID).OrderByDescending(m => m.ID).Take(Chat.SnapshotContextMessages).ToListAsync(cancellationToken);
			context.Reverse();

			PlayerReport report = new PlayerReport
			{
				ReporterID = reporterId,
				ReportedUserID = message.SenderID,
				MessageID = message.ID,
				Category = PlayerReportCategories.Chat,
				LobbyID = message.LobbyID,
				MatchID = message.MatchID,
				Reason = reason,
				Evidence = Chat.MessageEvidenceJson(message, context),
				Status = PlayerReportStatuses.Open,
				CreatedAt = Chat.TruncateToMicroseconds(DateTime.UtcNow)
			};
			return await AddReport(db, report, cancellationToken);
		}

		// The one-open-report-per-reporter-and-player rule stays with the caller.
		public async Task<long> CreatePlayerReport(AppDbContext db, long reporterId, long reportedUserId, string? reason, IReadOnlyList<ChatMessage> evidence, string category = PlayerReportCategories.Other, long? matchId = null, long? lobbyId = null, IReadOnlyList<ChatMessage>? matchLines = null, CancellationToken cancellationToken = default)
		{
			PlayerReport report = new PlayerReport
			{
				ReporterID = reporterId,
				ReportedUserID = reportedUserId,
				Category = category,
				MatchID = matchId,
				LobbyID = lobbyId,
				Reason = reason,
				Evidence = Chat.PlayerEvidenceJson(evidence, matchLines ?? []),
				Status = PlayerReportStatuses.Open,
				CreatedAt = Chat.TruncateToMicroseconds(DateTime.UtcNow)
			};
			return (await AddReport(db, report, cancellationToken)).ReportID;
		}

		private async Task<(ReportResult Result, long ReportID)> AddReport(AppDbContext db, PlayerReport report, CancellationToken cancellationToken)
		{
			db.PlayerReports.Add(report);
			try
			{
				await db.SaveChangesAsync(cancellationToken);
				return (ReportResult.Created, report.ID);
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				return (ReportResult.Duplicate, 0);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public async Task<bool> HasOpenPlayerReport(AppDbContext db, long reporterId, long reportedUserId, CancellationToken cancellationToken = default)
		{
			return await db.PlayerReports.AnyAsync(r => r.ReporterID == reporterId && r.ReportedUserID == reportedUserId && r.MessageID == null && r.Status == PlayerReportStatuses.Open, cancellationToken);
		}

		public async Task<List<PlayerReport>> GetReports(AppDbContext db, string? status, int limit, CancellationToken cancellationToken = default)
		{
			IQueryable<PlayerReport> query = db.PlayerReports.AsNoTracking();
			if (status != null)
			{
				query = query.Where(r => r.Status == status);
			}
			return await query.OrderBy(r => r.CreatedAt).ThenBy(r => r.ID).Take(limit).ToListAsync(cancellationToken);
		}

		public async Task<PlayerReport?> GetReport(AppDbContext db, long reportId, CancellationToken cancellationToken = default)
		{
			return await db.PlayerReports.AsNoTracking().FirstOrDefaultAsync(r => r.ID == reportId, cancellationToken);
		}

		// Returns false when the report was not open; the purge removes it 30 days later.
		public async Task<bool> ResolveReport(AppDbContext db, long reportId, string status, string? note, string actorKind, long? actorId, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			string? stored = String.IsNullOrEmpty(note) ? null : note;
			int updated = await db.PlayerReports
				.Where(r => r.ID == reportId && r.Status == PlayerReportStatuses.Open)
				.ExecuteUpdateAsync(s => s
					.SetProperty(r => r.Status, status)
					.SetProperty(r => r.ResolvedAt, now)
					.SetProperty(r => r.ResolvedByKind, actorKind)
					.SetProperty(r => r.ResolvedByID, actorId)
					.SetProperty(r => r.ResolutionNote, stored), cancellationToken);
			return updated > 0;
		}

		// Open message reports, by id after the given one, whose reported message was sent before the cutoff
		public async Task<List<(PlayerReport Report, ChatMessage Message)>> OpenReportsOfMessagesBefore(AppDbContext db, DateTime cutoff, long afterReportId, int take, CancellationToken cancellationToken = default)
		{
			var rows = await (
				from r in db.PlayerReports.AsNoTracking()
				join m in db.ChatMessages.AsNoTracking() on r.MessageID equals (long?)m.ID
				where r.Status == PlayerReportStatuses.Open && r.ID > afterReportId && m.CreatedAt < cutoff
				orderby r.ID
				select new { Report = r, Message = m })
				.Take(take)
				.ToListAsync(cancellationToken);
			return rows.Select(row => (row.Report, row.Message)).ToList();
		}

		public Task<int> SetEvidence(AppDbContext db, long reportId, string evidence, CancellationToken cancellationToken = default) =>
			db.PlayerReports.Where(r => r.ID == reportId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Evidence, evidence), cancellationToken);

		public Task<int> DeleteResolvedBefore(AppDbContext db, DateTime cutoff, CancellationToken cancellationToken = default) =>
			db.PlayerReports.Where(r => r.Status != PlayerReportStatuses.Open && r.ResolvedAt != null && r.ResolvedAt < cutoff).ExecuteDeleteAsync(cancellationToken);

		// Open reports keep their evidence until resolved, then the normal purge removes them
		public Task<int> DeleteResolvedOf(AppDbContext db, long reporterId, CancellationToken cancellationToken = default) =>
			db.PlayerReports.Where(r => r.ReporterID == reporterId && r.Status != PlayerReportStatuses.Open).ExecuteDeleteAsync(cancellationToken);
	}
}
