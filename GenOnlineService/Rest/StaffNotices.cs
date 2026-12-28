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
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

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

	// Only the caller's own notices are read, so a player without notices gets an empty list
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class StaffNoticesController : ControllerBase
	{
		private readonly StaffNoticeService m_notices;

		public StaffNoticesController(StaffNoticeService notices)
		{
			m_notices = notices;
		}

		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		[EndpointSummary("Lists the caller's staff notices, unseen first.")]
		[ProducesResponseType<StaffNoticesResponse>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/notices")]
		public async Task<IActionResult> List()
		{
			if (Me is not long me)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			return RestResults.Ok(await m_notices.ListAsync(me, HttpContext.RequestAborted));
		}

		[EndpointSummary("Marks every staff notice of the caller seen.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequireStaffArea]
		[HttpPost("~/api/v1/admin/notices/seen")]
		public async Task<IActionResult> Seen()
		{
			if (Me is not long me)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await m_notices.MarkSeenAsync(me, HttpContext.RequestAborted);
			return NoContent();
		}
	}
}
