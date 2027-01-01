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

namespace GenOnlineService.Identity
{
	// The device identifiers of the accounts and the browser fingerprints
	public sealed class DeviceRepository(AntiCheatRepository antiCheat)
	{
		private static readonly ILogger s_log = AppLog.For("Database.UserDevices"); // the category the class had before it became this one

		public Task<int> DeleteOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Devices.Where(d => d.UserID == userID).ExecuteDeleteAsync(cancellationToken);

		// Keeps the hashes for evasion matching and drops the raw values
		public Task<int> ClearRawValues(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Devices.Where(d => d.UserID == userID).ExecuteUpdateAsync(s => s.SetProperty(d => d.ValueRaw, (string?)null), cancellationToken);

		public async Task<List<(string Kind, byte[] ValueHmac, string? ValueRaw)>> ValuesOf(AppDbContext db, Int64 userID) =>
			(await db.Devices.Where(d => d.UserID == userID).Select(d => new { d.Kind, d.ValueHmac, d.ValueRaw }).ToListAsync())
			.Select(d => (d.Kind, d.ValueHmac, d.ValueRaw)).ToList();

		// The kind and hash of each stored device with one of these hashes
		public async Task<List<(string Kind, byte[] ValueHmac)>> KnownValues(AppDbContext db, List<byte[]> hashes) =>
			(await db.Devices.AsNoTracking().Where(d => hashes.Contains(d.ValueHmac)).Select(d => new { d.Kind, d.ValueHmac }).Distinct().ToListAsync())
			.Select(d => (d.Kind, d.ValueHmac)).ToList();

		// The kind and hash of these values that more than maxOwners other accounts hold, counting no owner the excluded query returns
		public async Task<List<(string Kind, byte[] ValueHmac)>> SharedByMany(AppDbContext db, Int64 userID, List<byte[]> hashes, IQueryable<Int64> excluded, int maxOwners) =>
			(await db.Devices.Where(d => d.UserID != userID && hashes.Contains(d.ValueHmac) && !excluded.Contains(d.UserID))
				.GroupBy(d => new { d.Kind, d.ValueHmac }).Where(g => g.Count() > maxOwners).Select(g => g.Key).ToListAsync())
			.Select(k => (k.Kind, k.ValueHmac)).ToList();

		// The hashes of one kind that more than maxOwners other accounts hold, counting no excluded owner
		public Task<List<byte[]>> SharedByManyOfKind(AppDbContext db, string kind, Int64 userID, List<byte[]> hashes, List<Int64> excluded, int maxOwners) =>
			db.Devices.Where(d => d.Kind == kind && d.UserID != userID && !excluded.Contains(d.UserID) && hashes.Contains(d.ValueHmac))
				.GroupBy(d => d.ValueHmac).Where(g => g.Count() > maxOwners).Select(g => g.Key).ToListAsync();

		// Which of these owners hold one of the hashes under this kind
		public Task<List<Int64>> OwnersAmong(AppDbContext db, string kind, List<Int64> owners, List<byte[]> hashes) =>
			db.Devices.Where(d => d.Kind == kind && owners.Contains(d.UserID) && hashes.Contains(d.ValueHmac)).Select(d => d.UserID).Distinct().ToListAsync();

		// Returns the machine of the sign-in, null when it has none or the registration failed
		public async Task<long?> RegisterUserDevice(AppDbContext db, long userId, string hwid_0, string hwid_1, string hwid_2, string ipAddr)
		{
			try
			{
				// Genuine clients end these values with a marker suffix
				if (!hwid_0.EndsWith("YY", StringComparison.OrdinalIgnoreCase))
				{
					await antiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 0");
				}

				if (!hwid_1.EndsWith("ZZ", StringComparison.OrdinalIgnoreCase))
				{
					await antiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 1");
				}

				if (!hwid_2.EndsWith("ZZ", StringComparison.OrdinalIgnoreCase))
				{
					await antiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 2");
				}

				var seen = new List<(string Kind, byte[] Value, string? Raw)>();
				if (DeviceHasher.IsMeaningful(hwid_0)) seen.Add((DeviceKinds.MachineGuid, DeviceHasher.HashRaw(hwid_0), DeviceHasher.NormalizeRaw(hwid_0)));
				if (DeviceHasher.IsMeaningful(hwid_1)) seen.Add((DeviceKinds.Mac, DeviceHasher.HashRaw(hwid_1), DeviceHasher.NormalizeRaw(hwid_1)));
				if (DeviceHasher.IsMeaningful(hwid_2)) seen.Add((DeviceKinds.VolumeSerial, DeviceHasher.HashRaw(hwid_2), DeviceHasher.NormalizeRaw(hwid_2)));

				foreach (var (kind, value, raw) in seen)
				{
					await Touch(db, userId, kind, value, raw);
				}
				return await Database.Machines.SignIn(db, userId, seen.Select(s => (s.Kind, s.Value)).ToList(), ipAddr);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RegisterUserDevice failed");
				return null;
			}
		}

		// The visitor id a sign-up or sign-in page sent, a weak signal kept like the game client identifiers
		public async Task RegisterBrowserFingerprint(AppDbContext db, long userId, string? visitorId)
		{
			string? id = GenOnlineService.Identity.BrowserFingerprints.Clean(visitorId);
			if (id == null)
			{
				return;
			}
			try
			{
				await Touch(db, userId, DeviceKinds.BrowserFingerprint, DeviceHasher.HashRaw(id), DeviceHasher.NormalizeRaw(id));
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RegisterBrowserFingerprint failed");
			}
		}

		private async Task Touch(AppDbContext db, long userId, string kind, byte[] value, string? raw)
		{
			DateTime now = DateTime.UtcNow;

			int updated = await db.Devices
				.Where(d => d.UserID == userId && d.Kind == kind && d.ValueHmac == value)
				.ExecuteUpdateAsync(s => s
					.SetProperty(d => d.LastSeenAt, now)
					// Fills rows stored before raw values were kept
					.SetProperty(d => d.ValueRaw, d => d.ValueRaw ?? raw));

			if (updated > 0)
			{
				return;
			}

			db.Devices.Add(new Device { UserID = userId, Kind = kind, ValueHmac = value, ValueRaw = raw, FirstSeenAt = now, LastSeenAt = now });

			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// A concurrent sign-in inserted the row first
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}
	}
}
