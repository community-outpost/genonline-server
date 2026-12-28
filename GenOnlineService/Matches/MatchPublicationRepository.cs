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

using Database;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The finished matches on their way to the external leaderboard. A match is sent at least once: an attempt that dies keeps its claim until the lease ends
	public sealed class MatchPublicationRepository
	{
		public async Task ScheduleExternalPublication(
			AppDbContext db,
			ulong matchId,
			CancellationToken cancellationToken)
		{
			// an environment without the external leaderboards keeps no backlog to publish later
			if (matchId == 0 || !ExternalLeaderboardsClient.IsConfigured())
				return;

			bool exists = await db.MatchPublications.AnyAsync(p => p.MatchId == (long)matchId, cancellationToken);
			if (!exists)
			{
				db.MatchPublications.Add(new MatchPublication
				{
					MatchId = (long)matchId,
					NextAttemptAt = DateTime.UtcNow
				});
				await db.SaveChangesAsync(cancellationToken);
				db.ChangeTracker.Clear();
			}

			bool publicationIsDurable = await db.Matches.AnyAsync(
				m => m.Id == (long)matchId && m.FinishedAt != null,
				cancellationToken);
			publicationIsDurable &= await db.MatchPublications.AnyAsync(
				p => p.MatchId == (long)matchId,
				cancellationToken);

			if (!publicationIsDurable)
				throw new InvalidOperationException($"Match {matchId} could not be scheduled for external publication.");
		}

		public async Task<List<ExternalPublicationWorkItem>> GetPendingExternalPublications(
			AppDbContext db,
			DateTime utcNow,
			int maxCount,
			CancellationToken cancellationToken)
		{
			List<MatchPublication> pending = await db.MatchPublications
				.Where(p => p.PublishedAt == null && p.NextAttemptAt != null && p.NextAttemptAt <= utcNow)
				.OrderBy(p => p.NextAttemptAt)
				.ThenBy(p => p.MatchId)
				.Take(maxCount)
				.ToListAsync(cancellationToken);

			return pending
				.Select(item => new ExternalPublicationWorkItem(item.MatchId, item.Attempts + 1))
				.ToList();
		}

		// Takes the attempt for one service instance: it moves the next attempt past the lease, so another instance that read the
		// same pending row finds it taken. A lease that runs out without a result lets the next attempt start.
		public async Task<bool> ClaimExternalPublication(
			AppDbContext db,
			ExternalPublicationWorkItem item,
			DateTime utcNow,
			TimeSpan lease,
			CancellationToken cancellationToken)
		{
			DateTime leaseEnd = utcNow + lease;
			int previousAttempts = item.Attempt - 1;
			int updated = await db.MatchPublications
				.Where(p => p.MatchId == item.MatchId && p.PublishedAt == null && p.Attempts == previousAttempts && p.NextAttemptAt != null && p.NextAttemptAt <= utcNow)
				.ExecuteUpdateAsync(s => s
					.SetProperty(p => p.NextAttemptAt, leaseEnd)
					.SetProperty(p => p.Attempts, item.Attempt), cancellationToken);
			return updated == 1;
		}

		public async Task<DateTime?> GetOldestUnpublishedMatchTime(
			AppDbContext db,
			CancellationToken cancellationToken)
		{
			return await (
				from publication in db.MatchPublications.AsNoTracking()
				join match in db.Matches.AsNoTracking() on publication.MatchId equals match.Id
				// a match whose retries gave up has no next attempt and is no longer waiting
				where publication.PublishedAt == null && publication.NextAttemptAt != null && match.FinishedAt != null
				select match.FinishedAt)
				.MinAsync(cancellationToken);
		}

		public async Task MarkExternalPublicationSucceeded(
			AppDbContext db,
			ulong matchId,
			int attempt,
			CancellationToken cancellationToken)
		{
			if (matchId == 0)
				throw new ArgumentOutOfRangeException(nameof(matchId));

			int updated = await db.MatchPublications
				.Where(p => p.MatchId == (long)matchId && p.PublishedAt == null)
				.ExecuteUpdateAsync(s => s
					.SetProperty(p => p.PublishedAt, DateTime.UtcNow)
					.SetProperty(p => p.NextAttemptAt, (DateTime?)null)
					.SetProperty(p => p.Attempts, attempt)
					.SetProperty(p => p.LastError, (string?)null), cancellationToken);

			if (updated != 1)
				throw new InvalidOperationException($"Match {matchId} could not be acknowledged after external publication.");
		}

		public async Task MarkExternalPublicationFailed(
			AppDbContext db,
			ulong matchId,
			int attempt,
			DateTime? nextAttemptAt,
			string? errorMessage,
			CancellationToken cancellationToken)
		{
			if (matchId == 0)
				throw new ArgumentOutOfRangeException(nameof(matchId));

			string? truncatedError = errorMessage;
			if (!string.IsNullOrEmpty(truncatedError) && truncatedError.Length > 512)
				truncatedError = truncatedError[..512];

			int updated = await db.MatchPublications
				.Where(p => p.MatchId == (long)matchId && p.PublishedAt == null)
				.ExecuteUpdateAsync(s => s
					.SetProperty(p => p.NextAttemptAt, nextAttemptAt)
					.SetProperty(p => p.Attempts, attempt)
					.SetProperty(p => p.LastError, truncatedError), cancellationToken);

			if (updated != 1)
				throw new InvalidOperationException($"Match {matchId} could not be rescheduled after publication failure.");
		}
	}
}
