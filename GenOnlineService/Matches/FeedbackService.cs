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

using GenOnlineService.Api;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// Takes the feedback of players within the limits and lets staff read and review it
	public sealed class FeedbackService(IDbContextFactory<AppDbContext> dbFactory, Names.LiveNames liveNames, FeedbackRepository repository, FeedbackRateLimiter limiter)
	{
		public async Task<Result<FeedbackResponse>> SubmitAsync(Int64 me, FeedbackRequest request)
		{
			Result<FeedbackReport> report = FeedbackActions.Validate(request);
			if (!report.Ok)
			{
				return new Failure(report.Code!, report.Params!);
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			long dailyRetryAfterMs = await RetryAfterMsAsync(db, me, DateTime.UtcNow);
			if (dailyRetryAfterMs > 0)
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = dailyRetryAfterMs });
			}
			if (!limiter.TryConsume(me, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs });
			}

			FeedbackReport row = report.Data!;
			row.ReporterID = me;
			long id = await repository.Add(db, row);
			return Result.Success(new FeedbackResponse { FeedbackId = id });
		}

		private async Task<long> RetryAfterMsAsync(AppDbContext db, long reporterID, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			global::Database.FeedbackSenderScore score = (await repository.SenderScores(db, [reporterID], cancellationToken)).GetValueOrDefault(reporterID);
			int cap = FeedbackDailyCap.For(score);
			List<DateTime> recent = await repository.RecentTimes(db, reporterID, utcNow - FeedbackDailyCap.Window, cap, cancellationToken);
			return FeedbackDailyCap.RetryAfterMs(recent, cap, utcNow);
		}

		// Newest first
		public async Task<(int Total, StaffFeedbackReports Response)> ListAsync(global::Database.Feedback.Filter filter, OffsetPage page, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<FeedbackReport> rows = await repository.List(db, filter, page.Skip, page.PerPage, cancellationToken);
			int total = await repository.Count(db, filter, cancellationToken);
			return (total, new StaffFeedbackReports { Reports = await Describe(db, rows) });
		}

		// Null when there is no such report
		public async Task<StaffFeedbackReport?> GetAsync(long reportID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			FeedbackReport? report = await repository.Get(db, reportID, cancellationToken);
			return report == null ? null : (await Describe(db, [report]))[0];
		}

		// False when there is no such report
		public async Task<bool> SetStatusAsync(long me, long reportID, string status, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await repository.SetStatus(db, reportID, status, me, DateTime.UtcNow, cancellationToken);
		}

		public async Task<List<string>> ClientVersionsAsync(CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await repository.ClientVersions(db, cancellationToken: cancellationToken);
		}

		private async Task<StaffFeedbackReport[]> Describe(AppDbContext db, List<FeedbackReport> reports)
		{
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, reports.Select(r => r.ReporterID).Concat(reports.Select(r => r.ReviewedBy).OfType<long>()).Distinct());
			Dictionary<long, global::Database.FeedbackSenderScore> scores = await repository.SenderScores(db, reports.Select(r => r.ReporterID).ToArray());
			return reports.Select(r => new StaffFeedbackReport
			{
				Id = r.ID,
				Reporter = RealtimeMembers.StaffOf(r.ReporterID, names),
				Category = r.Category,
				Faction = r.Faction,
				Description = r.Description,
				ClientVersion = r.ClientVersion,
				Game = r.Game,
				ExeCrc = r.ExeCrc,
				IniCrc = r.IniCrc,
				MatchId = r.MatchID,
				Map = r.Map,
				Army = r.Army,
				Frame = r.Frame,
				CreatedAt = r.CreatedAt,
				Status = r.Status,
				ReviewedBy = r.ReviewedBy is long reviewer ? RealtimeMembers.StaffOf(reviewer, names) : null,
				ReviewedAt = r.ReviewedAt,
				SenderScore = FeedbackSenderScoreView.Of(scores.GetValueOrDefault(r.ReporterID))
			}).ToArray();
		}
	}

	public static class FeedbackWiring
	{
		public static IServiceCollection AddFeedback(this IServiceCollection services) => services
			.AddSingleton<FeedbackRepository>()
			.AddSingleton<FeedbackRateLimiter>()
			.AddSingleton<FeedbackService>();
	}
}
