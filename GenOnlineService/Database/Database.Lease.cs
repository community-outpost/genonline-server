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

// one row per environment names the active realtime copy
public class RealtimeLease
{
	public int ID { get; set; }
	public string Holder { get; set; } = String.Empty;
	public long Epoch { get; set; }
	public DateTime ExpiresAt { get; set; }
	public string? Standby { get; set; }
	public DateTime? StandbyExpiresAt { get; set; }

	// When the standby copy started, on the database clock: a later copy takes the slot from an earlier one, so a rollout
	// (forward or back) hands over to the copy that runs longest
	public DateTime? StandbyStartedAt { get; set; }
	public DateTime? HandoverRequestedAt { get; set; }

	public string? HandoverTarget { get; set; }
	public DateTime? HandoverConfirmedAt { get; set; }
}

public class RealtimeLeaseConfiguration : IEntityTypeConfiguration<RealtimeLease>
{
	public void Configure(EntityTypeBuilder<RealtimeLease> builder)
	{
		builder.ToTable("realtime_lease");

		builder.HasKey(e => e.ID);

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedNever();
		builder.Property(e => e.Holder).HasColumnName("holder").HasMaxLength(128).IsRequired();
		builder.Property(e => e.Epoch).HasColumnName("epoch");
		builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
		builder.Property(e => e.Standby).HasColumnName("standby").HasMaxLength(128);
		builder.Property(e => e.StandbyExpiresAt).HasColumnName("standby_expires_at");
		builder.Property(e => e.StandbyStartedAt).HasColumnName("standby_started_at");
		builder.Property(e => e.HandoverRequestedAt).HasColumnName("handover_requested_at");
		builder.Property(e => e.HandoverTarget).HasColumnName("handover_target").HasMaxLength(128);
		builder.Property(e => e.HandoverConfirmedAt).HasColumnName("handover_confirmed_at");

		// the row exists from the first migration on, expired, so the first copy takes it at once
		builder.HasData(new RealtimeLease { ID = GenOnlineService.Failover.LeaseRepository.RowID, Holder = String.Empty, Epoch = 0, ExpiresAt = DateTime.UnixEpoch });
	}
}
