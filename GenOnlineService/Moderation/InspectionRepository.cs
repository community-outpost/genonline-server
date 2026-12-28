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
using static Database.StaffInspection;

namespace GenOnlineService
{
	// The devices, machines, addresses and possible duplicates of an account; every list is capped in the database
	public sealed class InspectionRepository
	{
		public async Task<List<InspectedDevice>> GetDevices(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			List<Device> rows = await db.Devices.AsNoTracking()
				.Where(d => d.UserID == userID)
				.OrderByDescending(d => d.LastSeenAt)
				.ThenBy(d => d.ID)
				.Take(MaximumRows)
				.ToListAsync(cancellationToken);
			return rows.Select(d => new InspectedDevice(d.Kind, FingerprintOf(d.ValueHmac), d.FirstSeenAt, d.LastSeenAt, KeyOf(d.ValueHmac), d.ValueRaw)).ToList();
		}

		public async Task<List<InspectedMachine>> GetMachines(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			List<Machine> machines = await db.Machines.AsNoTracking()
				.Where(m => m.UserID == userID)
				.OrderByDescending(m => m.LastSeenAt)
				.ThenBy(m => m.ID)
				.Take(MaximumRows)
				.ToListAsync(cancellationToken);
			List<long> ids = machines.Select(m => m.ID).ToList();
			ILookup<long, MachineAddress> addresses = (await db.MachineAddresses.AsNoTracking()
				.Where(a => ids.Contains(a.MachineID))
				.ToListAsync(cancellationToken))
				.ToLookup(a => a.MachineID);
			List<long> deviceIDs = machines.SelectMany(m => new[] { m.MachineGuidID, m.MacID, m.VolumeSerialID }).OfType<long>().Distinct().ToList();
			Dictionary<long, string> keys = (await db.Devices.AsNoTracking().Where(d => deviceIDs.Contains(d.ID)).Select(d => new { d.ID, d.ValueHmac }).ToListAsync(cancellationToken))
				.ToDictionary(d => d.ID, d => KeyOf(d.ValueHmac));

			// the matches of the account only, newest first, so a machine with more than the cap of them shows the latest
			var played = await (
				from p in db.MatchPlayers.AsNoTracking()
				where p.UserId == userID && p.SessionEventId != null
				join e in db.SessionEvents.AsNoTracking() on p.SessionEventId!.Value equals e.ID
				where e.MachineID != null && ids.Contains(e.MachineID.Value)
				join m in db.Matches.AsNoTracking() on p.MatchId equals m.Id
				orderby m.StartedAt descending, m.Id descending
				select new { MachineID = e.MachineID!.Value, MatchID = m.Id, m.StartedAt })
				.Take(MaximumRows * MaximumMachineMatches)
				.ToListAsync(cancellationToken);
			ILookup<long, MachineMatch> matches = played.ToLookup(p => p.MachineID, p => new MachineMatch(p.MatchID, p.StartedAt));

			return machines.Select(m => new InspectedMachine(
				new[] { m.MachineGuidID, m.MacID, m.VolumeSerialID }.OfType<long>().Where(keys.ContainsKey).Select(id => keys[id]).ToList(),
				m.FirstSeenAt,
				m.LastSeenAt,
				addresses[m.ID].OrderByDescending(a => a.LastSeenAt).Take(MaximumRows).Select(a => new InspectedMachineAddress(a.Ip, a.FirstSeenAt, a.LastSeenAt, a.SignIns)).ToList(),
				matches[m.ID].Take(MaximumMachineMatches).ToList()))
				.ToList();
		}

		// The session of every human slot of a match by user id, none for a slot whose event was purged or never recorded
		public async Task<Dictionary<long, MatchSession>> GetMatchSessions(AppDbContext db, long matchID, CancellationToken cancellationToken = default)
		{
			var rows = await (
				from p in db.MatchPlayers.AsNoTracking()
				where p.MatchId == matchID && p.UserId != null && p.SessionEventId != null
				join e in db.SessionEvents.AsNoTracking() on p.SessionEventId!.Value equals e.ID
				select new { UserID = p.UserId!.Value, e.Ip, e.Country, e.MachineID })
				.ToListAsync(cancellationToken);
			List<long> machineIDs = rows.Select(r => r.MachineID).OfType<long>().Distinct().ToList();
			Dictionary<long, Machine> machines = await db.Machines.AsNoTracking().Where(m => machineIDs.Contains(m.ID)).ToDictionaryAsync(m => m.ID, cancellationToken);
			List<long> deviceIDs = machines.Values.SelectMany(m => new[] { m.MachineGuidID, m.MacID, m.VolumeSerialID }).OfType<long>().Distinct().ToList();
			Dictionary<long, Device> devices = await db.Devices.AsNoTracking().Where(d => deviceIDs.Contains(d.ID)).ToDictionaryAsync(d => d.ID, cancellationToken);

			return rows.GroupBy(r => r.UserID).ToDictionary(g => g.Key, g =>
			{
				var row = g.First();
				IReadOnlyList<MatchSessionDevice> found = row.MachineID is long id && machines.TryGetValue(id, out Machine? machine)
					? new[] { machine.MachineGuidID, machine.MacID, machine.VolumeSerialID }.OfType<long>().Where(devices.ContainsKey)
						.Select(d => new MatchSessionDevice(devices[d].Kind, FingerprintOf(devices[d].ValueHmac), KeyOf(devices[d].ValueHmac))).ToList()
					: [];
				return new MatchSession(found, row.Ip, row.Country);
			});
		}

