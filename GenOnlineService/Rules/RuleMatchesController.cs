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
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rules
{
	public sealed record RuleMatchView
	{
		public long Id { get; init; }
		public long RuleId { get; init; }
		public string RuleName { get; init; } = "";
		public int RuleVersion { get; init; }
		public Member Player { get; init; } = new Member();
		public string Trigger { get; init; } = "";
		public DateTime MatchedAt { get; init; }
		public string Mode { get; init; } = "";
		public IReadOnlyList<string> Actions { get; init; } = [];
		public string Outcome { get; init; } = "";

		// every field the rule read with its values, device ids as fingerprints
		public JsonElement Facts { get; init; }
		public string ReviewState { get; init; } = "";
		public long? ReviewedBy { get; init; }
		public DateTime? ReviewedAt { get; init; }
	}

	public sealed record RuleMatchListResponse
	{
		public IReadOnlyList<RuleMatchView> Matches { get; init; } = [];
	}

	[ApiController]
	[AllowSignInCookie]
	[RequirePermission(Permissions.AnticheatReview)]
	public sealed class RuleMatchesController : ControllerBase
	{
		private readonly RuleReadService m_reads;

		public RuleMatchesController(RuleReadService reads)
		{
			m_reads = reads;
		}

		[EndpointSummary("Lists the matches of the automated rules, newest first, filtered by review state, rule, player, trigger and outcome.")]
		[ProducesResponseType<RuleMatchListResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/rules/matches")]
		public async Task<IActionResult> List([FromQuery] string? review, [FromQuery(Name = "rule_id")] long? ruleID, [FromQuery(Name = "user_id")] long? userID, [FromQuery] string? trigger, [FromQuery] string? outcome)
		{
			(OffsetPage page, Failure? invalid) = Paging.ReadOffset(Request);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}
			review ??= RuleReviewStates.Pending;
			if (review != "all" && review is not (RuleReviewStates.None or RuleReviewStates.Pending or RuleReviewStates.Reviewed or RuleReviewStates.Dismissed))
			{
				return RestResults.Invalid("review");
			}
			if (trigger != null && !RuleTriggers.IsKnown(trigger))
			{
				return RestResults.Invalid("trigger");
			}

			(int total, RuleMatchListResponse matches) = await m_reads.MatchesAsync(review == "all" ? null : review, ruleID, userID, trigger, outcome, page.Skip, page.PerPage);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(matches);
		}
	}
}
