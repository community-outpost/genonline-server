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

// EF1002/EF1003: the interpolated parts are fixed SQL (now(), the row id, parameter placeholders); every value is a parameter
#pragma warning disable EF1002, EF1003
namespace GenOnlineService.Failover
{
	// Lease statements that compare with the database clock, never a copy's clock, each change is one conditional UPDATE.
	public sealed class LeaseRepository
	{
		public const int RowID = 1;

		public sealed record Handover(string Target, long Epoch, DateTime ExpiresAt);

		private const string Now = "now()";

		private static string NowPlus(int parameter) => $"({Now} + {{{parameter}}} * interval '1 millisecond')";

		public Task<RealtimeLease?> Read(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.RealtimeLeases.AsNoTracking().SingleOrDefaultAsync(l => l.ID == RowID, cancellationToken);

		public Task<DateTime> DatabaseNow(AppDbContext db, CancellationToken cancellationToken = default)
		{
			return db.Database.SqlQueryRaw<DateTime>($"SELECT {Now} AS \"Value\"").SingleAsync(cancellationToken);
		}

		// Takes an expired lease and raises the epoch, null when another copy holds it. The row lock serializes racing takers and the loser re-checks the new expiry.
		public async Task<long?> TryTake(AppDbContext db, string copyID, int leaseMs, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET holder = {{0}}, epoch = epoch + 1, expires_at = {NowPlus(1)}, standby = NULL, standby_expires_at = NULL, handover_requested_at = NULL, "
				+ $"handover_target = NULL, handover_confirmed_at = NULL WHERE id = {RowID} AND expires_at < {Now}",
				new object[] { copyID, leaseMs }, cancellationToken);
			if (updated != 1)
			{
				await transaction.RollbackAsync(cancellationToken);
				return null;
			}

			long epoch = await db.RealtimeLeases.AsNoTracking().Where(l => l.ID == RowID).Select(l => l.Epoch).SingleAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return epoch;
		}

