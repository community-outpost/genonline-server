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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Staff only: how often the decided reports of one player ended in a sanction, as context for a reviewer
	public sealed record ReporterScoreView
	{
		public int Upheld { get; init; }
		public int Decided { get; init; }

		// new, reliable, mixed or often_dismissed
		public string Band { get; init; } = "";

		public static ReporterScoreView Of(Database.ReporterScore score) => new() { Upheld = score.Upheld, Decided = score.Decided, Band = score.Band };
	}

	public sealed record ReporterScoreResponse
	{
		public ReporterScoreView ReporterScore { get; init; } = new ReporterScoreView();
	}

	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class ReporterScoresController : ControllerBase
	{
		private readonly ReporterService m_reporters;

		public ReporterScoresController(ReporterService reporters)
		{
			m_reporters = reporters;
		}

		[EndpointSummary("Reads how often the decided reports of one player ended in a sanction.")]
		[ProducesResponseType<ReporterScoreResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/reporter_score")]
		public async Task<IActionResult> Read(long userID)
		{
			Result<ReporterScoreResponse> score = await m_reporters.ScoreAsync(userID, HttpContext.RequestAborted);
			return score.Ok ? RestResults.Ok(score.Data!) : RestResults.Fail(new Failure(score.Code!, score.Params!));
		}
	}
}
