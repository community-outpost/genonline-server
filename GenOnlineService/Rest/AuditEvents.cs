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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	public sealed record AuditActor
	{
		public long Id { get; init; }
		public string? DisplayName { get; init; }
	}

	public sealed record AuditEvent
	{
		public long Id { get; init; }
		public string Action { get; init; } = "";
		public string ActorKind { get; init; } = "";

		// The stored label, such as "user:42", "cli" or "discord:123"
		public string ActorName { get; init; } = "";

		// Null for the CLI, service accounts and upstream providers
		public AuditActor? Actor { get; init; }

		public string TargetKind { get; init; } = "";
		public long? TargetId { get; init; }

		// With the current display name; null for every other target kind
		public AuditActor? Target { get; init; }
		public string? Reason { get; init; }
		public string Source { get; init; } = "";
		public JsonElement? Details { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	[ApiFixture("get-audit_events.response")]
	public sealed record AuditEventsResponse
	{
		public IReadOnlyList<AuditEvent> AuditEvents { get; init; } = [];
	}

	public sealed record AuditEventsQuery(long? ActorID, long? TargetID, string? Action, long? AfterID, int PerPage, string? TargetKind = null)
	{
		public const int MaximumActionLength = 64;
		public const int MaximumTargetKindLength = 32;
		public const int MaximumPlayerLength = 64;

		public string? Actor { get; init; }
		public string? Target { get; init; }
		public DateTime? From { get; init; }
		public DateTime? To { get; init; }

		public static (AuditEventsQuery? Query, Failure? Failure) Read(HttpRequest request)
		{
			(long? actorID, Failure? actorFailure) = ReadID(request, "actor_id");
			(long? targetID, Failure? targetFailure) = ReadID(request, "target_id");
			(long? afterID, Failure? afterFailure) = ReadID(request, "after_id");
			Failure? failure = actorFailure ?? targetFailure ?? afterFailure;
			if (failure != null)
			{
				return (null, failure);
			}

			(string? action, Failure? actionFailure) = ReadText(request, "action", MaximumActionLength);
			(string? targetKind, Failure? kindFailure) = ReadText(request, "target_kind", MaximumTargetKindLength);
			(string? actor, Failure? actorTextFailure) = ReadText(request, "actor", MaximumPlayerLength);
			(string? target, Failure? targetTextFailure) = ReadText(request, "target", MaximumPlayerLength);
			failure = actionFailure ?? kindFailure ?? actorTextFailure ?? targetTextFailure;
			if (failure != null)
			{
				return (null, failure);
			}

			(DateTime? from, bool fromValid) = StaffMatchActions.ReadTime(request.Query.TryGetValue("from", out var fromText) ? fromText.ToString() : null, endOfDay: false);
			if (!fromValid)
			{
				return (null, Result.Invalid("from"));
			}
			(DateTime? to, bool toValid) = StaffMatchActions.ReadTime(request.Query.TryGetValue("to", out var toText) ? toText.ToString() : null, endOfDay: true);
			if (!toValid)
			{
				return (null, Result.Invalid("to"));
			}

			int perPage = OffsetPage.DefaultPerPage;
			if (request.Query.TryGetValue("per_page", out var perPageText) && (!int.TryParse(perPageText, NumberStyles.None, CultureInfo.InvariantCulture, out perPage) || perPage < 1 || perPage > OffsetPage.MaxPerPage))
			{
				return (null, Result.Invalid("per_page"));
			}

			return (new AuditEventsQuery(actorID, targetID, action, afterID, perPage, targetKind) { Actor = actor?.Trim(), Target = target?.Trim(), From = from, To = to }, null);
		}

		private static (string? Value, Failure? Failure) ReadText(HttpRequest request, string name, int maximumLength)
		{
			if (!request.Query.TryGetValue(name, out var text))
			{
				return (null, null);
			}
			string value = text.ToString();
			return value.Length == 0 || value.Length > maximumLength ? (null, Result.Invalid(name)) : (value, null);
		}

		private static (long? Value, Failure? Failure) ReadID(HttpRequest request, string name)
		{
			if (!request.Query.TryGetValue(name, out var text))
			{
				return (null, null);
			}
			return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > 0 ? (value, null) : (null, Result.Invalid(name));
		}
	}

	[ApiController]
	[RequirePermission(Permissions.AuditRead)]
	public sealed class AuditEventsController : ControllerBase
	{
		private static readonly ILogger s_log = AppLog.For(typeof(AuditEventsController));

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public AuditEventsController(IDbContextFactory<AppDbContext> dbFactory)
		{
			m_dbFactory = dbFactory;
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists audit log entries, newest first.")]
		[ProducesResponseType<AuditEventsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/audit_events")]
		public async Task<IActionResult> List()
		{
			(AuditEventsQuery? query, Failure? failure) = AuditEventsQuery.Read(Request);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			OffsetPage? page = null;
			if (Request.Query.ContainsKey("page"))
			{
				(OffsetPage offset, Failure? badPage) = Paging.ReadOffset(Request);
				if (badPage != null || offset.Skip >= MaximumOffsetRows)
				{
					return RestResults.Fail(badPage ?? Result.Invalid("page"));
				}
				page = offset;
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();

			// a player named by text: every account of that name, or of that name and tag; a name of nobody lists nothing
			List<long>? actors = query!.Actor == null ? null : await Database.StaffMatchLists.PlayersNamed(db, query.Actor);
			List<long>? targets = query.Target == null ? null : await Database.StaffMatchLists.PlayersNamed(db, query.Target);
			int limit = page is OffsetPage wanted ? wanted.Skip + wanted.PerPage + 1 : query.PerPage;
			List<AuditLogEntry> rows = actors is { Count: 0 } || targets is { Count: 0 } ? []
				: await Database.Moderation.GetAuditEvents(db, query.ActorID, query.TargetID, query.Action, query.AfterID, limit, query.TargetKind,
					new Database.Moderation.AuditFilter(actors, targets, query.From, query.To));
			bool hasNext = false;
			if (page is OffsetPage shown)
			{
				(rows, hasNext) = Slice(rows, shown);
			}

			List<long> userIDs = rows.Where(IsUserActor).Select(r => r.ActorID!.Value)
				.Concat(rows.Where(IsUserTarget).Select(r => r.TargetID!.Value))
				.Distinct().ToList();
			Dictionary<long, string> names = await db.Users.AsNoTracking()
				.Where(u => userIDs.Contains(u.ID))
				.Select(u => new { u.ID, u.Username })
				.ToDictionaryAsync(u => u.ID, u => u.Username);

			List<AuditEvent> events = rows.Select(r => new AuditEvent
			{
				Id = r.ID,
				Action = r.Action,
				ActorKind = r.ActorKind,
				ActorName = r.Actor,
				Actor = IsUserActor(r) ? new AuditActor { Id = r.ActorID!.Value, DisplayName = names.GetValueOrDefault(r.ActorID!.Value) } : null,
				TargetKind = r.TargetKind,
				TargetId = r.TargetID,
				Target = IsUserTarget(r) ? new AuditActor { Id = r.TargetID!.Value, DisplayName = names.GetValueOrDefault(r.TargetID!.Value) } : null,
				Reason = r.Reason,
				Source = r.Source,
				Details = ParseDetails(r),
				CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc)
			}).ToList();

			if (page is OffsetPage current)
			{
				Paging.WriteOffsetHeaders(HttpContext, current, hasNext);
			}
			else
			{
				Paging.WriteKeysetNext(HttpContext, "after_id", rows.Count == query.PerPage ? rows[^1].ID : null);
			}
			return RestResults.Ok(new AuditEventsResponse { AuditEvents = events });
		}

		// shortcut: an offset page reads every row before it and goes uncounted, so offset pages stop at this many rows until the database layer can count and skip
		public const int MaximumOffsetRows = 10000;

		// Rows holds the newest Skip + PerPage + 1 rows, and the extra row only says that a next page exists
		public static (List<AuditLogEntry> Rows, bool HasNext) Slice(List<AuditLogEntry> rows, OffsetPage page)
		{
			List<AuditLogEntry> shown = rows.Skip(page.Skip).Take(page.PerPage).ToList();
			bool hasNext = rows.Count > page.Skip + page.PerPage && page.Skip + page.PerPage < MaximumOffsetRows;
			return (shown, hasNext);
		}

		// The CLI and Discord store the account they acted for, a service account stores its own id
		private static bool IsUserActor(AuditLogEntry row) => row.ActorID != null && row.ActorKind != AuditActorKinds.ServiceAccount && row.ActorKind != AuditActorKinds.Upstream;

		private static bool IsUserTarget(AuditLogEntry row) => row.TargetID != null && row.TargetKind == AuditTargetKinds.User;

		// Rows hold ids, names and settings, never chat text or credentials, so details pass through as stored
		private static JsonElement? ParseDetails(AuditLogEntry row)
		{
			if (row.Details == null)
			{
				return null;
			}

			try
			{
				using JsonDocument document = JsonDocument.Parse(row.Details);
				return document.RootElement.Clone();
			}
			catch (JsonException ex)
			{
				s_log.LogWarning(ex, "Audit row {AuditId} has details that are not JSON", row.ID);
				return null;
			}
		}
	}
}
