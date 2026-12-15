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
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Staff only: how often staff kept the reviewed feedback of one sender rather than marking it as spam
	public sealed record FeedbackSenderScoreView
	{
		public int Kept { get; init; }
		public int Decided { get; init; }

		// new, reliable, mixed or often_spam
		public string Band { get; init; } = "";

		public static FeedbackSenderScoreView Of(Database.FeedbackSenderScore score) => new() { Kept = score.Kept, Decided = score.Decided, Band = score.Band };
	}

	// A report as the staff pages read it, with the player who sent it
	public sealed record StaffFeedbackReport
	{
		public long Id { get; init; }
		public Member Reporter { get; init; } = new();
		public string Category { get; init; } = "";
		public string Faction { get; init; } = "";
		public string Description { get; init; } = "";
		public string ClientVersion { get; init; } = "";
		public string Game { get; init; } = "";
		public long ExeCrc { get; init; }
		public long IniCrc { get; init; }
		public long? MatchId { get; init; }
		public string? Map { get; init; }
		public string? Army { get; init; }
		public long? Frame { get; init; }
		public DateTime CreatedAt { get; init; }

		// open, kept or spam
		public string Status { get; init; } = "";
		public Member? ReviewedBy { get; init; }
		public DateTime? ReviewedAt { get; init; }
		public FeedbackSenderScoreView SenderScore { get; init; } = new();
	}

	public sealed record StaffFeedbackStatusRequest
	{
		// kept, spam or open
		public string? Status { get; init; }
	}

	public sealed record StaffFeedbackReports
	{
		public IReadOnlyList<StaffFeedbackReport> Reports { get; init; } = [];
	}

	public sealed record StaffFeedbackVersions
	{
		public IReadOnlyList<string> ClientVersions { get; init; } = [];
	}

	// The reports players send from the feedback screen of the game (POST /api/v1/feedback), read with feedback.read and kept or marked as spam with feedback.review
	public sealed class StaffFeedbackController : ApiControllerBase
	{
		public const int MaximumSearchLength = 100;

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public StaffFeedbackController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		// Unknown values are refused, so a mistyped filter never reads as no reports
		internal static (Database.Feedback.Filter? Filter, string? Invalid) ReadFilter(string? category, string? game, string? faction, string? clientVersion, long? player, long? match, string? q, string? status = null)
		{
			if (category != null && !FeedbackCategories.All.Contains(category))
			{
				return (null, "category");
			}
			if (game != null && !ClientGames.Rated.Contains(game))
			{
				return (null, "game");
			}
			if (faction != null && !FeedbackFactions.All.Contains(faction))
			{
				return (null, "faction");
			}
			if (clientVersion != null && (clientVersion.Length == 0 || clientVersion.Length > 64))
			{
				return (null, "client_version");
			}
			if (player is <= 0)
			{
				return (null, "player");
			}
			if (match is <= 0)
			{
				return (null, "match");
			}
			string? search = String.IsNullOrWhiteSpace(q) ? null : q.Trim();
			if (search != null && search.Length > MaximumSearchLength)
			{
				return (null, "q");
			}
			if (status != null && !FeedbackStatuses.All.Contains(status))
			{
				return (null, "status");
			}
			return (new Database.Feedback.Filter(category, game, faction, clientVersion, player, match, search, status), null);
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the feedback players sent from the game, newest first.")]
		[EndpointDescription("Filter with category (bug, balance, feature, feedback), game (zerohour, generals), faction (usa, china, gla, none), client_version, player (the reporter's id), match, q (words in the description or map, at most 100 characters) and status (open, kept, spam), and the reports marked as spam are left out unless status asks for them. Paged like the other lists.")]
		[ProducesResponseType<StaffFeedbackReports>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.FeedbackRead)]
		[HttpGet("~/api/v1/feedback_reports")]
		public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] string? game, [FromQuery] string? faction, [FromQuery(Name = "client_version")] string? clientVersion,
			[FromQuery] long? player, [FromQuery] long? match, [FromQuery] string? q, [FromQuery] string? status = null)
		{
			if (await RequirePermissionAsync(Permissions.FeedbackRead) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}
			(Database.Feedback.Filter? filter, string? invalid) = ReadFilter(category, game, faction, clientVersion, player, match, q, status);
			if (invalid != null)
			{
				return RestResults.Invalid(invalid);
			}
			(OffsetPage page, Failure? failure) = Paging.ReadOffset(Request);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			List<FeedbackReport> rows = await Database.Feedback.List(db, filter!, page.Skip, page.PerPage, HttpContext.RequestAborted);
			Paging.WriteOffsetHeaders(HttpContext, page, await Database.Feedback.Count(db, filter!, HttpContext.RequestAborted));
			return RestResults.Ok(new StaffFeedbackReports { Reports = await Describe(db, rows) });
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads one feedback report.")]
		[ProducesResponseType<StaffFeedbackReport>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.FeedbackRead)]
		[HttpGet("~/api/v1/feedback_reports/{reportID:long}")]
		public async Task<IActionResult> Get(long reportID)
		{
			if (await RequirePermissionAsync(Permissions.FeedbackRead) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			FeedbackReport? report = await Database.Feedback.Get(db, reportID, HttpContext.RequestAborted);
			if (report == null)
			{
				return RestResults.NotFound("feedback_report");
			}
			return RestResults.Ok((await Describe(db, [report]))[0]);
		}

		[AllowSignInCookie]
		[EndpointSummary("Keeps a feedback report, marks it as spam, or opens it again.")]
		[EndpointDescription("The body is { \"status\": \"kept\" | \"spam\" | \"open\" }. Kept and spam record who reviewed the report and when, open clears both. How often staff keep the reports of a sender sets its band, and a sender in the often_spam band may send fewer reports a day.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiPermission(Permissions.FeedbackReview)]
		[HttpPut("~/api/v1/feedback_reports/{reportID:long}/status")]
		public async Task<IActionResult> SetStatus(long reportID, [FromBody] StaffFeedbackStatusRequest? body)
		{
			if (await RequirePermissionAsync(Permissions.FeedbackReview) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}
			if (body?.Status is not string status || !FeedbackStatuses.All.Contains(status))
			{
				return RestResults.Invalid("status");
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (!await Database.Feedback.SetStatus(db, reportID, status, Me, DateTime.UtcNow, HttpContext.RequestAborted))
			{
				return RestResults.NotFound("feedback_report");
			}
			return NoContent();
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the client versions feedback came from, newest first.")]
		[ProducesResponseType<StaffFeedbackVersions>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.FeedbackRead)]
		[HttpGet("~/api/v1/feedback_reports/client_versions")]
		public async Task<IActionResult> ClientVersions()
		{
			if (await RequirePermissionAsync(Permissions.FeedbackRead) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			return RestResults.Ok(new StaffFeedbackVersions { ClientVersions = await Database.Feedback.ClientVersions(db, cancellationToken: HttpContext.RequestAborted) });
		}

		private static async Task<StaffFeedbackReport[]> Describe(AppDbContext db, List<FeedbackReport> reports)
		{
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, reports.Select(r => r.ReporterID).Concat(reports.Select(r => r.ReviewedBy).OfType<long>()).Distinct());
			Dictionary<long, Database.FeedbackSenderScore> scores = await Database.FeedbackSenderScores.For(db, reports.Select(r => r.ReporterID).ToArray());
			return reports.Select(r => new StaffFeedbackReport
			{
				Id = r.ID,
				Reporter = RealtimeMembers.Of(r.ReporterID, names),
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
				ReviewedBy = r.ReviewedBy is long reviewer ? RealtimeMembers.Of(reviewer, names) : null,
				ReviewedAt = r.ReviewedAt,
				SenderScore = FeedbackSenderScoreView.Of(scores.GetValueOrDefault(r.ReporterID))
			}).ToArray();
		}
	}
}
