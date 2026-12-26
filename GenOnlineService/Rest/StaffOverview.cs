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

	public static class StaffOverview
	{
		public const int RecentCount = 5;

		// playersOnline and lobbiesOpen are this process's live counts, the rest comes from the database.
		// Matches today are the ones finished since 00:00 UTC, the day of the faction numbers of /api/v1/stats/global,
		// counted on the finished_at index rather than a scan of every match ever started.
		public static async Task<StaffOverviewResponse> GetAsync(IDbContextFactory<AppDbContext> dbFactory, int playersOnline, int lobbiesOpen, IReadOnlyCollection<string> kinds, long me, DateTime utcNow, bool appeals, CancellationToken cancellationToken = default, bool recentSanctions = true)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			int matchesToday = await db.Matches.AsNoTracking().CountAsync(m => m.FinishedAt != null && m.FinishedAt >= dayStart, cancellationToken);
			int openAppeals = appeals ? await db.Appeals.AsNoTracking().CountAsync(a => a.Status == AppealStatuses.Open, cancellationToken) : 0;

			Dictionary<long, Database.CaseQueueEntry> queue = await Database.Cases.Queue(db, kinds, cancellationToken);
			List<StaffOverviewQueue> waiting = kinds.Select(kind => new StaffOverviewQueue { Kind = kind, Waiting = queue.Values.Sum(e => e.Waiting.GetValueOrDefault(kind)) }).ToList();
			(_, CasesResponse next) = await CaseActions.QueueAsync(db, kinds, me, "all", 0, RecentCount, cancellationToken);

			// the primary key orders by creation without an index on created_at
			// only for staff who read players' records (PermissionGroups.PlayerRecords)
			List<Sanction> sanctions = recentSanctions ? await db.Sanctions.AsNoTracking().OrderByDescending(s => s.ID).Take(RecentCount).ToListAsync(cancellationToken) : [];

			HashSet<long> userIDs = sanctions.Select(s => s.UserID)
				.Concat(sanctions.Where(s => s.CreatedByID != null).Select(s => s.CreatedByID!.Value))
				.ToHashSet();
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, userIDs);

			return new StaffOverviewResponse
			{
				PlayersOnline = playersOnline,
				LobbiesOpen = lobbiesOpen,
				MatchesToday = matchesToday,
				PlayersToReview = queue.Count,
				Waiting = waiting,
				OpenAppeals = openAppeals,
				NextCases = next.Cases,
				RecentSanctions = sanctions.Select(s => new StaffOverviewSanction
				{
					Id = s.ID,
					Type = s.Type,
					Player = RealtimeMembers.StaffOf(s.UserID, names),
					Reason = String.IsNullOrEmpty(s.Reason) ? null : s.Reason,
					CreatedAt = s.CreatedAt,
					ExpiresAt = s.Type is SanctionTypes.Kick or SanctionTypes.Warn ? null : s.ExpiresAt,
					LiftedAt = s.LiftedAt,
					CreatedBy = s.CreatedByID is long creator ? RealtimeMembers.StaffOf(creator, names) : null,
					// a kick or a warning ends as it starts, so it is never active
					Active = s.Type is not (SanctionTypes.Kick or SanctionTypes.Warn) && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > utcNow)
				}).ToList()
			};
		}
	}

	// Any staff permission; the anti-cheat and rule match numbers need anticheat.review, as in the inbox. A cookie answer is never cached (ApiAuthentication)
	[ApiController]
	[Authorize]
	public sealed class StaffOverviewController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;
		private readonly SessionRegistry m_sessions;

		public StaffOverviewController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization, SessionRegistry sessions)
		{
			m_sessions = sessions;
			m_dbFactory = dbFactory;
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
			return RestResults.Ok(await StaffOverview.GetAsync(m_dbFactory, m_sessions.GetNumberOfUsersOnline(), lobbies, kinds, RealtimeClaims.UserID(User), DateTime.UtcNow, appeals, HttpContext.RequestAborted, records));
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
				await StaffCounts.StreamAsync(m_dbFactory, scope, Response, TimeProvider.System, StaffCounts.Duration, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}
	}
}