		public async Task<List<InspectedAddress>> GetAddresses(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var rows = await db.SessionEvents.AsNoTracking()
				.Where(e => e.UserID == userID && e.Ip != "")
				.GroupBy(e => e.Ip)
				.Select(g => new { Ip = g.Key, Country = g.Max(e => e.Country), First = g.Min(e => e.CreatedAt), Last = g.Max(e => e.CreatedAt), Events = g.Count() })
				.OrderByDescending(a => a.Last)
				.Take(MaximumRows)
				.ToListAsync(cancellationToken);
			return rows.Select(a => new InspectedAddress(a.Ip, a.Country, a.First, a.Last, a.Events)).ToList();
		}

		public async Task<LastSession?> GetLastSession(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			SessionEvent? row = await db.SessionEvents.AsNoTracking()
				.Where(e => e.UserID == userID && e.Result == SessionEventResults.Ok)
				.OrderByDescending(e => e.CreatedAt)
				.ThenByDescending(e => e.ID)
				.FirstOrDefaultAsync(cancellationToken);
			return row == null ? null : new LastSession(row.CreatedAt, row.Ip, row.Country, row.Client);
		}

		// Device matches first, then accounts that only share an address, a hint for staff, never proof
		public async Task<List<DuplicateAccount>> GetDuplicates(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var byDevice = await (
				from mine in db.Devices.AsNoTracking()
				join other in db.Devices.AsNoTracking() on new { mine.Kind, mine.ValueHmac } equals new { other.Kind, other.ValueHmac }
				where mine.UserID == userID && other.UserID != userID
				group other by other.UserID into matches
				select new { UserID = matches.Key, Shared = matches.Count(), Last = matches.Max(o => o.LastSeenAt) })
				.OrderByDescending(m => m.Shared)
				.ThenByDescending(m => m.Last)
				.Take(MaximumDuplicates)
				.ToListAsync(cancellationToken);
			List<long> deviceUsers = byDevice.Select(m => m.UserID).ToList();
			ILookup<long, string> kinds = (await (
				from mine in db.Devices.AsNoTracking()
				join other in db.Devices.AsNoTracking() on new { mine.Kind, mine.ValueHmac } equals new { other.Kind, other.ValueHmac }
				where mine.UserID == userID && deviceUsers.Contains(other.UserID)
				select new { other.UserID, other.Kind })
				.Distinct()
				.ToListAsync(cancellationToken))
				.OrderBy(k => k.Kind, StringComparer.Ordinal)
				.ToLookup(k => k.UserID, k => k.Kind);

			IQueryable<string> addresses = db.SessionEvents.AsNoTracking().Where(e => e.UserID == userID && e.Ip != "").Select(e => e.Ip).Distinct();
			var byAddress = await db.SessionEvents.AsNoTracking()
				.Where(e => e.UserID != userID && addresses.Contains(e.Ip))
				.GroupBy(e => e.UserID)
				.Select(g => new { UserID = g.Key, Shared = g.Select(e => e.Ip).Distinct().Count(), Last = g.Max(e => e.CreatedAt) })
				.OrderByDescending(m => m.Last)
				.Take(MaximumDuplicates)
				.ToListAsync(cancellationToken);

			HashSet<long> strong = byDevice.Select(m => m.UserID).ToHashSet();
			var matched = byDevice.Select(m => (m.UserID, Match: DuplicateMatches.Device, m.Shared, m.Last))
				.Concat(byAddress.Where(m => !strong.Contains(m.UserID)).Select(m => (m.UserID, Match: DuplicateMatches.Ip, m.Shared, m.Last)))
				.Take(MaximumDuplicates)
				.ToList();

			List<long> ids = matched.Select(m => m.UserID).ToList();
			DateTime now = DateTime.UtcNow;
			var users = await db.Users.AsNoTracking()
				.Where(u => ids.Contains(u.ID))
				.Select(u => new
				{
					u.ID,
					u.Username,
					u.NameTag,
					u.State,
					Sanctions = db.Sanctions.Where(s => s.UserID == u.ID && s.Type != SanctionTypes.Kick && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
						.Select(s => new { s.Type, s.ExpiresAt }).ToList()
				})
				.ToDictionaryAsync(u => u.ID, cancellationToken);

			// a row of a removed account names nobody
			return matched.Where(m => users.ContainsKey(m.UserID))
				.Select(m => new DuplicateAccount(m.UserID, users[m.UserID].Username, users[m.UserID].NameTag, users[m.UserID].State, m.Match, m.Shared, m.Last, kinds[m.UserID].ToList(),
					// bans first, then the longest
					users[m.UserID].Sanctions.OrderByDescending(s => s.Type == SanctionTypes.Ban).ThenByDescending(s => s.ExpiresAt ?? DateTime.MaxValue)
						.Select(s => new DuplicateSanction(s.Type, s.ExpiresAt)).ToList()))
				.ToList();
		}

		// The kept raw value of a device value, when one is kept
		public Task<string?> RawValueOf(AppDbContext db, string kind, byte[] hash, CancellationToken cancellationToken = default) =>
			db.Devices.AsNoTracking().Where(d => d.Kind == kind && d.ValueHmac == hash && d.ValueRaw != null).Select(d => d.ValueRaw).FirstOrDefaultAsync(cancellationToken);
	}
}
