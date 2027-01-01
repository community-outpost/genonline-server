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
using Microsoft.EntityFrameworkCore;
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
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;

		public RuleMatchesController(IDbContextFactory<AppDbContext> dbFactory, Names.LiveNames liveNames)
		{
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			IQueryable<AutomatedRuleMatch> query = db.AutomatedRuleMatches.AsNoTracking();
			if (review != "all")
			{
				query = query.Where(m => m.ReviewState == review);
			}
			if (ruleID != null)
			{
				query = query.Where(m => m.RuleID == ruleID);
			}
			if (userID != null)
			{
				query = query.Where(m => m.UserID == userID);
			}
			if (trigger != null)
			{
				query = query.Where(m => m.Trigger == trigger);
			}
			if (outcome != null)
			{
				query = query.Where(m => m.Outcome == outcome);
			}
			int total = await query.CountAsync();
			List<AutomatedRuleMatch> rows = await query.OrderByDescending(m => m.ID).Skip(page.Skip).Take(page.PerPage).ToListAsync();
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(new RuleMatchListResponse { Matches = await ViewsOf(db, rows) });
		}

		private async Task<List<RuleMatchView>> ViewsOf(AppDbContext db, List<AutomatedRuleMatch> rows)
		{
			List<long> ruleIDs = rows.Select(r => r.RuleID).Distinct().ToList();
			Dictionary<long, string> rules = await RuleStore.NamesOf(db, ruleIDs);
			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, rows.Select(r => r.UserID));
			return rows.Select(m => new RuleMatchView
			{
				Id = m.ID,
				RuleId = m.RuleID,
				RuleName = rules.GetValueOrDefault(m.RuleID, ""),
				RuleVersion = m.RuleVersion,
				Player = RealtimeMembers.StaffOf(m.UserID, names),
				Trigger = m.Trigger,
				MatchedAt = m.MatchedAt,
				Mode = m.Mode,
				Actions = m.Actions == null ? [] : m.Actions.Split(','),
				Outcome = m.Outcome,
				Facts = JsonDocument.Parse(RuleFields.CurrentFactsJson(m.Facts)).RootElement.Clone(),
				ReviewState = m.ReviewState,
				ReviewedBy = m.ReviewedBy,
				ReviewedAt = m.ReviewedAt
			}).ToList();
		}
	}
}
