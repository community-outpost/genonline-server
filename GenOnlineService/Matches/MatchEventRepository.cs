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
	// What the players of a match reported while it ran: removals, votes, desyncs and local API use
	public sealed class MatchEventRepository
	{
		// False when the reporter would hold more than MatchEvents.MaximumEvents for the match, nothing is stored then
		public async Task<bool> Append(AppDbContext db, long matchId, long reporterId, IReadOnlyList<MatchEvent> events, CancellationToken cancellationToken = default)
		{
			for (int attempt = 0; attempt < 2; attempt++)
			{
				List<int> stored = await db.MatchEvents.AsNoTracking()
					.Where(e => e.MatchID == matchId && e.ReporterID == reporterId)
					.Select(e => e.Seq)
					.ToListAsync(cancellationToken);

				List<MatchEvent> fresh = MatchEvents.NewOf(events, stored);
				if (fresh.Count == 0)
				{
					return true;
				}
				if (stored.Count + fresh.Count > MatchEvents.MaximumEvents)
				{
					return false;
				}

				DateTime now = TruncateToMicroseconds(DateTime.UtcNow);
				foreach (MatchEvent e in fresh)
				{
					db.MatchEvents.Add(new MatchEvent
					{
						MatchID = matchId,
						ReporterID = reporterId,
						Seq = e.Seq,
						Type = e.Type,
						Frame = e.Frame,
						SubjectUserID = e.SubjectUserID,
						ActorUserID = e.ActorUserID,
						Reason = e.Reason,
						Details = e.Details,
						CreatedAt = now
					});
				}

				try
				{
					await db.SaveChangesAsync(cancellationToken);
					return true;
				}
				catch (DbUpdateException ex) when (attempt == 0 && DbHelpers.IsUniqueViolation(ex))
				{
					// A retry of the same request stored some of the rows first, the stored seqs are read again
				}
				finally
				{
					db.ChangeTracker.Clear();
				}
			}
			return true;
		}

		public async Task<List<MatchEvent>> GetByMatch(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			return await db.MatchEvents.AsNoTracking()
				.Where(e => e.MatchID == matchId)
				.OrderBy(e => e.ReporterID).ThenBy(e => e.Seq)
				.ToListAsync(cancellationToken);
		}

		public async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - MatchEvents.Retention;
			return await db.MatchEvents.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		public async Task<int> DeleteUserData(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			return await db.MatchEvents.Where(e => e.ReporterID == userId || e.SubjectUserID == userId || e.ActorUserID == userId).ExecuteDeleteAsync(cancellationToken);
		}

		// Both providers store microseconds, so the stored row matches what a later read returns
		private static DateTime TruncateToMicroseconds(DateTime value)
		{
			return new DateTime(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);
		}
	}
}
