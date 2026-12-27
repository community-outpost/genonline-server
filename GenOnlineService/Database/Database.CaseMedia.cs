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
using GenOnlineService.Service;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public static class CaseMediaKinds
{
	public const string Video = "video";
	public const string Screenshot = "screenshot";

	public static readonly IReadOnlyList<string> All = [Video, Screenshot];

	public static bool IsKnown(string? kind) => kind != null && All.Contains(kind);
}

public static class CaseMediaSources
{
	// uploaded by a staff member on the case page
	public const string Staff = "staff";

	// sent by a service account or a token through the API, for a later integration upload route
	public const string Api = "api";
}

// A video or screenshot about a player. It backs up one signal of any kind (kind + id, as CaseSignalKey), so a case shows the media
// of the signals it covers, also after it is decided; or it belongs to the player only (no signal) until staff link it to a signal. The file is a private object of the case media store (ObjectKey):
// it is never public and staff read it only through GO. The service deletes it 90 days after what holds it ended (Privacy Policy, as
// sanction evidence; CaseMediaStore.PurgeExpired), and with the account when the player is erased.
public class CaseMedia
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	// both null for a media of the player only
	public string? SignalKind { get; set; }
	public Int64? SignalID { get; set; }
	public string Kind { get; set; } = CaseMediaKinds.Screenshot;

	public string ObjectKey { get; set; } = "";
	public string ContentType { get; set; } = "";
	public Int64 SizeBytes { get; set; }

	public string? Caption { get; set; }

	// 0 when the media names no match of this service
	public Int64 MatchID { get; set; }

	// seconds into the game
	public double? AtS { get; set; }

	public string Source { get; set; } = CaseMediaSources.Staff;

	// the case that decided the signal, set when it closes: it outlives the signal row (resolved reports are purged)
	public Int64? CaseID { get; set; }

	// the sender's own id of the media, unique per source: a repeated upload of an API client stores nothing new
	public string? ExternalMediaID { get; set; }

	public DateTime AddedAt { get; set; }

	// user or service_account, with its id, and the token it used
	public string AddedByKind { get; set; } = "";
	public Int64? AddedByID { get; set; }
	public Int64? AddedByTokenID { get; set; }
}

public class CaseMediaConfiguration : IEntityTypeConfiguration<CaseMedia>
{
	public const int ObjectKeyMaxLength = 256;
	public const int CaptionMaxLength = 512;
	public const int ExternalIdMaxLength = 64;

	public void Configure(EntityTypeBuilder<CaseMedia> entity)
	{
		entity.ToTable("case_media");
		entity.HasKey(e => e.ID);
		entity.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		entity.Property(e => e.UserID).HasColumnName("user_id");
		entity.Property(e => e.SignalKind).HasColumnName("signal_kind").HasMaxLength(32);
		entity.Property(e => e.SignalID).HasColumnName("signal_id");
		entity.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
		entity.Property(e => e.ObjectKey).HasColumnName("object_key").HasMaxLength(ObjectKeyMaxLength).IsRequired();
		entity.Property(e => e.ContentType).HasColumnName("content_type").HasMaxLength(64).IsRequired();
		entity.Property(e => e.SizeBytes).HasColumnName("size_bytes");
		entity.Property(e => e.Caption).HasColumnName("caption").HasMaxLength(CaptionMaxLength);
		entity.Property(e => e.MatchID).HasColumnName("match_id");
		entity.Property(e => e.AtS).HasColumnName("at_s");
		entity.Property(e => e.Source).HasColumnName("source").HasMaxLength(16).IsRequired();
		entity.Property(e => e.CaseID).HasColumnName("case_id");
		entity.Property(e => e.ExternalMediaID).HasColumnName("external_media_id").HasMaxLength(ExternalIdMaxLength);
		entity.Property(e => e.AddedAt).HasColumnName("added_at");
		entity.Property(e => e.AddedByKind).HasColumnName("added_by_kind").HasMaxLength(32).IsRequired();
		entity.Property(e => e.AddedByID).HasColumnName("added_by_id");
		entity.Property(e => e.AddedByTokenID).HasColumnName("added_by_token_id");
		entity.HasIndex(e => new { e.SignalKind, e.SignalID }).HasDatabaseName("ix_case_media_signal");
		entity.HasIndex(e => e.UserID).HasDatabaseName("ix_case_media_user");
		entity.HasIndex(e => new { e.Source, e.ExternalMediaID }).IsUnique().HasDatabaseName("ux_case_media_source_external");
	}
}

