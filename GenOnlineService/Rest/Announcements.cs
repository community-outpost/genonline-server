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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	[ApiFixture("post-announcements.request")]
	public sealed record AnnouncementRequest
	{
		public string? Message { get; init; }
	}

	[ApiFixture("post-announcements.response")]
	public sealed record AnnouncementResponse
	{
		public int DeliveredTo { get; init; }
	}

	public sealed class AnnouncementService
	{
		public const int MaximumLength = 512;

		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IBroadcastNotices m_notices;

		public AnnouncementService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, IBroadcastNotices notices)
		{
			m_audit = audit;
			m_dbFactory = dbFactory;
			m_notices = notices;
		}

		// A failed audit write throws and stops the broadcast
		public async Task<Result<AnnouncementResponse>> SendAsync(Database.ModerationActor actor, string? message)
		{
			string text = message?.Trim() ?? String.Empty;
			if (text.Length == 0 || text.Length > MaximumLength)
			{
				return Result.Invalid("message");
			}

			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				await m_audit.AddAuditEntry(db, actor, ModerationActions.Announcement, AuditTargetKinds.Announcement, null, null, new { message = text });
			}
			return Result.Success(new AnnouncementResponse { DeliveredTo = m_notices.Announce(text) });
		}
	}

	[ApiController]
	[RequirePermission(Permissions.AnnouncementsSend)]
	public sealed class AnnouncementsController : ControllerBase
	{
		private readonly AnnouncementService m_announcements;

		public AnnouncementsController(AnnouncementService announcements)
		{
			m_announcements = announcements;
		}

		[AllowSignInCookie]
		[EndpointSummary("Sends an announcement to every connected player.")]
		[ProducesResponseType<AnnouncementResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/announcements")]
		public async Task<IActionResult> Post([FromBody] AnnouncementRequest? body)
		{
			Result<AnnouncementResponse> sent = await m_announcements.SendAsync(CallerActors.Of(User), body?.Message);
			return sent.Ok ? RestResults.Ok(sent.Data!) : RestResults.Fail(new Failure(sent.Code!, sent.Params!));
		}
	}
}
