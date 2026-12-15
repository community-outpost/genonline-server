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
	}

	public sealed record StaffFeedbackReports
	{
		public IReadOnlyList<StaffFeedbackReport> Reports { get; init; } = [];
	}

	public sealed record StaffFeedbackVersions
	{
		public IReadOnlyList<string> ClientVersions { get; init; } = [];
	}

	// The reports players send from the feedback screen of the game (POST /api/v1/feedback), read with feedback.read
	public sealed class StaffFeedbackController : ApiControllerBase
	{
		public const int MaximumSearchLength = 100;

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public StaffFeedbackController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		// Unknown values are refused, so a mistyped filter never reads as no reports
		internal static (Database.Feedback.Filter? Filter, string? Invalid) ReadFilter(string? category, string? game, string? faction, string? clientVersion, long? player, long? match, string? q)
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
			return (new Database.Feedback.Filter(category, game, faction, clientVersion, player, match, search), null);
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the feedback players sent from the game, newest first.")]
		[EndpointDescription("Filter with category (bug, balance, feature, feedback), game (zerohour, generals), faction (usa, china, gla, none), client_version, player (the reporter's id), match and q (words in the description or map, at most 100 characters); paged like the other lists.")]
		[ProducesResponseType<StaffFeedbackReports>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.FeedbackRead)]
		[HttpGet("~/api/v1/feedback_reports")]
		public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] string? game, [FromQuery] string? faction, [FromQuery(Name = "client_version")] string? clientVersion,
			[FromQuery] long? player, [FromQuery] long? match, [FromQuery] string? q)
		{
			if (await RequirePermissionAsync(Permissions.FeedbackRead) is Failure denied)
			{
				return ApiResults.Fail(denied);
			}
			(Database.Feedback.Filter? filter, string? invalid) = ReadFilter(category, game, faction, clientVersion, player, match, q);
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
			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, reports.Select(r => r.ReporterID).Distinct());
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
				CreatedAt = r.CreatedAt
			}).ToArray();
		}
	}
}