namespace Database
{
	public static class CaseMediaStore
	{
		public sealed record SignalState(long UserID, long? CaseID, bool Waiting);

		public sealed record SignalRow(long Id, DateTime At, bool Waiting, long? CaseId, long? MatchId, string? Category);

		// The player's signals of one kind, newest first
		public static async Task<List<SignalRow>> SignalRowsOf(AppDbContext db, string kind, long userID, int take, CancellationToken cancellationToken) => kind switch
		{
			CaseSignalKinds.Report => await db.PlayerReports.AsNoTracking().Where(r => r.ReportedUserID == userID).OrderByDescending(r => r.CreatedAt).Take(take)
				.Select(r => new SignalRow(r.ID, r.CreatedAt, r.Status == PlayerReportStatuses.Open, r.CaseID, r.MatchID, r.Category)).ToListAsync(cancellationToken),
			CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.UserID == userID && m.ReviewState != GenOnlineService.Rules.RuleReviewStates.None).OrderByDescending(m => m.MatchedAt).Take(take)
				.Select(m => new SignalRow(m.ID, m.MatchedAt, m.ReviewState == GenOnlineService.Rules.RuleReviewStates.Pending, m.CaseID, null, null)).ToListAsync(cancellationToken),
			_ => await AntiCheatReviews.Rows(db, kind).Where(r => r.UserID == userID).OrderByDescending(r => r.ReportedAt).Take(take)
				.Select(r => new SignalRow(r.ReportID, r.ReportedAt ?? DateTime.UnixEpoch, r.ReviewedAt == null, r.CaseID, r.MatchID > 0 ? r.MatchID : null, null)).ToListAsync(cancellationToken)
		};

		// One page of the player's media on signals of the kinds, or on none, newest first, and how many there are
		public static async Task<(int Total, List<CaseMedia> Rows)> HistoryPage(AppDbContext db, long userID, IReadOnlyCollection<string> signalKinds, string? kind, int skip, int take, CancellationToken cancellationToken)
		{
			IQueryable<CaseMedia> query = db.CaseMedia.AsNoTracking().Where(m => m.UserID == userID && (m.SignalKind == null || signalKinds.Contains(m.SignalKind)));
			if (kind != null)
			{
				query = query.Where(m => m.Kind == kind);
			}
			return (await query.CountAsync(cancellationToken), await query.OrderByDescending(m => m.AddedAt).ThenByDescending(m => m.ID).Skip(skip).Take(take).ToListAsync(cancellationToken));
		}

