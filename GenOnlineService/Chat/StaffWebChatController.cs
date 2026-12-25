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
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;

namespace GenOnlineService.Rest
{
	// For staff signed in to the portal only: these routes read and write private messages, so no API token and no service account reaches them
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class StaffWebChatController : ControllerBase
	{
		public const int TranslateMaxLength = 512;

		private readonly IAuthorizationService m_authorization;
		private readonly StaffWebChatService m_webChat;

		public StaffWebChatController(IAuthorizationService authorization, StaffWebChatService webChat)
		{
			m_authorization = authorization;
			m_webChat = webChat;
		}

		private static readonly Failure s_refused = Result.Forbidden(Permissions.ModerationKick);

		// The account of the signed-in staff member, 0 for everyone else
		private async Task<long> MeAsync() =>
			ApiAuthentication.IsSignInCookie(User) && RoleRules.AccountOf(CallerActors.Of(User)) is long me && await StaffAccess.InStaffAreaAsync(m_authorization, User) ? me : 0;

		[EndpointSummary("Lists the conversations of the staff web chat.")]
		[ProducesResponseType<PortalWebChatRooms>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/rooms")]
		public async Task<IActionResult> Rooms() =>
			await MeAsync() is long me and > 0 ? RestResults.Ok(await m_webChat.RoomsAsync(me, DateTime.UtcNow, HttpContext.RequestAborted)) : RestResults.Fail(s_refused);

		// ?conversation=channel:<id>|group:<id>|dm:<user id>|lobby:<id>|match:<id> or ?user_id=, with before_id and limit
		[EndpointSummary("Reads one conversation of the staff web chat, newest first.")]
		[ProducesResponseType<PortalWebChatPage>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/messages")]
		public async Task<IActionResult> Messages()
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			(PortalWebChatPage? page, Failure? failure) = await m_webChat.HistoryAsync(CallerActors.Of(User), me, Text("conversation"), Text("user_id"), Text("before_id"), Text("limit"), HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(page!);
		}

		[EndpointSummary("Sends a line to a public room, a group or a player from the staff web chat.")]
		[ProducesResponseType<PortalWebChatSent>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/messages")]
		public async Task<IActionResult> Send([FromBody] PortalWebChatSend? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			Result<SendMessageData> sent = await m_webChat.SendAsync(me, body);
			return sent.Ok ? RestResults.Ok(new PortalWebChatSent { MessageId = sent.Data!.MessageId }) : RestResults.Fail(sent.Code!, sent.Params);
		}

		[EndpointSummary("Marks a direct or group conversation read for the caller up to one of its lines.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/read")]
		public async Task<IActionResult> Read([FromBody] PortalWebChatRead? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			return await m_webChat.ReadAsync(me, body?.Conversation, body?.MessageId ?? 0) is Failure failure ? RestResults.Fail(failure) : NoContent();
		}

		[EndpointSummary("Translates one line the caller may read to English.")]
		[ProducesResponseType<PortalWebChatLine>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/messages/{id:long}/translate")]
		public async Task<IActionResult> TranslateLine(long id)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			(PortalWebChatLine? line, Failure? failure) = await m_webChat.TranslateAsync(CallerActors.Of(User), me, id, HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(line!);
		}

		[EndpointSummary("Translates a line the caller is about to send with the configured translator. No chat line is stored or sent.")]
		[ProducesResponseType<PortalWebChatTranslation>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/webchat/translate")]
		public async Task<IActionResult> Translate([FromBody] PortalWebChatTranslate? body)
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			string text = body?.Text?.Trim() ?? String.Empty;
			if (text.Length is 0 or > TranslateMaxLength)
			{
				return RestResults.Invalid("text");
			}
			if (body!.Target == null || !PortalWebChatLanguages.All.Any(l => l.Code == body.Target))
			{
				return RestResults.Invalid("target");
			}
			(string? translated, Failure? failure) = await m_webChat.DraftAsync(me, text, body.Target, HttpContext.RequestAborted);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(new PortalWebChatTranslation { Text = translated ?? text });
		}

		[EndpointSummary("Lists the connected players for the staff web chat, with the lobby or match they are in.")]
		[ProducesResponseType<PortalWebChatOnline>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/online")]
		public async Task<IActionResult> Online() =>
			await MeAsync() is long me and > 0 ? RestResults.Ok(await m_webChat.OnlineAsync(me, HttpContext.RequestAborted)) : RestResults.Fail(s_refused);

		[EndpointSummary("Streams the new lines of the staff web chat as server-sent events.")]
		[Produces("text/event-stream")]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/webchat/live")]
		public async Task<IActionResult> Live()
		{
			if (await MeAsync() is not (long me and > 0))
			{
				return RestResults.Fail(s_refused);
			}
			long? after = null;
			if (Text("after_id") is string afterText)
			{
				if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
				{
					return RestResults.Invalid("after_id");
				}
				after = parsed;
			}
			// how long the page heard nothing, as a duration, so its clock does not matter
			TimeSpan away = TimeSpan.Zero;
			if (Text("away_s") is string awayText)
			{
				if (!long.TryParse(awayText, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
				{
					return RestResults.Invalid("away_s");
				}
				away = TimeSpan.FromSeconds(Math.Min(seconds, (long)StaffWebChatService.AwayMax.TotalSeconds));
			}
			try
			{
				await m_webChat.StreamAsync(CallerActors.Of(User), me, after, away, Response, TimeProvider.System, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}

		private string? Text(string name) => StaffPlayerActions.First(Request.Query, name) is { Length: > 0 } text ? text : null;
	}
}
