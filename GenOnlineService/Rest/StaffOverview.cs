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
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record StaffOverviewQueue
	{
		public string Kind { get; init; } = "";
		public int Waiting { get; init; }
	}

	public sealed record StaffOverviewSanction
	{
		public long Id { get; init; }
		public string Type { get; init; } = "";
		public Member Player { get; init; } = new Member();
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime? LiftedAt { get; init; }
		public Member? CreatedBy { get; init; }
		public bool Active { get; init; }
	}

	public sealed record StaffOverviewResponse
	{
		public int PlayersOnline { get; init; }
		public int LobbiesOpen { get; init; }
		public int MatchesToday { get; init; }

		public int PlayersToReview { get; init; }
		public IReadOnlyList<StaffOverviewQueue> Waiting { get; init; } = [];

		// zero for staff without appeals.review
		public int OpenAppeals { get; init; }

		public IReadOnlyList<CaseQueueRow> NextCases { get; init; } = [];
		public IReadOnlyList<StaffOverviewSanction> RecentSanctions { get; init; } = [];
	}

	// Any staff permission; the anti-cheat and rule match numbers need anticheat.review, as in the inbox. A cookie answer is never cached (ApiAuthentication)
	[ApiController]
	[Authorize]
	public sealed class StaffOverviewController : ControllerBase
	{
		private readonly StaffOverviewService m_overview;
		private readonly IAuthorizationService m_authorization;
		private readonly SessionRegistry m_sessions;

		public StaffOverviewController(StaffOverviewService overview, IAuthorizationService authorization, SessionRegistry sessions)
		{
			m_sessions = sessions;
			m_overview = overview;
			m_authorization = authorization;
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the counts of the staff overview page.")]
		[ProducesResponseType<StaffOverviewResponse>(StatusCodes.Status200OK)]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/overview")]
		public async Task<IActionResult> Get()
		{
			List<string> kinds = await CaseKindsAsync();
			int lobbies = HttpContext.RequestServices.GetService<LobbyManager>()?.GetNumLobbies() ?? 0;
			bool appeals = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AppealsReview))).Succeeded;
			bool records = await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.PlayerRecords);
			return RestResults.Ok(await m_overview.GetAsync(m_sessions.GetNumberOfUsersOnline(), lobbies, kinds, RealtimeClaims.UserID(User), DateTime.UtcNow, appeals, HttpContext.RequestAborted, records));
		}

		// The waiting case kinds the caller works, as the case queue counts them: none for staff who work no cases
		private async Task<List<string>> CaseKindsAsync()
		{
			List<string> kinds = [];
			if (await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.Moderate))
			{
				kinds.Add(CaseSignalKinds.Report);
			}
			if ((await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded)
			{
				kinds.AddRange(CaseSignalKinds.AntiCheat);
				kinds.Add(CaseSignalKinds.RuleMatch);
			}
			return kinds;
		}

		// One counts event when a number changes and a comment line otherwise, until the stream ends and the portal opens a new one
		[AllowSignInCookie]
		[EndpointSummary("Streams the sidebar counts of the staff portal as server-sent events.")]
		[EndpointDescription("Each counts event holds players_to_review, open_appeals, escalated and unseen_notices. The numbers are read every 15 seconds and sent when one changes.")]
		[Produces("text/event-stream")]
		[RequireStaffArea]
		[HttpGet("~/api/v1/admin/overview/live")]
		public async Task<IActionResult> Live()
		{
			// the unseen notices belong to a person, so a service account token is refused
			if (RoleRules.AccountOf(CallerActors.Of(User)) is not long me)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			List<string> kinds = await CaseKindsAsync();
			StaffCountsScope scope = new(me, kinds,
				(await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AppealsReview))).Succeeded,
				(await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.ModerationEscalations))).Succeeded);
			try
			{
				await m_overview.StreamCountsAsync(scope, Response, TimeProvider.System, StaffCounts.Duration, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}
	}
}