		public async Task<bool> Renew(AppDbContext db, string copyID, long epoch, int leaseMs, CancellationToken cancellationToken = default)
		{
			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET expires_at = {NowPlus(2)} WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}}",
				new object[] { copyID, epoch, leaseMs }, cancellationToken);
			return updated == 1;
		}

		// A standby names itself so the holder can hand over to it. The slot goes to the copy that started last (startedAt, the
		// database clock at its start): an earlier copy takes it only when it is free, its own or lapsed, and the handover target keeps it.
		public async Task<bool> AnnounceStandby(AppDbContext db, string copyID, DateTime startedAt, int leaseMs, CancellationToken cancellationToken = default)
		{
			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET standby = {{0}}, standby_expires_at = {NowPlus(1)}, standby_started_at = {{2}} "
				+ $"WHERE id = {RowID} AND holder <> {{0}} AND (handover_target IS NULL OR handover_target = {{0}}) "
				+ $"AND (handover_target = {{0}} OR standby IS NULL OR standby = {{0}} OR standby_expires_at IS NULL OR standby_expires_at <= {Now} "
				+ $"OR standby_started_at IS NULL OR standby_started_at <= {{2}})",
				new object[] { copyID, leaseMs, startedAt }, cancellationToken);
			return updated == 1;
		}

		// Starts a planned handover to the live standby while the caller keeps the lease, null without one or when the caller no longer holds it
		public async Task<string?> BeginHandover(AppDbContext db, string copyID, long epoch, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET handover_target = standby, handover_confirmed_at = NULL, handover_requested_at = NULL "
				+ $"WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}} AND expires_at > {Now} AND standby IS NOT NULL AND standby <> {{0}} AND standby_expires_at > {Now}",
				new object[] { copyID, epoch }, cancellationToken);
			if (updated != 1)
			{
				await transaction.RollbackAsync(cancellationToken);
				return null;
			}

			string? target = await db.RealtimeLeases.AsNoTracking().Where(l => l.ID == RowID).Select(l => l.HandoverTarget).SingleAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return target;
		}

		public async Task<bool> ConfirmHandover(AppDbContext db, string copyID, CancellationToken cancellationToken = default)
		{
			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET handover_confirmed_at = {Now} WHERE id = {RowID} AND handover_target = {{0}} AND holder <> {{0}} AND expires_at > {Now}",
				new object[] { copyID }, cancellationToken);
			return updated == 1;
		}

		public async Task<bool> TargetAlive(AppDbContext db, string copyID, long epoch, string target, CancellationToken cancellationToken = default)
		{
			int count = await db.Database.SqlQueryRaw<int>(
				$"SELECT count(*)::int AS \"Value\" FROM realtime_lease WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}} AND handover_target = {{2}} AND standby = {{2}} AND standby_expires_at > {Now}",
				copyID, epoch, target).SingleAsync(cancellationToken);
			return count == 1;
		}

		// Ends the handover without moving the lease and raises the epoch, so the caller takes back what the target owned under a new epoch
		public async Task<long?> CancelHandover(AppDbContext db, string copyID, long epoch, int leaseMs, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET epoch = epoch + 1, expires_at = {NowPlus(2)}, handover_target = NULL, handover_confirmed_at = NULL, handover_requested_at = NULL "
				+ $"WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}}",
				new object[] { copyID, epoch, leaseMs }, cancellationToken);
			if (updated != 1)
			{
				await transaction.RollbackAsync(cancellationToken);
				return null;
			}

			long next = await db.RealtimeLeases.AsNoTracking().Where(l => l.ID == RowID).Select(l => l.Epoch).SingleAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return next;
		}

		// The end of the handover: the confirmed and live target gets the lease with the epoch plus one, null when it is gone
		public async Task<Handover?> CompleteHandover(AppDbContext db, string copyID, long epoch, int leaseMs, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET holder = handover_target, epoch = epoch + 1, expires_at = {NowPlus(2)}, standby = NULL, standby_expires_at = NULL, "
				+ $"handover_target = NULL, handover_confirmed_at = NULL, handover_requested_at = NULL "
				+ $"WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}} AND handover_target IS NOT NULL AND handover_confirmed_at IS NOT NULL "
				+ $"AND standby = handover_target AND standby_expires_at > {Now}",
				new object[] { copyID, epoch, leaseMs }, cancellationToken);
			if (updated != 1)
			{
				await transaction.RollbackAsync(cancellationToken);
				return null;
			}

			RealtimeLease lease = await db.RealtimeLeases.AsNoTracking().SingleAsync(l => l.ID == RowID, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return new Handover(lease.Holder, lease.Epoch, lease.ExpiresAt);
		}

		public async Task<bool> Release(AppDbContext db, string copyID, long epoch, CancellationToken cancellationToken = default)
		{
			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET expires_at = {NowPlus(2)}, handover_requested_at = NULL WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}}",
				new object[] { copyID, epoch, -1000 }, cancellationToken);
			return updated == 1;
		}

		public async Task<bool> RequestHandover(AppDbContext db, CancellationToken cancellationToken = default)
		{
			int updated = await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET handover_requested_at = {Now} "
				+ $"WHERE id = {RowID} AND holder <> '' AND expires_at > {Now} AND standby IS NOT NULL AND standby_expires_at > {Now}",
				Array.Empty<object>(), cancellationToken);
			return updated == 1;
		}

		public async Task ClearHandoverRequest(AppDbContext db, string copyID, long epoch, CancellationToken cancellationToken = default)
		{
			await db.Database.ExecuteSqlRawAsync(
				$"UPDATE realtime_lease SET handover_requested_at = NULL WHERE id = {RowID} AND holder = {{0}} AND epoch = {{1}}",
				new object[] { copyID, epoch }, cancellationToken);
		}
	}
}
