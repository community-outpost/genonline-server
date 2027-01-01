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

public class MatchIdWorker
{
	public int WorkerID { get; set; }
	public string Holder { get; set; } = String.Empty;

	// Raised on every take, a copy changes the row only while the generation is still the one it took
	public long Generation { get; set; }

	// Seconds since MatchIdLayout.Epoch; the holder never puts a later second into an id, the next holder starts after it
	public long ReservedUntil { get; set; }
}

public class MatchIdWorkerConfiguration : IEntityTypeConfiguration<MatchIdWorker>
{
	public void Configure(EntityTypeBuilder<MatchIdWorker> builder)
	{
		builder.ToTable("match_id_workers");

		builder.HasKey(e => e.WorkerID);

		builder.Property(e => e.WorkerID).HasColumnName("worker_id").ValueGeneratedNever();
		builder.Property(e => e.Holder).HasColumnName("holder").HasMaxLength(Database.MatchIdWorkers.HolderMaxLength).IsRequired();
		builder.Property(e => e.Generation).HasColumnName("generation");
		builder.Property(e => e.ReservedUntil).HasColumnName("reserved_until");

		// every slot exists from the migration on and is free
		builder.HasData(Enumerable.Range(0, MatchIdLayout.WorkerCount)
			.Select(worker => new MatchIdWorker { WorkerID = worker, Holder = String.Empty, Generation = 0, ReservedUntil = 0 }));
	}
}

namespace Database
{
	public static class MatchIdWorkers
	{
		public const int HolderMaxLength = 128;
	}
}
