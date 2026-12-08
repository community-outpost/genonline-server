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
using System.Text.Json;
using System.Text.Json.Serialization;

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
		public const int FeedPage = 50;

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

		private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

		public static async Task<WatchlistResponse> ListAsync(AppDbContext db, CancellationToken cancellationToken)
		{
			List<PlayerWatch> watches = await Database.PlayerWatches.List(db, cancellationToken);
			long[] ids = watches.Select(w => w.UserID).ToArray();
			Dictionary<long, DateTime?> seen = await db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.LastSignInAt, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, watches.SelectMany(w => new[] { w.UserID, w.AddedByID }).ToHashSet());
			return new WatchlistResponse
			{
				Players = watches.Select(w => new WatchView
				{
					Player = RealtimeMembers.Of(w.UserID, names),
					AddedBy = RealtimeMembers.Of(w.AddedByID, names),
					Reason = w.Reason,
					CreatedAt = Utc(w.CreatedAt),
					LastSignInAt = seen.GetValueOrDefault(w.UserID) is DateTime last ? Utc(last) : null
				}).ToArray()
			};
		}

		// shortcut: the page cursor is a time, so events sharing the exact time of the last row on a page can be skipped; add the id to the cursor if that is ever seen
		// With signIns each player whose sign-ins are shown gets an inspection audit row, as on the player page
		public static async Task<WatchFeedResponse> FeedAsync(AppDbContext db, Database.ModerationActor actor, DateTime before, bool signIns, CancellationToken cancellationToken)
		{
			List<Database.WatchFeedRow> rows = await Database.PlayerWatches.Feed(db, before, FeedPage, signIns, cancellationToken);
			foreach (long inspected in rows.Where(r => r.Kind == Database.WatchFeedKinds.SignIn).Select(r => r.UserID).Distinct())
			{
				await Database.Moderation.LogInspection(db, actor, inspected, DateTime.UtcNow, StaffPlayerActions.InspectionAuditWindow);
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, rows.Select(r => r.UserID).ToHashSet());
			return new WatchFeedResponse
			{
				Items = rows.Select(r => new WatchFeedItem
				{
					Kind = r.Kind,
					Id = r.ID,
					At = Utc(r.At),
					Player = RealtimeMembers.Of(r.UserID, names),
					Category = r.Report?.Category,
					Reason = r.Report?.Reason ?? r.Sanction?.Reason,
					Type = r.Sanction?.Type,
					ExpiresAt = r.Sanction?.ExpiresAt is DateTime end ? Utc(end) : null,
					Result = r.SignIn?.Kind == SessionEventKinds.Denied ? SessionEventKinds.Denied : r.SignIn?.Result,
					Client = r.SignIn?.Client,
					Country = r.SignIn?.Country
				}).ToArray()
			};
		}
	}

	// The shared staff watchlist. Any staff member watches a player with a reason, and the feed lists the reports, sanctions
	// and sign-ins of the watched players since each watch began. Sign-ins show the time, result and country, never the address,
	// and only to holders of players.inspect.
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class WatchlistController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public WatchlistController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// A watch names the staff member who added it, so a service account token is refused
		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		private async Task<Failure?> DeniedAsync() =>
			Me == null || !await StaffAccess.IsStaffAsync(m_authorization, User) ? Result.Forbidden(Permissions.ModerationKick) : null;

		[EndpointSummary("Lists the watched players.")]
		[ProducesResponseType<WatchlistResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/admin/watchlist")]
		public async Task<IActionResult> List()
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			return RestResults.Ok(await WatchlistActions.ListAsync(db, HttpContext.RequestAborted));
		}

		[EndpointSummary("Lists the reports, sanctions and sign-ins of the watched players since each watch began, newest first.")]
		[EndpointDescription("before (an ISO 8601 time) pages back, 50 events a page. Sign-ins need players.inspect and write an inspection audit row per player.")]
		[ProducesResponseType<WatchFeedResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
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
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			bool signIns = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded;
			return RestResults.Ok(await WatchlistActions.FeedAsync(db, CallerActors.Of(User), until, signIns, HttpContext.RequestAborted));
		}

		[EndpointSummary("Reads whether a player is watched, with the reason.")]
		[ProducesResponseType<WatchView>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/watch")]
		public async Task<IActionResult> Get(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			PlayerWatch? watch = await Database.PlayerWatches.Get(db, userID, HttpContext.RequestAborted);
			if (watch == null)
			{
				return RestResults.NotFound("watch");
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new HashSet<long> { watch.UserID, watch.AddedByID });
			return RestResults.Ok(new WatchView
			{
				Player = RealtimeMembers.Of(watch.UserID, names), AddedBy = RealtimeMembers.Of(watch.AddedByID, names), Reason = watch.Reason, CreatedAt = DateTime.SpecifyKind(watch.CreatedAt, DateTimeKind.Utc)
			});
		}

		[EndpointSummary("Watches a player, or changes the reason of a watch.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(WatchRequest))]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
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
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			await Database.PlayerWatches.Watch(db, CallerActors.Of(User), userID, Me!.Value, reason!, DateTime.UtcNow);
			return NoContent();
		}

		[EndpointSummary("Stops watching a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/watch")]
		public async Task<IActionResult> Unwatch(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			return await Database.PlayerWatches.Unwatch(db, CallerActors.Of(User), userID, DateTime.UtcNow) ? NoContent() : RestResults.NotFound("watch");
		}
	}
}
