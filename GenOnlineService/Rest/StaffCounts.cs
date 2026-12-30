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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	public sealed record StaffLiveCounts
	{
		public int PlayersToReview { get; init; }
		// zero without appeals.review
		public int OpenAppeals { get; init; }
		// zero without moderation.escalations
		public int Escalated { get; init; }
		public int UnseenNotices { get; init; }
		// Unread lines in the direct messages and staff groups of the caller
		public int UnreadChat { get; init; }
	}

	public sealed record StaffCountsScope(long Me, IReadOnlyCollection<string> Kinds, bool Appeals, bool Senior);

	// The sidebar counts of one staff member as server-sent events, read from the database so that every service copy sees the same numbers
	public static class StaffCounts
	{
		public static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);
		public static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);

		public static async Task<StaffLiveCounts> ReadAsync(AppDbContext db, StaffWebChatService webChat, StaffCountsScope scope, CancellationToken cancellationToken)
		{
			return new StaffLiveCounts
			{
				PlayersToReview = await Database.Cases.WaitingPlayers(db, scope.Kinds, cancellationToken),
				OpenAppeals = scope.Appeals ? await Database.Appeals.Count(db, AppealStatuses.Open, cancellationToken) : 0,
				Escalated = scope.Senior ? await Database.Cases.Escalated(db, cancellationToken) : 0,
				UnseenNotices = await Database.StaffNotices.Unseen(db, scope.Me, cancellationToken),
				UnreadChat = await webChat.UnreadAsync(db, scope.Me, cancellationToken)
			};
		}

		public static string EventOf(StaffLiveCounts counts) => "event: counts\ndata: " + JsonSerializer.Serialize(counts, ApiResults.Json) + "\n\n";

		public static async Task StreamAsync(IDbContextFactory<AppDbContext> dbFactory, StaffWebChatService webChat, StaffCountsScope scope, HttpResponse response, TimeProvider time, TimeSpan duration, CancellationToken cancellationToken)
		{
			response.ContentType = "text/event-stream";
			response.Headers.CacheControl = "no-cache";
			response.Headers["X-Accel-Buffering"] = "no";

			DateTime end = time.GetUtcNow().UtcDateTime + duration;
			StaffLiveCounts? last = null;
			IReadOnlySet<string> permissions = StaffRoles.PermissionsOf(scope.Me).ToHashSet();
			while (true)
			{
				// a changed role ends the stream, and the next one is opened with the new permissions or refused
				if (!permissions.SetEquals(StaffRoles.PermissionsOf(scope.Me)))
				{
					return;
				}
				StaffLiveCounts counts;
				await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
				{
					counts = await ReadAsync(db, webChat, scope, cancellationToken);
				}
				await response.WriteAsync(counts == last ? ": ping\n\n" : EventOf(counts), cancellationToken);
				await response.Body.FlushAsync(cancellationToken);
				last = counts;
				if (time.GetUtcNow().UtcDateTime + Poll >= end)
				{
					return;
				}
				await Task.Delay(Poll, time, cancellationToken);
			}
		}
	}
}
