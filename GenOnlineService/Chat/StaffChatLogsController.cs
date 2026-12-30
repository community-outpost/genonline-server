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
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;

namespace GenOnlineService.Rest
{
	[ApiController]
	[Authorize]
	public sealed class StaffChatLogsController : ControllerBase
	{
		private readonly ChatLogService m_logs;
		private readonly IAuthorizationService m_authorization;

		public StaffChatLogsController(ChatLogService logs, IAuthorizationService authorization)
		{
			m_logs = logs;
			m_authorization = authorization;
		}

		// ?conversation=channel:<id>|lobby:<id>|match:<id>&user_id=&from=&to=&before_id=&limit= (default 50, at most 200), newest first, keyset paged
		// by before_id, where no filter or a player alone spans the channel, lobby and match lines, direct and group messages are never readable and every read writes an audit row
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Reads the chat of public channels, lobbies and matches, newest first.")]
		[ProducesResponseType<PortalChatLogPage>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/chat")]
		public async Task<IActionResult> Read()
		{
			(ChatLogFilter? filter, Failure? failure) = StaffChatLogs.ReadFilter(Text("conversation"), Text("user_id"), Text("from"), Text("to"), Text("before_id"), Text("limit"));
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			return RestResults.Ok(await m_logs.ReadAsync(CallerActors.Of(User), filter!, HttpContext.RequestAborted));
		}

		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Lists the public channels and the lobbies and matches that chatted last, to pick a chat log.")]
		[ProducesResponseType<PortalChatConversations>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/chat/conversations")]
		public async Task<IActionResult> Conversations() =>
			RestResults.Ok(await m_logs.ConversationsAsync(HttpContext.RequestAborted));

		// The line comes back with its English translation, or without one when it is English already. 503 while translation is off or the translator fails
		// Case reviewers translate the chat lines of a report too
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs, PermissionGroups.Cases)]
		[EndpointSummary("Translates one public chat line to English and keeps the translation.")]
		[EndpointDescription("Without the chat log permission only a line a report holds as evidence is translated, otherwise the answer is 404. Each person may translate 30 lines a minute.")]
		[ProducesResponseType<PortalChatLogLine>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/chat/{id:long}/translate")]
		public async Task<IActionResult> Translate(long id)
		{
			bool full = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.ChatLogs))).Succeeded;
			// anticheat and rule hits hold no chat lines, so only the reports kind opens evidence
			if (!full && !await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.Moderate))
			{
				return RestResults.Fail(Result.NotFound("message"));
			}
			(PortalChatLogLine? line, Failure? failure) = await m_logs.TranslateAsync(CallerActors.Of(User), id, HttpContext.RequestAborted, !full);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(line!);
		}

		// ?conversation=&user_id=&after_id=, both filters optional, as server-sent events of the new lines oldest first, with one audit row per opened stream
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Streams new chat lines of public channels, lobbies and matches as server-sent events.")]
		[Produces("text/event-stream")]
		[HttpGet("~/api/v1/admin/chat/live")]
		public async Task<IActionResult> Live()
		{
			(ChatLogFilter? filter, Failure? failure) = StaffChatLogs.ReadFilter(Text("conversation"), Text("user_id"), null, null, null, null);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			long? after = null;
			if (Text("after_id") is string afterText)
			{
				if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
				{
					return RestResults.Fail(Result.Invalid("after_id"));
				}
				after = parsed;
			}
			try
			{
				await m_logs.StreamAsync(CallerActors.Of(User), filter!, after, Response, TimeProvider.System, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}

		private string? Text(string name) => StaffPlayerActions.First(Request.Query, name) is { Length: > 0 } text ? text : null;
	}
}
