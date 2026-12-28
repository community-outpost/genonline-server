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
