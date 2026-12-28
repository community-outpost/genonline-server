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

// A screenshot a sanction relies on. Screenshots expire 90 days after upload (the filer TTL on screenshots/), so the one a
// sanction needs is copied to evidence/ under the same key, which has no TTL; the service deletes the copy 90 days after the
// sanction ended (Privacy Policy). Several sanctions may hold the same copy.
public class SanctionEvidence
{
	public const int ObjectKeyMaxLength = 256;

	public Int64 ID { get; set; }
	public Int64 SanctionID { get; set; }
	public Int64 UserID { get; set; }
	public Int64 MatchID { get; set; }

	public string ObjectKey { get; set; } = String.Empty;

	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public Int64? CreatedByID { get; set; }
}

public class SanctionEvidenceConfiguration : IEntityTypeConfiguration<SanctionEvidence>
{
	public void Configure(EntityTypeBuilder<SanctionEvidence> builder)
	{
		builder.ToTable("sanction_evidence");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.SanctionID, e.ObjectKey }).IsUnique().HasDatabaseName("ux_sanction_evidence_sanction_key");
		builder.HasIndex(e => e.ObjectKey).HasDatabaseName("ix_sanction_evidence_key");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.SanctionID).HasColumnName("sanction_id");
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.MatchID).HasColumnName("match_id");
		builder.Property(e => e.ObjectKey).HasColumnName("object_key").HasMaxLength(SanctionEvidence.ObjectKeyMaxLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.CreatedByID).HasColumnName("created_by_id");
	}
}

public enum EvidenceOutcome
{
	Held,
	SanctionNotFound,
	MatchNotFound,
	NotInMatch,
	// The sanction ended more than 90 days ago, so its hold is already over
	HoldOver,
	StoreUnavailable,
}

public sealed record EvidenceResult(EvidenceOutcome Outcome, IReadOnlyList<string> Held, int Missing)
{
	public static EvidenceResult Failed(EvidenceOutcome outcome) => new(outcome, Array.Empty<string>(), 0);
}

namespace Database
{
	public static class SanctionEvidenceStore
	{
		// shortcut: the queries live on SanctionEvidenceRepository; these forward to one shared instance for the callers that do not take it by
		// constructor yet, delete a line when its last caller does
		private static readonly SanctionEvidenceRepository s_evidence = new();

		public static Task<EvidenceResult> HoldMatchScreenshots(AppDbContext db, IMatchDataStore? store, Int64 sanctionID, Int64 matchID, ModerationActor actor, DateTime utcNow, CancellationToken cancellationToken = default) => s_evidence.HoldMatchScreenshots(db, store, sanctionID, matchID, actor, utcNow, cancellationToken);
		public static Task<(int Rows, IReadOnlyList<string> Released)> ReleaseAsync(AppDbContext db, Int64 sanctionID, CancellationToken cancellationToken = default) => s_evidence.ReleaseAsync(db, sanctionID, cancellationToken);
		public static Task<int> PurgeExpired(AppDbContext db, IMatchDataStore? store, DateTime utcNow, CancellationToken cancellationToken = default) => s_evidence.PurgeExpired(db, store, utcNow, cancellationToken);
	}
}
