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
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	public sealed record StaffNoticeView
	{
		public long Id { get; init; }
		public string Kind { get; init; } = "";
		public Member Player { get; init; } = new Member();
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? CaseId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Actor { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Note { get; init; }
		public DateTime CreatedAt { get; init; }
		public bool Seen { get; init; }
	}

	public sealed record StaffNoticesResponse
	{
		public int Unseen { get; init; }
		public IReadOnlyList<StaffNoticeView> Notices { get; init; } = [];
	}

	public static class StaffNoticeActions
	{
		public static async Task<StaffNoticesResponse> ListAsync(AppDbContext db, long me, CancellationToken cancellationToken)
		{
			List<StaffNotice> notices = await Database.StaffNotices.Recent(db, me, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, notices.SelectMany(n => new[] { n.PlayerID, n.ActorID ?? 0 }).Where(id => id > 0).ToHashSet());
			return new StaffNoticesResponse
			{
				Unseen = notices.Count(n => n.SeenAt == null),
				Notices = notices.Select(n => new StaffNoticeView
				{
					Id = n.ID,
					Kind = n.Kind,
					Player = RealtimeMembers.Of(n.PlayerID, names),
					CaseId = n.CaseID,
					Actor = n.ActorID is long actor ? RealtimeMembers.Of(actor, names) : null,
					Note = n.Note,
					CreatedAt = DateTime.SpecifyKind(n.CreatedAt, DateTimeKind.Utc),
					Seen = n.SeenAt != null
				}).ToArray()
			};
		}
	}

	// The case events of one staff member they took no part in, such as a claim another staff member took over. Only the
	// caller's own notices are read, so a player without notices simply gets an empty list
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class StaffNoticesController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		public StaffNoticesController(IDbContextFactory<AppDbContext> dbFactory)
		{
			m_dbFactory = dbFactory;
		}

		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		[EndpointSummary("Lists the caller's staff notices, unseen first.")]
		[ProducesResponseType<StaffNoticesResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
		[HttpGet("~/api/v1/admin/notices")]
		public async Task<IActionResult> List()
		{
			if (Me is not long me)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			return RestResults.Ok(await StaffNoticeActions.ListAsync(db, me, HttpContext.RequestAborted));
		}

		[EndpointSummary("Marks every staff notice of the caller seen.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
		[HttpPost("~/api/v1/admin/notices/seen")]
		public async Task<IActionResult> Seen()
		{
			if (Me is not long me)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			await Database.StaffNotices.MarkSeen(db, me, DateTime.UtcNow, HttpContext.RequestAborted);
			return NoContent();
		}
	}
}