		public static Task<CaseMedia?> Get(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.AsNoTracking().FirstOrDefaultAsync(m => m.ID == mediaID, cancellationToken);

		public static Task<CaseMedia> GetExisting(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.AsNoTracking().FirstAsync(m => m.ID == mediaID, cancellationToken);

		public static void Add(AppDbContext db, CaseMedia media) => db.CaseMedia.Add(media);

		public static Task<int> Delete(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.Where(m => m.ID == mediaID).ExecuteDeleteAsync(cancellationToken);

		// Links an unlinked media to the signal and its case; 0 when it was linked meanwhile
		public static Task<int> LinkUnlinked(AppDbContext db, long mediaID, string signalKind, long signalID, long? caseID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.Where(m => m.ID == mediaID && m.SignalKind == null)
				.ExecuteUpdateAsync(s => s.SetProperty(m => m.SignalKind, signalKind).SetProperty(m => m.SignalID, signalID).SetProperty(m => m.CaseID, caseID), cancellationToken);

		// The owner, deciding case and review state of signals of one kind; a purged signal is missing
		public static async Task<Dictionary<long, SignalState>> SignalStatesAsync(AppDbContext db, string kind, long[] ids, CancellationToken cancellationToken) => kind switch
		{
			CaseSignalKinds.Report => await db.PlayerReports.AsNoTracking().Where(r => ids.Contains(r.ID))
				.ToDictionaryAsync(r => r.ID, r => new SignalState(r.ReportedUserID, r.CaseID, r.Status == PlayerReportStatuses.Open), cancellationToken),
			CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches.AsNoTracking().Where(m => ids.Contains(m.ID))
				.ToDictionaryAsync(m => m.ID, m => new SignalState(m.UserID, m.CaseID, m.ReviewState == GenOnlineService.Rules.RuleReviewStates.Pending), cancellationToken),
			_ => await AntiCheatReviews.Rows(db, kind).Where(r => ids.Contains(r.ReportID))
				.ToDictionaryAsync(r => r.ReportID, r => new SignalState(r.UserID, r.CaseID, r.ReviewedAt == null), cancellationToken)
		};

		private static readonly ILogger s_log = AppLog.For(typeof(CaseMediaStore));

		// per signal, so a runaway client cannot bury a case
		public const int MaxPerSignal = 50;

		// media of the player that back up no signal
		public const int MaxUnlinkedPerPlayer = 200;

		// The media of the signals, per signal, the earliest moment in the game first
		public static async Task<Dictionary<CaseSignalKey, List<CaseMedia>>> Of(AppDbContext db, IReadOnlyCollection<CaseSignalKey> signals, CancellationToken cancellationToken = default)
		{
			Dictionary<CaseSignalKey, List<CaseMedia>> found = new();
			foreach (IGrouping<string, CaseSignalKey> kind in signals.GroupBy(s => s.Kind))
			{
				long[] ids = kind.Select(s => s.ID).Distinct().ToArray();
				List<CaseMedia> rows = await db.CaseMedia.AsNoTracking().Where(m => m.SignalKind == kind.Key && m.SignalID != null && ids.Contains(m.SignalID.Value)).ToListAsync(cancellationToken);
				foreach (CaseMedia media in rows.OrderBy(m => m.AtS == null).ThenBy(m => m.AtS).ThenBy(m => m.ID))
				{
					CaseSignalKey key = new(media.SignalKind!, media.SignalID!.Value);
					if (!found.TryGetValue(key, out List<CaseMedia>? list))
					{
						found[key] = list = new List<CaseMedia>();
					}
					list.Add(media);
				}
			}
			return found;
		}

		public static Task<int> CountOf(AppDbContext db, string signalKind, long signalID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.CountAsync(m => m.SignalKind == signalKind && m.SignalID == signalID, cancellationToken);

		public static Task<int> CountUnlinked(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.CountAsync(m => m.UserID == userID && m.SignalKind == null, cancellationToken);

		// The case close links the media of the signals it decided to the case
		public static Task<int> LinkToCase(AppDbContext db, long userID, string signalKind, long[] signalIDs, long caseID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.Where(m => m.UserID == userID && m.SignalKind == signalKind && m.SignalID != null && signalIDs.Contains(m.SignalID.Value) && m.CaseID == null)
				.ExecuteUpdateAsync(s => s.SetProperty(m => m.CaseID, caseID), cancellationToken);

		public static Task<CaseMedia?> FindExternal(AppDbContext db, string source, string externalID, CancellationToken cancellationToken = default) =>
			db.CaseMedia.AsNoTracking().FirstOrDefaultAsync(m => m.Source == source && m.ExternalMediaID == externalID, cancellationToken);

		// Account erasure: removes every media about the player and returns their files, for the caller to delete after its commit.
		// Media the player added about others stay; added_by_id then names the tombstone users row, as the author of a note does.
		public static async Task<IReadOnlyList<string>> DeleteOfUser(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var rows = await db.CaseMedia.AsNoTracking().Where(m => m.UserID == userID).Select(m => new { m.ID, m.ObjectKey }).ToListAsync(cancellationToken);
			if (rows.Count == 0)
			{
				return [];
			}

			// by id, so a media added meanwhile keeps its row and its file together
			List<long> ids = rows.Select(r => r.ID).ToList();
			await db.CaseMedia.Where(m => ids.Contains(m.ID)).ExecuteDeleteAsync(cancellationToken);
			return rows.Select(r => r.ObjectKey).ToList();
		}

		// Deletes files whose rows are gone. A file that cannot be deleted is logged with its key and never fails the caller:
		// it is private and listed nowhere.
		public static async Task<int> DeleteFiles(IMatchDataStore? store, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
		{
			int deleted = 0;
			foreach (string key in keys)
			{
				if (store == null)
				{
					s_log.LogWarning("Case media: the file {Key} is left behind, no store is configured", key);
					continue;
				}
				try
				{
					await store.DeleteAsync(key, cancellationToken);
					deleted++;
				}
				catch (Exception ex)
				{
					s_log.LogWarning("Case media: the file {Key} could not be deleted: {Error}", key, ex.Message);
				}
			}
			return deleted;
		}

		// the most media one purge run deletes, the rest waits for the next run
		public const int PurgeBatch = 1000;

		// Deletes the media nothing holds any more, with their files, after the same 90 days as sanction evidence (Privacy Policy):
		// - of a case that gave a sanction: 90 days after the sanction was lifted or expired. A ban that replaced an escalated mute
		//   holds for it, and a sanction row the sanction purge removed holds nothing.
		// - of a case without a sanction, or whose sanction record was deleted: 90 days after the case closed.
		// - of no case: 90 days after it was added, unless its signal still waits for a decision.
		// No media goes before it is 90 days old, so one added late to a signal of an old case is not deleted at once.
		// The file goes before its row, so a failed delete is retried on the next run.
		public static async Task<int> PurgeExpired(AppDbContext db, IMatchDataStore? store, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			// without the store no file can be deleted, so the rows stay until it is back
			if (store == null)
			{
				return 0;
			}

			DateTime cutoff = utcNow - SanctionEvidenceStore.HoldAfterEnd;
			IQueryable<Sanction> holding = db.Sanctions.AsNoTracking()
				.Where(s => !((s.LiftedAt != null && s.LiftedAt < cutoff) || (s.ExpiresAt != null && s.ExpiresAt < cutoff)));
			IQueryable<long> heldCases = db.ModerationCases.AsNoTracking()
				.Where(c => c.Status != ModerationCaseStatuses.Closed || c.ClosedAt == null
					|| (c.SanctionID == null && c.ClosedAt >= cutoff)
					|| (c.SanctionID != null && holding.Any(s => s.ID == c.SanctionID || s.ReplacesID == c.SanctionID)))
				.Select(c => c.ID);

			int removed = 0;
			long after = 0;
			while (removed < PurgeBatch)
			{
				List<CaseMedia> page = await db.CaseMedia.AsNoTracking()
					.Where(m => m.AddedAt < cutoff && m.ID > after)
					.OrderBy(m => m.ID)
					.Take(PurgeBatch)
					.ToListAsync(cancellationToken);
				if (page.Count == 0)
				{
					break;
				}
				after = page[^1].ID;

				// a media without a case follows its signal: one that waits holds it, one a case decided gives it that case
				HashSet<long> waiting = new();
				Dictionary<long, long> caseOf = page.Where(m => m.CaseID != null).ToDictionary(m => m.ID, m => m.CaseID!.Value);
				foreach (IGrouping<string, CaseMedia> kind in page.Where(m => m.CaseID == null && m.SignalKind != null && m.SignalID != null).GroupBy(m => m.SignalKind!))
				{
					Dictionary<long, SignalState> signals = await SignalStatesAsync(db, kind.Key, kind.Select(m => m.SignalID!.Value).Distinct().ToArray(), cancellationToken);
					foreach (CaseMedia media in kind)
					{
						if (!signals.TryGetValue(media.SignalID!.Value, out SignalState? signal))
						{
							continue;
						}
						if (signal.Waiting)
						{
							waiting.Add(media.ID);
						}
						else if (signal.CaseID is long decided)
						{
							caseOf[media.ID] = decided;
						}
					}
				}
				List<long> caseIDs = caseOf.Values.Distinct().ToList();
				HashSet<long> held = caseIDs.Count == 0 ? [] : (await heldCases.Where(id => caseIDs.Contains(id)).ToListAsync(cancellationToken)).ToHashSet();

				foreach (CaseMedia media in page.Where(m => !waiting.Contains(m.ID) && !(caseOf.TryGetValue(m.ID, out long decidedBy) && held.Contains(decidedBy))).Take(PurgeBatch - removed))
				{
					// checked right before the delete: a media linked or decided while the purge runs waits for the next run
					if (!await db.CaseMedia.AsNoTracking().AnyAsync(m => m.ID == media.ID && m.SignalKind == media.SignalKind && m.SignalID == media.SignalID && m.CaseID == media.CaseID, cancellationToken))
					{
						continue;
					}
					try
					{
						await store.DeleteAsync(media.ObjectKey, cancellationToken);
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						s_log.LogWarning("Case media {MediaID}: the file {Key} could not be deleted, the next purge tries again: {Error}", media.ID, media.ObjectKey, ex.Message);
						continue;
					}
					removed += await db.CaseMedia.Where(m => m.ID == media.ID).ExecuteDeleteAsync(cancellationToken);
				}
			}

			return removed;
		}
	}
}
