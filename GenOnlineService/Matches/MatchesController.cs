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
using GenOnlineService.Investigation;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	[ApiController]
	[Authorize]
	public sealed class MatchesController : ControllerBase
	{
		private readonly MatchReadService m_matches;
		private readonly IAuthorizationService m_authorization;

		public MatchesController(MatchReadService matches, IAuthorizationService authorization)
		{
			m_matches = matches;
			m_authorization = authorization;
		}

		private const string FeedDescription =
			"Pages by cursor: follow `next_cursor` or `prev_cursor` (also sent as `Link` rel=\"next\" and rel=\"prev\"), sending only `cursor` and `per_page` with it. "
			+ "The cursor carries the sort and the filters. No total is counted. `partial: true` means the page stopped at its scan budget before it filled: keep following `next_cursor`.\n\n"
			+ "`sort=id` allows only `player` and `order` and walks every finished match once, as a full crawl. `finished_after` with `order=asc` is the incremental feed.\n\n"
			+ "A 400 names its reason: `invalid_cursor`, `invalid_parameter` (`params.parameter`), `unknown_parameter`, "
			+ "`filter_requires_player` (`faction` or `result` without `player`) or `filter_requires_game` (`faction` without `game`).";

		[RequirePermission(Permissions.MatchHistoryRead)]
		[TokenRateLimit]
		[EndpointSummary("Lists finished matches, newest finished first.")]
		[EndpointDescription(FeedDescription)]
		[ProducesResponseType<MatchListResponse>(StatusCodes.Status200OK)]
		[ApiFeedParameters]
		[HttpGet("~/api/v1/matches")]
		public Task<IActionResult> List() => Feed(null);

		[RequirePermission(Permissions.MatchHistoryRead)]
		[TokenRateLimit]
		[EndpointSummary("Lists the finished matches of one player, newest finished first.")]
		[EndpointDescription(FeedDescription + "\n\nThe player of the path is the first player, `player` adds up to 3 more.")]
		[ProducesResponseType<MatchListResponse>(StatusCodes.Status200OK)]
		[ApiFeedParameters]
		[HttpGet("~/api/v1/players/{userID:long}/matches")]
		public Task<IActionResult> OfPlayer(long userID) => Feed(userID);

		private async Task<IActionResult> Feed(long? player)
		{
			(MatchFeedRequest? request, Failure? failure) = MatchFeedArgs.Read(Request.Query, player);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			MatchFeedQuery query = request!.Query;
			MatchFeedResult? feed = await m_matches.FeedAsync(query, player, HttpContext.RequestAborted);
			if (feed == null)
			{
				return RestResults.NotFound("user");
			}

			MatchFeedPage page = feed.Page;
			string? next = page.Next is MatchFeedKey after ? MatchFeedArgs.Encode(query, after, false) : null;
			string? prev = request.HadCursor && page.Prev is MatchFeedKey before ? MatchFeedArgs.Encode(query, before, true) : null;
			Paging.WriteCursorLinks(HttpContext, next, prev, query.PerPage);

			return RestResults.Ok(new MatchListResponse
			{
				Matches = page.Matches.Select(entry => MatchResponse.Of(entry, feed.Tags)).ToArray(),
				NextCursor = next,
				PrevCursor = prev,
				Partial = page.Partial
			});
		}

		// One match, finished or running: match_history.read, or any staff permission through the sign-in cookie, so the
		// staff pages open a match as the first staff area did (A1); a bearer caller still needs match_history.read
		[AllowSignInCookie]
		[TokenRateLimit]
		[EndpointSummary("Reads one match.")]
		[EndpointDescription("With the sign-in cookie any staff member (moderation.kick, moderation.mute or moderation.ban) may read it.")]
		[ProducesResponseType<MatchResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.MatchHistoryRead)]
		[HttpGet("~/api/v1/matches/{matchID:long}")]
		public async Task<IActionResult> Get(long matchID)
		{
			if (!(await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.MatchHistoryRead))).Succeeded
				&& !(ApiAuthentication.IsSignInCookie(User) && await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.PlayerRecords)))
			{
				return RestResults.Fail(Result.Forbidden(Permissions.MatchHistoryRead));
			}

			// The sessions hold personal data, so reading them is logged as an inspection by this caller
			Database.ModerationActor? inspector = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded ? CallerActors.Of(User) : null;
			bool withModules = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
			MatchResponse? response = await m_matches.GetAsync(matchID, inspector, withModules, StaffEnrichment.Of(HttpContext.RequestServices), HttpContext.RequestAborted);
			return response == null ? RestResults.NotFound("match") : RestResults.Ok(response);
		}
	}
}
