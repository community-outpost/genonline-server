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
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	public static class RestCodes
	{
		public const string Unauthorized = "unauthorized";
		public const string ServiceUnavailable = "service.unavailable";

		// No permission ticket signing key is configured
		public const string PermissionTicketUnavailable = "permission_ticket.unavailable";
		public const string SessionGameRequired = "session.game_required";
		public const string LinkedAccountInvalidProof = "linked_account.invalid_proof";
		public const string LinkedAccountMismatch = "linked_account.mismatch";
		public const string LinkedAccountInUse = "linked_account.in_use";
		public const string LinkedAccountLocked = "linked_account.locked";
		public const string TokenLimitReached = "token.limit_reached";
		public const string Conflict = "conflict";
		public const string MethodNotAllowed = "method_not_allowed";

		// A file or list over its limit, with the field and the limit
		public const string TooLarge = "payload_too_large";

		// Appeals: the sanction cannot be appealed (a kick, one of a provider, or ended over 30 days ago), the sanction has an appeal
		// already, the appeal is decided already
		public const string AppealNotAllowed = "appeal.not_allowed";
		public const string AppealExists = "appeal.exists";
		public const string AppealDecided = "appeal.decided";

		public const string RoleRank = "roles.rank";
		public const string DiscordBotInUse = "discord_bot.in_use";

		// A role held only through a sign-in provider, which follows that provider's sign-ins
		public const string RoleUpstream = "roles.upstream";

		// Role definitions: a role with that name exists, two roles would share a position, a permission the caller does not hold,
		// owner (never editable) and a built-in role (never deleted)
		public const string RoleExists = "roles.exists";
		public const string RolePositionTaken = "roles.position_taken";
		public const string RolePermissionNotHeld = "roles.permission_not_held";
		public const string RoleLocked = "roles.locked";

		// A change to the owner role would drop a permission the owner role must keep
		public const string RolePermissionProtected = "roles.permission_protected";
		// an unranked role may not carry a permission that acts on a player
		public const string RolePermissionNeedsRank = "roles.permission_needs_rank";
		public const string RoleBuiltIn = "roles.builtin";
	}

	public static class PlayerTags
	{
		public static string? Of(int nameTag) => nameTag > 0 ? Database.DisplayNames.FormatTag(nameTag) : null;
	}

	// Answers with the single error body; codes not listed here keep the status of ApiResults.StatusOf
	public static class RestResults
	{
		private static readonly Dictionary<string, int> s_statuses = new Dictionary<string, int>(StringComparer.Ordinal)
		{
			[RestCodes.Unauthorized] = StatusCodes.Status401Unauthorized,
			[RestCodes.ServiceUnavailable] = StatusCodes.Status503ServiceUnavailable,
			[RestCodes.PermissionTicketUnavailable] = StatusCodes.Status503ServiceUnavailable,
			[RestCodes.SessionGameRequired] = StatusCodes.Status403Forbidden,
			[RestCodes.LinkedAccountMismatch] = StatusCodes.Status403Forbidden,
			[RestCodes.LinkedAccountInUse] = StatusCodes.Status409Conflict,
			[RestCodes.LinkedAccountLocked] = StatusCodes.Status409Conflict,
			[RestCodes.Conflict] = StatusCodes.Status409Conflict,
			[MatchFeedCodes.InvalidCursor] = StatusCodes.Status400BadRequest,
			[MatchFeedCodes.InvalidParameter] = StatusCodes.Status400BadRequest,
			[MatchFeedCodes.UnknownParameter] = StatusCodes.Status400BadRequest,
			[MatchFeedCodes.FilterRequiresPlayer] = StatusCodes.Status400BadRequest,
			[MatchFeedCodes.FilterRequiresGame] = StatusCodes.Status400BadRequest,
			[RestCodes.MethodNotAllowed] = StatusCodes.Status405MethodNotAllowed,
			[RestCodes.TooLarge] = StatusCodes.Status413PayloadTooLarge,
			[RestCodes.AppealExists] = StatusCodes.Status409Conflict,
			[RestCodes.AppealDecided] = StatusCodes.Status409Conflict,
			[RestCodes.RoleRank] = StatusCodes.Status403Forbidden,
			[RestCodes.DiscordBotInUse] = StatusCodes.Status409Conflict,
			[RestCodes.RoleUpstream] = StatusCodes.Status409Conflict,
			[RestCodes.RoleExists] = StatusCodes.Status409Conflict,
			[RestCodes.RolePositionTaken] = StatusCodes.Status409Conflict,
			[RestCodes.RolePermissionNotHeld] = StatusCodes.Status403Forbidden,
			[RestCodes.RoleLocked] = StatusCodes.Status403Forbidden,
			[RestCodes.RolePermissionProtected] = StatusCodes.Status403Forbidden,
			[RestCodes.RoleBuiltIn] = StatusCodes.Status403Forbidden,
			[GenOnlineService.Flags.FlagCodes.Stale] = StatusCodes.Status409Conflict,
			[GenOnlineService.Flags.FlagCodes.Exists] = StatusCodes.Status409Conflict,
			[GenOnlineService.Playlists.PlaylistCodes.LastEnabled] = StatusCodes.Status409Conflict,
		};

		public static int StatusOf(string code) => s_statuses.TryGetValue(code, out int status) ? status : ApiResults.StatusOf(code);

		public static IActionResult Fail(Failure failure) => new JsonResult(ApiResults.BodyOf(failure), ApiResults.Json) { StatusCode = StatusOf(failure.Code) };

		public static IActionResult Fail(string code, object? parameters = null) => Fail(Result.Fail(code, parameters));

		public static IActionResult Ok<T>(T body) where T : class => ApiResults.Ok(body);

		public static IActionResult Created<T>(T body) where T : class => new JsonResult(body, ApiResults.Json) { StatusCode = StatusCodes.Status201Created };

		public static IActionResult NotFound(string what) => Fail(Result.NotFound(what));

		public static IActionResult Invalid(string field) => Fail(Result.Invalid(field));

		public static Task WriteAsync(HttpContext context, string code, object parameters)
		{
			context.Response.StatusCode = StatusOf(code);
			return context.Response.WriteAsJsonAsync(new ApiError { Error = code, Params = parameters }, ApiResults.Json);
		}

		public static bool IsRestPath(PathString path) => path.StartsWithSegments("/api") || path.StartsWithSegments("/-");
	}

	public readonly record struct OffsetPage(int Page, int PerPage)
	{
		public const int DefaultPerPage = 20;
		public const int MaxPerPage = 100;

		public int Skip => (Page - 1) * PerPage;
	}

	public static class Paging
	{
		// Keeps (page - 1) * per_page inside an int for Skip
		public static int MaxPage(int maxPerPage = OffsetPage.MaxPerPage) => int.MaxValue / maxPerPage;

		// A route that allows some callers a larger page passes its own cap
		public static (OffsetPage Page, Failure? Failure) ReadOffset(HttpRequest request, int maxPerPage = OffsetPage.MaxPerPage)
		{
			int page = 1;
			int perPage = OffsetPage.DefaultPerPage;
			if (request.Query.TryGetValue("page", out var pageText) && (!int.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1 || page > MaxPage(maxPerPage)))
			{
				return (default, Result.Invalid("page"));
			}
			if (request.Query.TryGetValue("per_page", out var perPageText) && (!int.TryParse(perPageText, NumberStyles.None, CultureInfo.InvariantCulture, out perPage) || perPage < 1 || perPage > maxPerPage))
			{
				return (default, Result.Invalid("per_page"));
			}
			return (new OffsetPage(page, perPage), null);
		}

		public static void WriteOffsetHeaders(HttpContext context, OffsetPage page, long total)
		{
			IHeaderDictionary headers = context.Response.Headers;
			headers["X-Total"] = total.ToString(CultureInfo.InvariantCulture);
			headers["X-Page"] = page.Page.ToString(CultureInfo.InvariantCulture);
			headers["X-Per-Page"] = page.PerPage.ToString(CultureInfo.InvariantCulture);
			bool hasNext = (long)page.Page * page.PerPage < total;
			headers["X-Next-Page"] = hasNext ? (page.Page + 1).ToString(CultureInfo.InvariantCulture) : "";
			if (hasNext)
			{
				headers["Link"] = $"<{LinkTo(context.Request, "page", (page.Page + 1).ToString(CultureInfo.InvariantCulture))}>; rel=\"next\"";
			}
		}

		// A list too long to count (as GitLab past 10,000 rows): the same headers without X-Total, the next page from a look ahead
		public static void WriteOffsetHeaders(HttpContext context, OffsetPage page, bool hasNext)
		{
			IHeaderDictionary headers = context.Response.Headers;
			headers["X-Page"] = page.Page.ToString(CultureInfo.InvariantCulture);
			headers["X-Per-Page"] = page.PerPage.ToString(CultureInfo.InvariantCulture);
			headers["X-Next-Page"] = hasNext ? (page.Page + 1).ToString(CultureInfo.InvariantCulture) : "";
			if (hasNext)
			{
				headers["Link"] = $"<{LinkTo(context.Request, "page", (page.Page + 1).ToString(CultureInfo.InvariantCulture))}>; rel=\"next\"";
			}
		}

		// Keyset pages only link forward: the next page continues after the last id of this one
		public static void WriteKeysetNext(HttpContext context, string parameter, long? nextValue)
		{
			if (nextValue != null)
			{
				context.Response.Headers["Link"] = $"<{LinkTo(context.Request, parameter, nextValue.Value.ToString(CultureInfo.InvariantCulture))}>; rel=\"next\"";
			}
		}

		// A cursor page links each way with only its cursor and per_page, since the cursor carries the sort and the filters
		public static void WriteCursorLinks(HttpContext context, string? next, string? prev, int perPage)
		{
			HttpRequest request = context.Request;
			List<string> links = new();
			foreach ((string? cursor, string rel) in new[] { (next, "next"), (prev, "prev") })
			{
				if (cursor != null)
				{
					Dictionary<string, string?> query = new() { ["cursor"] = cursor, ["per_page"] = perPage.ToString(CultureInfo.InvariantCulture) };
					links.Add($"<{Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(request.PathBase + request.Path, query)}>; rel=\"{rel}\"");
				}
			}
			if (links.Count > 0)
			{
				context.Response.Headers["Link"] = String.Join(", ", links);
			}
		}

		private static string LinkTo(HttpRequest request, string parameter, string value)
		{
			// The argument keeps its place in the query, a new one goes last
			List<KeyValuePair<string, string?>> query = request.Query.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Key == parameter ? value : pair.Value.ToString())).ToList();
			if (!request.Query.ContainsKey(parameter))
			{
				query.Add(new KeyValuePair<string, string?>(parameter, value));
			}
			return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(request.PathBase + request.Path, query);
		}
	}

	public static class SettingKeys
	{
		public const string Motd = "motd";
		// The message a staff member staged, players see it only after it is published, and it is no editable key of its own
		public const string MotdDraft = "motd_draft";

		public static readonly IReadOnlyList<string> Editable = [Motd];
	}

	public static class RestSetup
	{
		public static IActionResult InvalidModelState(ActionContext context)
		{
			string field = context.ModelState.Where(pair => pair.Value?.ValidationState == ModelValidationState.Invalid).Select(pair => pair.Key).FirstOrDefault() ?? "body";
			field = field.StartsWith("$.", StringComparison.Ordinal) ? field.Substring(2) : field;
			return RestResults.Invalid(field.Length == 0 ? "body" : JsonNamingPolicy.SnakeCaseLower.ConvertName(field));
		}

		// An empty 404 or 405 on /api and /-/ (no route, or a route without that method) gets the single error body
		public static async Task StatusBodies(HttpContext context, Func<Task> next)
		{
			await next();
			if (context.Response.HasStarted || context.Response.ContentType != null || !RestResults.IsRestPath(context.Request.Path))
			{
				return;
			}
			if (context.Response.StatusCode == StatusCodes.Status404NotFound)
			{
				await RestResults.WriteAsync(context, ErrorCodes.NotFound, new { What = "route" });
			}
			else if (context.Response.StatusCode == StatusCodes.Status405MethodNotAllowed)
			{
				await RestResults.WriteAsync(context, RestCodes.MethodNotAllowed, Empty.Instance);
			}
		}
	}
}
