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
using System.Globalization;

namespace GenOnlineService.Rest
{
	// A player in the top bar's lookup: the list's facts plus whether staff watch the account
	public sealed record StaffLookupPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime? LastSignInAt { get; init; }
		public bool Online { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		// an open report, or with anticheat.review an unreviewed anti-cheat row
		public bool Flagged { get; init; }
		public bool Watched { get; init; }
		public int Matches { get; init; }
		public int? Rating { get; init; }
	}

	// GET /api/v1/admin/lookup: a number is looked up as an account id and as a match id, any term as the start of a name
	// and, from 3 characters, anywhere in a name after those (Name#tag narrows it to that tag); more_players says that more
	// names match than the answer holds
	public sealed record StaffLookupResponse
	{
		public StaffLookupPlayer? IdPlayer { get; init; }
		public StaffMatchSummary? Match { get; init; }
		public IReadOnlyList<StaffLookupPlayer> Players { get; init; } = [];
		public bool MorePlayers { get; init; }
	}

	public static class StaffLookupActions
	{
		public const int MaxPlayers = 8;

		// per staff member: a lookup runs on each pause in typing, so this leaves room for fast typing and stops a script
		public static readonly KeyedRateLimiter Limiter = new(180, TimeSpan.FromMinutes(1));

		// As StaffPlayerActions.ReadSearch reads the list's search, which the "all players" row of the suggestions opens: the
		// name is no longer than the list takes, and only the #tag of a Name#tag term comes on top of that
		public static (string? Term, Failure? Failure) ReadTerm(string? text)
		{
			string term = text?.Trim() ?? String.Empty;
			bool id = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > 0;
			if (Database.StaffPlayerLists.NamePart(term).Length > StaffPlayerActions.MaxSearchLength || (term.Length < StaffPlayerActions.MinSearchLength && !id))
			{
				return (null, Result.Invalid("query"));
			}
			return (term, null);
		}

		public static async Task<StaffLookupResponse> LookupAsync(IDbContextFactory<AppDbContext> dbFactory, string term, bool antiCheat, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.StaffPlayerLookup players = await Database.StaffPlayerLists.LookupAsync(db, term, antiCheat, utcNow, MaxPlayers, cancellationToken);
			Database.StaffMatchRow? match = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out long matchID) && matchID > 0
				? await Database.StaffMatchLists.OneAsync(db, matchID, antiCheat, cancellationToken)
				: null;

			StaffLookupPlayer PlayerOf(Database.StaffPlayerRow row)
			{
				Database.StaffPlayerFacts facts = players.Facts[row.ID];
				return new StaffLookupPlayer
				{
					Id = row.ID,
					Name = row.Name,
					Tag = PlayerTags.Of(row.NameTag),
					State = row.State,
					LastSignInAt = row.LastSignInAt,
					Online = WebSocketManager.GetSharedDataForUser(row.ID) != null,
					Banned = facts.Banned,
					Muted = facts.Muted,
					Flagged = facts.Flagged,
					Watched = players.Watched.Contains(row.ID),
					Matches = facts.Matches,
					Rating = facts.Rating
				};
			}

			return new StaffLookupResponse
			{
				IdPlayer = players.ByID is Database.StaffPlayerRow byID ? PlayerOf(byID) : null,
				Match = match == null ? null : StaffMatchActions.SummaryOf(match),
				Players = players.Named.Select(PlayerOf).ToArray(),
				MorePlayers = players.MoreNamed
			};
		}
	}

	[ApiController]
	[Authorize]
	public sealed class StaffLookupController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public StaffLookupController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// The rules of the player and match searches: any staff member, the in-review flag counts anti-cheat rows only for
		// anticheat.review
		[AllowSignInCookie]
		[EndpointSummary("Looks up players and a match for the staff top bar.")]
		[EndpointDescription("A number is looked up as an account id and as a match id; any term as the start of a player name, or Name#tag, and from 3 characters as a part of one, names that start with it first. At most 8 names; 180 lookups a minute per caller.")]
		[ProducesResponseType<StaffLookupResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/admin/lookup")]
		public async Task<IActionResult> Lookup([FromQuery] string? query)
		{
			if (!await StaffAccess.IsStaffAsync(m_authorization, User))
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}

			(string? term, Failure? invalid) = StaffLookupActions.ReadTerm(query);
			if (invalid is Failure failure)
			{
				return RestResults.Fail(failure);
			}

			DateTime now = DateTime.UtcNow;
			if (!StaffLookupActions.Limiter.TryConsume(KeyedRateLimiter.KeyOf(User), 1, now, out long retryAfterMs))
			{
				return RestResults.Fail(Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs }));
			}

			bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
			return RestResults.Ok(await StaffLookupActions.LookupAsync(m_dbFactory, term!, antiCheat, now, HttpContext.RequestAborted));
		}
	}
}
