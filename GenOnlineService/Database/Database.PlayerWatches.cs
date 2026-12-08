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


using GenOnlineService;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// One player on the shared staff watchlist. The feed shows what happened to the player since the watch began.
public class PlayerWatch
{
	public Int64 UserID { get; set; }
	public Int64 AddedByID { get; set; }
	public string Reason { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class PlayerWatchConfiguration : IEntityTypeConfiguration<PlayerWatch>
{
	public void Configure(EntityTypeBuilder<PlayerWatch> builder)
	{
		builder.ToTable("player_watches");

		builder.HasKey(e => e.UserID);

		builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
		builder.Property(e => e.AddedByID).HasColumnName("added_by_id");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

namespace Database
{
	public static class WatchFeedKinds
	{
		public const string Report = "report";
		public const string Sanction = "sanction";
		public const string SignIn = "sign_in";
	}

	// One event of a watched player. Report, Sanction or SignIn is set by Kind
	public sealed record WatchFeedRow(string Kind, long UserID, DateTime At, long ID, PlayerReport? Report = null, Sanction? Sanction = null, SessionEvent? SignIn = null);

	public static class PlayerWatches
	{
		public const int FeedMax = 100;

		public static Task<List<PlayerWatch>> List(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.PlayerWatches.AsNoTracking().OrderByDescending(w => w.CreatedAt).ToListAsync(cancellationToken);

		public static Task<PlayerWatch?> Get(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.PlayerWatches.AsNoTracking().FirstOrDefaultAsync(w => w.UserID == userID, cancellationToken);

		// Watching again replaces the reason and keeps the start, so the feed does not lose what came before
		public static async Task Watch(AppDbContext db, ModerationActor actor, long userID, long staffID, string reason, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			PlayerWatch? watch = await db.PlayerWatches.AsTracking().FirstOrDefaultAsync(w => w.UserID == userID);
			if (watch == null)
			{
				db.PlayerWatches.Add(new PlayerWatch { UserID = userID, AddedByID = staffID, Reason = reason, CreatedAt = now });
			}
			else
			{
				watch.Reason = reason;
			}
			db.AuditLog.Add(Moderation.Entry(actor, ModerationActions.PlayerWatch, AuditTargetKinds.User, userID, reason, null, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
		}

		public static async Task<bool> Unwatch(AppDbContext db, ModerationActor actor, long userID, DateTime now)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			if (await db.PlayerWatches.Where(w => w.UserID == userID).ExecuteDeleteAsync() == 0)
			{
				return false;
			}
			db.AuditLog.Add(Moderation.Entry(actor, ModerationActions.PlayerUnwatch, AuditTargetKinds.User, userID, null, null, now));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return true;
		}

		// Newest first, older than before, each source joined to the watch so only events since the watch began count.
		// Sign-ins are left out unless signIns is set, because they are inspection data
		public static async Task<List<WatchFeedRow>> Feed(AppDbContext db, DateTime before, int limit, bool signIns, CancellationToken cancellationToken = default)
		{
			List<WatchFeedRow> rows = [];
			rows.AddRange((await (from r in db.PlayerReports.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on r.ReportedUserID equals w.UserID
								  where r.CreatedAt >= w.CreatedAt && r.CreatedAt < before
								  orderby r.CreatedAt descending, r.ID descending
								  select r).Take(limit).ToListAsync(cancellationToken))
				.Select(r => new WatchFeedRow(WatchFeedKinds.Report, r.ReportedUserID, r.CreatedAt, r.ID, Report: r)));
			rows.AddRange((await (from s in db.Sanctions.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on s.UserID equals w.UserID
								  where s.CreatedAt >= w.CreatedAt && s.CreatedAt < before
								  orderby s.CreatedAt descending, s.ID descending
								  select s).Take(limit).ToListAsync(cancellationToken))
				.Select(s => new WatchFeedRow(WatchFeedKinds.Sanction, s.UserID, s.CreatedAt, s.ID, Sanction: s)));
			if (!signIns)
			{
				return Merge(rows, limit);
			}
			rows.AddRange((await (from e in db.SessionEvents.AsNoTracking()
								  join w in db.PlayerWatches.AsNoTracking() on e.UserID equals w.UserID
								  where (e.Kind == SessionEventKinds.Start || e.Kind == SessionEventKinds.Denied) && e.CreatedAt >= w.CreatedAt && e.CreatedAt < before
								  orderby e.CreatedAt descending, e.ID descending
								  select e).Take(limit).ToListAsync(cancellationToken))
				.Select(e => new WatchFeedRow(WatchFeedKinds.SignIn, e.UserID, e.CreatedAt, e.ID, SignIn: e)));
			return Merge(rows, limit);
		}

		private static List<WatchFeedRow> Merge(List<WatchFeedRow> rows, int limit) =>
			rows.OrderByDescending(r => r.At).ThenBy(r => r.Kind, StringComparer.Ordinal).ThenByDescending(r => r.ID).Take(limit).ToList();
	}
}
