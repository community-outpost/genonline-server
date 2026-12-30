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
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record WatchView
	{
		public Member Player { get; init; } = new Member();
		public Member AddedBy { get; init; } = new Member();
		public string Reason { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? LastSignInAt { get; init; }
	}

	public sealed record WatchlistResponse
	{
		public IReadOnlyList<WatchView> Players { get; init; } = [];
	}

	public sealed record WatchRequest
	{
		public string? Reason { get; init; }
	}

	// One event of a watched player; the fields of its kind are set
	public sealed record WatchFeedItem
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
		public DateTime At { get; init; }
		public Member Player { get; init; } = new Member();

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Category { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Type { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Result { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Client { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Country { get; init; }
	}

	public sealed record WatchFeedResponse
	{
		public IReadOnlyList<WatchFeedItem> Items { get; init; } = [];
	}

	public static class WatchlistActions
	{
		public static (string? Reason, Failure? Failure) Validate(WatchRequest? request)
		{
			string reason = request?.Reason?.Trim() ?? String.Empty;
			if (reason.Length == 0)
			{
				return (null, Result.Invalid("reason"));
			}
			if (reason.Length > ModerationManager.MaximumReasonLength)
			{
				return (null, Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength }));
			}
			return (reason, null);
		}
	}

	// Sign-ins show the time, result and country, never the address, and only to holders of players.inspect
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class WatchlistController : ControllerBase
	{
		private readonly WatchlistService m_watchlist;
		private readonly IAuthorizationService m_authorization;

		public WatchlistController(WatchlistService watchlist, IAuthorizationService authorization)
		{
			m_watchlist = watchlist;
			m_authorization = authorization;
		}

		// A watch names the staff member who added it, so a service account token is refused
		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		// The attribute checks the permission, and a watch always names a person
		private Task<Failure?> DeniedAsync() => Task.FromResult<Failure?>(Me == null ? Result.Forbidden(Permissions.ModerationKick) : null);

		[EndpointSummary("Lists the watched players.")]
		[ProducesResponseType<WatchlistResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpGet("~/api/v1/admin/watchlist")]
		public async Task<IActionResult> List()
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			return RestResults.Ok(await m_watchlist.ListAsync(HttpContext.RequestAborted));
		}

		[EndpointSummary("Lists the reports, sanctions and sign-ins of the watched players since each watch began, newest first.")]
		[EndpointDescription("before (an ISO 8601 time) pages back, 50 events a page. Sign-ins need players.inspect and write an inspection audit row per player.")]
		[ProducesResponseType<WatchFeedResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpGet("~/api/v1/admin/watchlist/feed")]
		public async Task<IActionResult> Feed([FromQuery] string? before)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			DateTime until = DateTime.UtcNow.AddSeconds(1);
			if (before != null)
			{
				if (!DateTime.TryParse(before, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out until))
				{
					return RestResults.Invalid("before");
				}
				until = DateTime.SpecifyKind(until, DateTimeKind.Utc);
			}
			bool signIns = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded;
			return RestResults.Ok(await m_watchlist.FeedAsync(CallerActors.Of(User), until, signIns, HttpContext.RequestAborted));
		}

		[EndpointSummary("Reads whether a player is watched, with the reason.")]
		[ProducesResponseType<WatchView>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/watch")]
		public async Task<IActionResult> Get(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			return await m_watchlist.GetAsync(userID, HttpContext.RequestAborted) is WatchView watch ? RestResults.Ok(watch) : RestResults.NotFound("watch");
		}

		[EndpointSummary("Watches a player, or changes the reason of a watch.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(WatchRequest))]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpPut("~/api/v1/admin/players/{userID:long}/watch")]
		public async Task<IActionResult> Watch(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			WatchRequest? request;
			try
			{
				request = await JsonSerializer.DeserializeAsync<WatchRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			(string? reason, Failure? invalid) = WatchlistActions.Validate(request);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}
			return await m_watchlist.WatchAsync(CallerActors.Of(User), userID, Me!.Value, reason!, HttpContext.RequestAborted) ? NoContent() : RestResults.NotFound("user");
		}

		[EndpointSummary("Stops watching a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/watch")]
		public async Task<IActionResult> Unwatch(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			return await m_watchlist.UnwatchAsync(CallerActors.Of(User), userID, HttpContext.RequestAborted) ? NoContent() : RestResults.NotFound("watch");
		}
	}
}
