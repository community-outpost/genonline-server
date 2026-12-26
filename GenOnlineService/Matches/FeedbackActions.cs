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

using System.Collections.Concurrent;
using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;

namespace GenOnlineService
{
	public static class FeedbackActions
	{
		// Optional text the client fills in is cut to its column, a field the client must send is checked
		internal static Result<FeedbackReport> Validate(FeedbackRequest request)
		{
			if (request.Category is not string category || !FeedbackCategories.All.Contains(category))
			{
				return Result.Invalid("category");
			}
			string faction = request.Faction ?? FeedbackFactions.None;
			if (!FeedbackFactions.All.Contains(faction))
			{
				return Result.Invalid("faction");
			}
			// PostgreSQL refuses a NUL in text, so control characters go; line breaks and tabs stay in the description
			string description = WithoutControl(request.Description ?? String.Empty, keepLayout: true).Trim();
			if (description.Length == 0 || description.Length > global::Database.Feedback.MaximumDescriptionLength)
			{
				return Result.Invalid("description");
			}
			if (request.Game is not string game || !ClientGames.Rated.Contains(game))
			{
				return Result.Invalid("game");
			}
			if (request.ExeCrc is not long exeCrc || exeCrc < 0 || exeCrc > UInt32.MaxValue)
			{
				return Result.Invalid("exe_crc");
			}
			if (request.IniCrc is not long iniCrc || iniCrc < 0 || iniCrc > UInt32.MaxValue)
			{
				return Result.Invalid("ini_crc");
			}
			if (request.MatchId is long match && match <= 0)
			{
				return Result.Invalid("match_id");
			}
			if (request.Frame is long frame && (frame < 0 || frame > UInt32.MaxValue))
			{
				return Result.Invalid("frame");
			}

			return Result.Success(new FeedbackReport
			{
				Category = category,
				Faction = faction,
				Description = description,
				ClientVersion = Clip(request.ClientVersion, 64) ?? String.Empty,
				Game = game,
				ExeCrc = exeCrc,
				IniCrc = iniCrc,
				MatchID = request.MatchId,
				Map = Clip(request.Map, 128),
				Army = Clip(request.Army, 64),
				Frame = request.MatchId != null ? request.Frame : null
			});
		}

		public static async Task<Result<FeedbackResponse>> SubmitAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 me, FeedbackRequest request)
		{
			Result<FeedbackReport> report = Validate(request);
			if (!report.Ok)
			{
				return new Failure(report.Code!, report.Params!);
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			long dailyRetryAfterMs = await FeedbackDailyCap.RetryAfterMsAsync(db, me, DateTime.UtcNow);
			if (dailyRetryAfterMs > 0)
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = dailyRetryAfterMs });
			}
			if (!FeedbackRateLimiter.TryConsume(me, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs });
			}

			FeedbackReport row = report.Data!;
			row.ReporterID = me;
			long id = await global::Database.Feedback.Add(db, row);
			return Result.Success(new FeedbackResponse { FeedbackId = id });
		}

		private static string? Clip(string? value, int length)
		{
			if (String.IsNullOrWhiteSpace(value))
			{
				return null;
			}
			string trimmed = WithoutControl(value, keepLayout: false).Trim();
			if (trimmed.Length == 0)
			{
				return null;
			}
			return trimmed.Length <= length ? trimmed : trimmed.Substring(0, length);
		}

		private static string WithoutControl(string value, bool keepLayout)
		{
			if (!value.Any(Char.IsControl))
			{
				return value;
			}
			return String.Concat(value.Where(c => !Char.IsControl(c) || (keepLayout && c is '\n' or '\r' or '\t')));
		}
	}

	// POST /api/v1/feedback also allows 20 reports per sender in any 24 hours, counted from the database, and 3 for a sender whose reports staff often mark as spam
	internal static class FeedbackDailyCap
	{
		public const int Reports = 20;
		public const int OftenSpamReports = 3;
		public static readonly TimeSpan Window = TimeSpan.FromHours(24);

		public static int For(global::Database.FeedbackSenderScore score) => score.Band == global::Database.FeedbackSenderBands.OftenSpam ? OftenSpamReports : Reports;

		// Zero while the sender is under the cap, otherwise the time until enough of the newest reports leave the window to bring the count under it
		public static long RetryAfterMs(IReadOnlyList<DateTime> newestFirst, int cap, DateTime utcNow)
		{
			if (newestFirst.Count < cap)
			{
				return 0;
			}
			DateTime leaves = newestFirst[cap - 1] + Window;
			return Math.Max(1, (long)Math.Ceiling((leaves - utcNow).TotalMilliseconds));
		}

		public static async Task<long> RetryAfterMsAsync(AppDbContext db, long reporterID, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			global::Database.FeedbackSenderScore score = (await global::Database.FeedbackSenderScores.For(db, [reporterID], cancellationToken)).GetValueOrDefault(reporterID);
			int cap = For(score);
			List<DateTime> recent = await global::Database.Feedback.RecentTimes(db, reporterID, utcNow - Window, cap, cancellationToken);
			return RetryAfterMs(recent, cap, utcNow);
		}
	}

	// POST /api/v1/feedback allows 5 reports per user in any 10 minute window
	internal static class FeedbackRateLimiter
	{
		public const int Reports = 5;
		public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

		private static readonly ConcurrentDictionary<long, Queue<DateTime>> s_recent = new();

		public static bool TryConsume(long userID, out long retryAfterMs)
		{
			DateTime now = DateTime.UtcNow;
			Queue<DateTime> recent = s_recent.GetOrAdd(userID, _ => new Queue<DateTime>());
			lock (recent)
			{
				while (recent.Count > 0 && now - recent.Peek() >= Window)
				{
					recent.Dequeue();
				}
				if (recent.Count >= Reports)
				{
					retryAfterMs = Math.Max(1, (long)Math.Ceiling((recent.Peek() + Window - now).TotalMilliseconds));
					return false;
				}
				recent.Enqueue(now);
				retryAfterMs = 0;
				return true;
			}
		}

		// For tests
		internal static void Reset()
		{
			s_recent.Clear();
		}
	}
}
