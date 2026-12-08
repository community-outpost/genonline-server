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


using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The report's own facts and its outcome, never the sanction, the note, the staff member or the reported player
	public sealed record MyReportResponse
	{
		public long Id { get; init; }
		public string Category { get; init; } = "";
		public DateTime ReportedAt { get; init; }

		// open, action_taken or no_action, as decided; a later appeal does not change it
		public string Outcome { get; init; } = "";
		public DateTime? DecidedAt { get; init; }

		public static MyReportResponse Of(Database.ReporterReport r) => new MyReportResponse
		{
			Id = r.ID, Category = r.Category, ReportedAt = r.CreatedAt, Outcome = r.Outcome, DecidedAt = r.DecidedAt
		};
	}

	public sealed record MyReportsResponse
	{
		public IReadOnlyList<MyReportResponse> Reports { get; init; } = [];
	}

	[ApiController]
	[Authorize(AuthenticationSchemes = SessionTokenHandler.SchemeName)]
	public sealed class MeReportsController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public MeReportsController(IDbContextFactory<AppDbContext> dbFactory)
		{
			m_dbFactory = dbFactory;
		}

		[EndpointSummary("Lists the reports of the caller with their outcome, newest first.")]
		[EndpointDescription("At most 100. A decided report is kept 30 days after its decision.")]
		[ProducesResponseType<MyReportsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me/reports")]
		public async Task<IActionResult> List()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			List<Database.ReporterReport> rows = await Database.ReportOutcomeQueries.Mine(db, RealtimeClaims.UserID(User), cancellationToken: HttpContext.RequestAborted);
			return RestResults.Ok(new MyReportsResponse { Reports = rows.Select(MyReportResponse.Of).ToArray() });
		}
	}
}
