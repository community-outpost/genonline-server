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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public static class MatchEventTypes
{
	public const string PlayerRemoved = "player_removed";
	public const string Vote = "vote";
	public const string Desync = "desync";
	public const string LocalApi = "local_api";

	public static readonly string[] All = { PlayerRemoved, Vote, Desync, LocalApi };
}

public static class MatchRemovalReasons
{
	public const string Left = "left";
	public const string VotedOut = "voted_out";
	public const string ConnectionClosed = "connection_closed";
	public const string TimedOut = "timed_out";
	public const string RemovedByRouter = "removed_by_router";

	public static readonly string[] All = { Left, VotedOut, ConnectionClosed, TimedOut, RemovedByRouter };
}

// What one player of a match saw happen in it, every player reports its own view
public class MatchEvent
{
	public Int64 ID { get; set; }
	public Int64 MatchID { get; set; }
	public Int64 ReporterID { get; set; }

	// Counts from 1 per reporter and match, in the order the reporter saw the events
	public int Seq { get; set; }
	public string Type { get; set; } = String.Empty;

	// The logic frame of the reporter, 60 a second
	public Int64 Frame { get; set; }

	// The removed player, or the player voted against
	public Int64? SubjectUserID { get; set; }

	// The voter, only for a vote
	public Int64? ActorUserID { get; set; }
	public string? Reason { get; set; }

	// The local_api object of a local_api event, as JSON
	public string? Details { get; set; }

	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class MatchEventConfiguration : IEntityTypeConfiguration<MatchEvent>
{
	public void Configure(EntityTypeBuilder<MatchEvent> builder)
	{
		builder.ToTable("match_events");

		builder.HasKey(e => e.ID);

		// A repeated seq of the same reporter is the same event, so a retry stores nothing twice
		builder.HasIndex(e => new { e.MatchID, e.ReporterID, e.Seq }).IsUnique().HasDatabaseName("ux_match_events_match_reporter_seq");
		builder.HasIndex(e => e.ReporterID).HasDatabaseName("ix_match_events_reporter_id");
		builder.HasIndex(e => e.SubjectUserID).HasDatabaseName("ix_match_events_subject_user_id");
		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_match_events_created_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.MatchID).HasColumnName("match_id");
		builder.Property(e => e.ReporterID).HasColumnName("reporter_id");
		builder.Property(e => e.Seq).HasColumnName("seq");
		builder.Property(e => e.Type).HasColumnName("type").HasMaxLength(16);
		builder.Property(e => e.Frame).HasColumnName("frame");
		builder.Property(e => e.SubjectUserID).HasColumnName("subject_user_id");
		builder.Property(e => e.ActorUserID).HasColumnName("actor_user_id");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(32);
		builder.Property(e => e.Details).HasColumnName("details");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

namespace Database
{
	public static class MatchEvents
	{
		// The client sends at most this many per match and numbers them from 1
		public const int MaximumEvents = 128;

		// Long enough to look into a disputed match
		public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

		internal static List<MatchEvent> NewOf(IReadOnlyList<MatchEvent> events, IReadOnlyCollection<int> storedSeqs)
		{
			return events.Where(e => !storedSeqs.Contains(e.Seq)).ToList();
		}

		// False when the reporter would hold more than MaximumEvents for the match, nothing is stored then
		public static async Task<bool> Append(AppDbContext db, long matchId, long reporterId, IReadOnlyList<MatchEvent> events, CancellationToken cancellationToken = default)
		{
			for (int attempt = 0; attempt < 2; attempt++)
			{
				List<int> stored = await db.MatchEvents.AsNoTracking()
					.Where(e => e.MatchID == matchId && e.ReporterID == reporterId)
					.Select(e => e.Seq)
					.ToListAsync(cancellationToken);

				List<MatchEvent> fresh = NewOf(events, stored);
				if (fresh.Count == 0)
				{
					return true;
				}
				if (stored.Count + fresh.Count > MaximumEvents)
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

		public static async Task<List<MatchEvent>> GetByMatch(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			return await db.MatchEvents.AsNoTracking()
				.Where(e => e.MatchID == matchId)
				.OrderBy(e => e.ReporterID).ThenBy(e => e.Seq)
				.ToListAsync(cancellationToken);
		}

		public static async Task<int> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - Retention;
			return await db.MatchEvents.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		public static async Task<int> DeleteUserData(AppDbContext db, long userId, CancellationToken cancellationToken = default)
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
