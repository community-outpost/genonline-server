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
// sanction evidence; CaseMediaRepository.PurgeExpired), and with the account when the player is erased.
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
		// shortcut: the queries live on CaseMediaRepository; these forward to one shared instance for the callers that do not take it by
		// constructor yet, delete a line when its last caller does
		private static readonly CaseMediaRepository s_media = new();

		public static Task<List<CaseMediaRepository.SignalRow>> SignalRowsOf(AppDbContext db, string kind, long userID, int take, CancellationToken cancellationToken) => s_media.SignalRowsOf(db, kind, userID, take, cancellationToken);
		public static Task<(int Total, List<CaseMedia> Rows)> HistoryPage(AppDbContext db, long userID, IReadOnlyCollection<string> signalKinds, string? kind, int skip, int take, CancellationToken cancellationToken) => s_media.HistoryPage(db, userID, signalKinds, kind, skip, take, cancellationToken);
		public static Task<CaseMedia?> Get(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) => s_media.Get(db, mediaID, cancellationToken);
		public static Task<CaseMedia> GetExisting(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) => s_media.GetExisting(db, mediaID, cancellationToken);
		public static void Add(AppDbContext db, CaseMedia media) => s_media.Add(db, media);
		public static Task<int> Delete(AppDbContext db, long mediaID, CancellationToken cancellationToken = default) => s_media.Delete(db, mediaID, cancellationToken);
		public static Task<int> LinkUnlinked(AppDbContext db, long mediaID, string signalKind, long signalID, long? caseID, CancellationToken cancellationToken = default) => s_media.LinkUnlinked(db, mediaID, signalKind, signalID, caseID, cancellationToken);
		public static Task<Dictionary<long, CaseMediaRepository.SignalState>> SignalStatesAsync(AppDbContext db, string kind, long[] ids, CancellationToken cancellationToken) => s_media.SignalStatesAsync(db, kind, ids, cancellationToken);
		public static Task<Dictionary<CaseSignalKey, List<CaseMedia>>> Of(AppDbContext db, IReadOnlyCollection<CaseSignalKey> signals, CancellationToken cancellationToken = default) => s_media.Of(db, signals, cancellationToken);
		public static Task<int> CountOf(AppDbContext db, string signalKind, long signalID, CancellationToken cancellationToken = default) => s_media.CountOf(db, signalKind, signalID, cancellationToken);
		public static Task<int> CountUnlinked(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_media.CountUnlinked(db, userID, cancellationToken);
		public static Task<int> LinkToCase(AppDbContext db, long userID, string signalKind, long[] signalIDs, long caseID, CancellationToken cancellationToken = default) => s_media.LinkToCase(db, userID, signalKind, signalIDs, caseID, cancellationToken);
		public static Task<CaseMedia?> FindExternal(AppDbContext db, string source, string externalID, CancellationToken cancellationToken = default) => s_media.FindExternal(db, source, externalID, cancellationToken);
		public static Task<IReadOnlyList<string>> DeleteOfUser(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_media.DeleteOfUser(db, userID, cancellationToken);
		public static Task<int> DeleteFiles(IMatchDataStore? store, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) => s_media.DeleteFiles(store, keys, cancellationToken);
		public static Task<int> PurgeExpired(AppDbContext db, IMatchDataStore? store, DateTime utcNow, CancellationToken cancellationToken = default) => s_media.PurgeExpired(db, store, utcNow, cancellationToken);
	}
}
