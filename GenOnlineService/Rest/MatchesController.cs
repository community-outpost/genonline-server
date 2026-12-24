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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace GenOnlineService.Rest
{
	[ApiController]
	[Authorize]
	public sealed class MatchesController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public MatchesController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (player is long userID && !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}

			MatchFeedQuery query = request!.Query;
			MatchFeedPage page = await Database.MatchHistory.GetMatchFeed(db, query, HttpContext.RequestAborted);
			string? next = page.Next is MatchFeedKey after ? MatchFeedArgs.Encode(query, after, false) : null;
			string? prev = request.HadCursor && page.Prev is MatchFeedKey before ? MatchFeedArgs.Encode(query, before, true) : null;
			Paging.WriteCursorLinks(HttpContext, next, prev, query.PerPage);

			IReadOnlyDictionary<long, int> tags = await TagsOf(db, page.Matches.SelectMany(MatchResponse.UserIdsOf));
			return RestResults.Ok(new MatchListResponse
			{
				Matches = page.Matches.Select(entry => MatchResponse.Of(entry, tags)).ToArray(),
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			MatchHistory_Entry? entry = await Database.MatchHistory.LoadMatchHistoryEntryAsync(db, matchID, HttpContext.RequestAborted);
			if (entry == null)
			{
				return RestResults.NotFound("match");
			}

			MatchResponse response = WithAnticheat(MatchResponse.Of(entry, await TagsOf(db, MatchResponse.UserIdsOf(entry))),
				await Database.MatchHistory.LoadAnticheatStateAsync(db, matchID, HttpContext.RequestAborted));
			if ((await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded)
			{
				response = await WithSessions(db, response);
			}
			if ((await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded)
			{
				response = await WithModules(db, response);
			}
			return RestResults.Ok(response);
		}

		// The slots of the response come from the stored slots in order, the registration is matched to them by user
		internal static MatchResponse WithAnticheat(MatchResponse response, MatchAnticheatState state)
		{
			Dictionary<long, MatchSlotBuild> builds = state.Slots.Where(b => b.UserId != null).ToDictionary(b => b.UserId!.Value);
			return response with
			{
				RequireAnticheat = state.RequireAnticheat,
				Slots = response.Slots.Select(slot => slot.UserId is long userID && builds.TryGetValue(userID, out MatchSlotBuild? build)
					? slot with { ClientId = build.ClientId, ExeCrc = build.ExeCrc, AnticheatId = build.AnticheatId }
					: slot).ToArray()
			};
		}

		// Every player of the match gets a list, an empty one when the scan reported nothing
		private async Task<MatchResponse> WithModules(AppDbContext db, MatchResponse response)
		{
			HashSet<long> userIDs = response.Slots.Where(s => s.UserId != null).Select(s => s.UserId!.Value).ToHashSet();
			ILookup<long, Database.AntiCheatReviewRow> modules = (await Database.AntiCheatReviews.ModulesOfMatch(db, response.Id, userIDs, HttpContext.RequestAborted)).ToLookup(r => r.UserID);
			return response with
			{
				Slots = response.Slots.Select(slot => slot.UserId is long userID
					? slot with
					{
						Modules = modules[userID].Select(r => new MatchSlotModule
						{
							ReportId = r.ReportID, Name = r.ModuleName ?? "", Path = r.ModulePath ?? "", Size = r.ModuleSize ?? 0, ReportedAt = r.ReportedAt, ReviewedAt = r.ReviewedAt, CaseId = r.CaseID
						}).ToList()
					}
					: slot).ToArray()
			};
		}

		// Reads personal data of the players, so each one is an inspection of that player in the audit log, as on the player page
		private async Task<MatchResponse> WithSessions(AppDbContext db, MatchResponse response)
		{
			Dictionary<long, Database.MatchSession> sessions = await Database.StaffInspection.GetMatchSessions(db, response.Id, HttpContext.RequestAborted);
			if (sessions.Count == 0)
			{
				return response;
			}

			Database.ModerationActor actor = CallerActors.Of(User);
			StaffEnrichment enrichment = StaffEnrichment.Of(HttpContext.RequestServices);
			foreach (long userID in sessions.Keys)
			{
				await Database.Moderation.LogInspection(db, actor, userID, DateTime.UtcNow, StaffPlayerActions.InspectionAuditWindow);
			}

			return response with
			{
				Slots = response.Slots.Select(slot => slot.UserId is long userID && sessions.TryGetValue(userID, out Database.MatchSession? session)
					? slot with
					{
						Session = new MatchSlotSession
						{
							Devices = session.Devices.Select(d => new MatchSlotDevice { Kind = d.Kind, Fingerprint = d.Fingerprint, Key = d.Key }).ToList(),
							Ip = session.Ip,
							Country = session.Country ?? enrichment.Addresses.Lookup(session.Ip)?.Country
						}
					}
					: slot).ToArray()
			};
		}

		internal static async Task<IReadOnlyDictionary<long, int>> TagsOf(AppDbContext db, IEnumerable<long> userIDs)
		{
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, userIDs.ToHashSet());
			return names.ToDictionary(pair => pair.Key, pair => pair.Value.Tag);
		}
	}
}
