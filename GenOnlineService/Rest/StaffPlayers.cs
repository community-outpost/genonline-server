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
using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Security.Claims;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record StaffPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
		public bool Online { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public IReadOnlyList<string> Roles { get; init; } = [];
		// an open report, or with anticheat.review an unreviewed anti-cheat row
		public bool Flagged { get; init; }
		public int Matches { get; init; }
		public int? Rating { get; init; }
	}

	public sealed record StaffPlayerListArgs
	{
		public string? Search { get; init; }
		public IReadOnlySet<string> Filters { get; init; } = new HashSet<string>();
		public TimeSpan? SignedInWithin { get; init; }
		public string? OrderBy { get; init; }
		public bool? Descending { get; init; }
	}

	public static class StaffPlayerFilters
	{
		public const string Online = "online";
		public const string Banned = "banned";
		public const string Muted = "muted";
		public const string Staff = "staff";
		public const string Flagged = "flagged";

		public static readonly string[] All = [Online, Banned, Muted, Staff, Flagged];
	}

	public sealed record StaffPlayerListResponse
	{
		public IReadOnlyList<StaffPlayer> Players { get; init; } = [];
	}

	// Permission checks a route makes in its own code because the answer depends on the request
	public static class StaffAccess
	{
		public static async Task<bool> HasAnyAsync(IAuthorizationService authorization, ClaimsPrincipal user, params string[] anyOf)
			=> (await authorization.AuthorizeAsync(user, PermissionPolicies.ForAny(PermissionGroups.Expand(anyOf)))).Succeeded;

		// Any permission that opens a page of the staff area (Permissions.PortalPages)
		public static async Task<bool> InStaffAreaAsync(IAuthorizationService authorization, ClaimsPrincipal user)
			=> (await authorization.AuthorizeAsync(user, RequireStaffAreaAttribute.AreaPolicy)).Succeeded;
	}

	public static class StaffPlayerActions
	{
		public const int MinSearchLength = Database.StaffPlayerLists.MinSearchLength;
		public const int MaxSearchLength = User.UsernameMaxLength;

		internal static readonly TimeSpan InspectionAuditWindow = TimeSpan.FromHours(1);

		// The limit counts the name: the #tag of a Name#tag search comes on top, so the longest stored name is found with its tag too
		public static (string? Search, Failure? Failure) ReadSearch(string? text)
		{
			string search = text?.Trim() ?? String.Empty;
			bool id = long.TryParse(search, NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > 0;
			if (Database.StaffPlayerLists.NamePart(search).Length > MaxSearchLength || (search.Length < MinSearchLength && !id))
			{
				return (null, Result.Invalid("query"));
			}
			return (search, null);
		}

		private static readonly Dictionary<string, TimeSpan> s_signInWindows = new(StringComparer.Ordinal)
		{
			["24h"] = TimeSpan.FromHours(24),
			["7d"] = TimeSpan.FromDays(7),
			["30d"] = TimeSpan.FromDays(30)
		};

		// The first value of a parameter given more than once, as query binding takes it; null when absent
		public static string? First(IQueryCollection query, string name) =>
			query.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

		public static (StaffPlayerListArgs Args, Failure? Failure) ReadList(IQueryCollection query)
		{
			string? search = null;
			string? queryText = First(query, "query");
			if (queryText != null && queryText.Trim().Length > 0)
			{
				(search, Failure? failure) = ReadSearch(queryText);
				if (failure != null)
				{
					return (new StaffPlayerListArgs(), failure);
				}
			}

			var filters = new HashSet<string>(StringComparer.Ordinal);
			if (First(query, "filter") is string filterText)
			{
				foreach (string filter in filterText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					if (!StaffPlayerFilters.All.Contains(filter))
					{
						return (new StaffPlayerListArgs(), Result.Invalid("filter"));
					}
					filters.Add(filter);
				}
			}

			TimeSpan? within = null;
			if (First(query, "signed_in_within") is { Length: > 0 } withinText)
			{
				if (!s_signInWindows.TryGetValue(withinText, out TimeSpan window))
				{
					return (new StaffPlayerListArgs(), Result.Invalid("signed_in_within"));
				}
				within = window;
			}

			string? orderBy = null;
			if (First(query, "order_by") is { Length: > 0 } orderText)
			{
				if (!Database.StaffPlayerOrders.All.Contains(orderText))
				{
					return (new StaffPlayerListArgs(), Result.Invalid("order_by"));
				}
				orderBy = orderText;
			}

			bool? descending = null;
			if (First(query, "sort") is { Length: > 0 } sortText)
			{
				// a search keeps its own order unless order_by names one, so a direction alone would do nothing
				if (search != null && orderBy == null)
				{
					return (new StaffPlayerListArgs(), Result.Invalid("sort"));
				}
				descending = sortText switch
				{
					"asc" => false,
					"desc" => true,
					_ => null
				};
				if (descending == null)
				{
					return (new StaffPlayerListArgs(), Result.Invalid("sort"));
				}
			}

			return (new StaffPlayerListArgs { Search = search, Filters = filters, SignedInWithin = within, OrderBy = orderBy, Descending = descending }, null);
		}

		// The accounts sanctioned together are what the duplicates tab shows, so staff without players.inspect learn only how many
		internal static PortalPlayer ForCaller(PortalPlayer player, bool canInspect) =>
			canInspect ? player : player with { Sanctions = player.Sanctions.Select(s => s with { Together = [] }).ToList() };
	}

	[ApiController]
	[Authorize]
	public sealed class StaffPlayersController : ControllerBase
	{
		private readonly StaffPlayerService m_players;
		private readonly IAuthorizationService m_authorization;
		private readonly AgreementService m_agreements;

		public StaffPlayersController(StaffPlayerService players, IAuthorizationService authorization, AgreementService agreements)
		{
			m_players = players;
			m_authorization = authorization;
			m_agreements = agreements;
		}

		[AllowSignInCookie]
		[EndpointSummary("Searches player accounts for the staff pages.")]
		[ProducesResponseType<StaffPlayerListResponse>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/players/search")]
		public async Task<IActionResult> Search()
		{
			(StaffPlayerListArgs args, Failure? failure) = StaffPlayerActions.ReadList(Request.Query);
			if (failure == null)
			{
				(OffsetPage page, Failure? pageFailure) = Paging.ReadOffset(Request);
				if (pageFailure == null)
				{
					bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
					(Database.StaffPlayerList list, StaffPlayerListResponse response) = await m_players.ListAsync(args, antiCheat, DateTime.UtcNow, page.Skip, page.PerPage, HttpContext.RequestAborted);
					// past 10,000 rows the list is not counted, as the match list
					if (list.Total is int total)
					{
						Paging.WriteOffsetHeaders(HttpContext, page, total);
					}
					else
					{
						Paging.WriteOffsetHeaders(HttpContext, page, list.HasNext);
					}
					return RestResults.Ok(response);
				}
				failure = pageFailure;
			}
			return RestResults.Fail(failure.Value);
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads a player account as staff see it.")]
		[ProducesResponseType<PortalPlayer>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.PlayerRecords)]
		[HttpGet("~/api/v1/players/{userID:long}/staff_view")]
		public async Task<IActionResult> StaffView(long userID)
		{
			Result<PortalPlayer> player = await m_players.GetAsync(userID, HttpContext.RequestAborted, m_agreements);
			if (player.Ok)
			{
				bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
				player = Result.Success(await m_players.WithFactsAsync(player.Data!, antiCheat, HttpContext.RequestAborted));
				bool inspect = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded;
				player = Result.Success(StaffPlayerActions.ForCaller(player.Data!, inspect));
			}
			if (player.Ok && (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.RolesManage))).Succeeded)
			{
				player = Result.Success(await m_players.WithRoleActionsAsync(player.Data!, CallerActors.Of(User), HttpContext.RequestAborted));
			}
			return ApiResults.Answer(player);
		}

		// The personal data of a player, players.inspect and audited before it is read; ?raw=true adds the raw device
		// values, which only admins and owners hold players.inspect for, and writes a device_reveal row on every call
		[AllowSignInCookie]
		[RequirePermission(Permissions.PlayersInspect)]
		[EndpointSummary("Reads the devices and addresses of a player account.")]
		[ProducesResponseType<PortalInspection>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{userID:long}/inspection")]
		public async Task<IActionResult> Inspect(long userID, [FromQuery] bool raw = false)
		{
			return ApiResults.Answer(await m_players.InspectAsync(CallerActors.Of(User), userID, HttpContext.RequestAborted, StaffEnrichment.Of(HttpContext.RequestServices), raw));
		}
	}
}
