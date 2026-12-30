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

using GenOnlineService.Contracts;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The numbers of the staff overview page and of the portal sidebar
	public sealed class StaffOverviewService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, CaseService cases, CaseRepository caseRows, AppealRepository appealRows, SanctionRepository sanctionRows, StaffNoticeRepository noticeRows, DisplayNameRepository nameRows, StaffWebChatService webChat, MatchRepository matchRows)
	{
		public const int RecentCount = 5;

		// playersOnline and lobbiesOpen are this process's live counts, the rest comes from the database.
		// Matches today are the ones finished since 00:00 UTC, the day of the faction numbers of /api/v1/stats/global,
		// counted on the finished_at index rather than a scan of every match ever started.
		public async Task<StaffOverviewResponse> GetAsync(int playersOnline, int lobbiesOpen, IReadOnlyCollection<string> kinds, long me, DateTime utcNow, bool appeals, CancellationToken cancellationToken = default, bool recentSanctions = true)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			DateTime dayStart = DateTime.SpecifyKind(utcNow.Date, DateTimeKind.Utc);
			int matchesToday = await matchRows.FinishedSince(db, dayStart, cancellationToken);
			int openAppeals = appeals ? await appealRows.Count(db, AppealStatuses.Open, cancellationToken) : 0;

			Dictionary<long, Database.CaseQueueEntry> queue = await caseRows.Queue(db, kinds, cancellationToken);
			List<StaffOverviewQueue> waiting = kinds.Select(kind => new StaffOverviewQueue { Kind = kind, Waiting = queue.Values.Sum(e => e.Waiting.GetValueOrDefault(kind)) }).ToList();
			(_, CasesResponse next) = await cases.QueueAsync(db, kinds, me, "all", 0, RecentCount, cancellationToken);

			// only for staff who read players' records (PermissionGroups.PlayerRecords)
			List<Sanction> sanctions = recentSanctions ? await sanctionRows.Newest(db, RecentCount, cancellationToken) : [];

			HashSet<long> userIDs = sanctions.Select(s => s.UserID)
				.Concat(sanctions.Where(s => s.CreatedByID != null).Select(s => s.CreatedByID!.Value))
				.ToHashSet();
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, userIDs);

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

		public async Task<StaffLiveCounts> CountsAsync(AppDbContext db, StaffCountsScope scope, CancellationToken cancellationToken)
		{
			return new StaffLiveCounts
			{
				PlayersToReview = await caseRows.WaitingPlayers(db, scope.Kinds, cancellationToken),
				OpenAppeals = scope.Appeals ? await appealRows.Count(db, AppealStatuses.Open, cancellationToken) : 0,
				Escalated = scope.Senior ? await caseRows.Escalated(db, cancellationToken) : 0,
				UnseenNotices = await noticeRows.Unseen(db, scope.Me, cancellationToken),
				UnreadChat = await webChat.UnreadAsync(db, scope.Me, cancellationToken)
			};
		}

		public async Task StreamCountsAsync(StaffCountsScope scope, HttpResponse response, TimeProvider time, TimeSpan duration, CancellationToken cancellationToken)
		{
			response.ContentType = "text/event-stream";
			response.Headers.CacheControl = "no-cache";
			response.Headers["X-Accel-Buffering"] = "no";

			DateTime end = time.GetUtcNow().UtcDateTime + duration;
			StaffLiveCounts? last = null;
			IReadOnlySet<string> permissions = staffRoles.PermissionsOf(scope.Me).ToHashSet();
			while (true)
			{
				// a changed role ends the stream, and the next one is opened with the new permissions or refused
				if (!permissions.SetEquals(staffRoles.PermissionsOf(scope.Me)))
				{
					return;
				}
				StaffLiveCounts counts;
				await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
				{
					counts = await CountsAsync(db, scope, cancellationToken);
				}
				await response.WriteAsync(counts == last ? ": ping\n\n" : StaffCounts.EventOf(counts), cancellationToken);
				await response.Body.FlushAsync(cancellationToken);
				last = counts;
				if (time.GetUtcNow().UtcDateTime + StaffCounts.Poll >= end)
				{
					return;
				}
				await Task.Delay(StaffCounts.Poll, time, cancellationToken);
			}
		}
	}
}
