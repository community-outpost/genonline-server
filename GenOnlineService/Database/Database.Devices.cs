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
using System.Security.Cryptography;
using System.Text;

public static class DeviceKinds
{
	public const string MachineGuid = "machine_guid";
	public const string Mac = "mac";
	public const string VolumeSerial = "volume_serial";
	public const string BrowserFingerprint = "browser_fp";
}

public static class SessionEventKinds
{
	public const string Start = "start";
	public const string Refresh = "refresh";
	public const string End = "end";
	public const string Denied = "denied";
}

public static class SessionEventResults
{
	public const string Ok = "ok";
}

// the HMAC matches devices, the raw value is for staff review
public class Device
{
	public const int ValueHmacLength = 32;
	public const int ValueRawLength = 64;

	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Kind { get; set; } = String.Empty;
	public byte[] ValueHmac { get; set; } = Array.Empty<byte>();
	public string? ValueRaw { get; set; }
	public DateTime FirstSeenAt { get; set; } = DateTime.UnixEpoch;
	public DateTime LastSeenAt { get; set; } = DateTime.UnixEpoch;
}

// The identifiers one sign-in sent together, one physical computer as far as the service can tell
public class Machine
{
	public const int IdentifiersKeyLength = 64;

	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public Int64? MachineGuidID { get; set; }
	public Int64? MacID { get; set; }
	public Int64? VolumeSerialID { get; set; }
	// The three device ids joined by dots, empty for an identifier the client did not send, unique per account
	public string IdentifiersKey { get; set; } = String.Empty;
	public DateTime FirstSeenAt { get; set; } = DateTime.UnixEpoch;
	public DateTime LastSeenAt { get; set; } = DateTime.UnixEpoch;

	public static string KeyOf(long? machineGuidID, long? macID, long? volumeSerialID) => $"{machineGuidID}.{macID}.{volumeSerialID}";
}

public class MachineAddress
{
	public Int64 MachineID { get; set; }
	public string Ip { get; set; } = String.Empty;
	public DateTime FirstSeenAt { get; set; } = DateTime.UnixEpoch;
	public DateTime LastSeenAt { get; set; } = DateTime.UnixEpoch;
	public int SignIns { get; set; }
}

public class SessionEvent
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	// The machine of the game client session this event started or refreshed, null for other events and after the machine is removed
	public Int64? MachineID { get; set; }
	public string Kind { get; set; } = String.Empty;
	public string Result { get; set; } = String.Empty;
	public string Client { get; set; } = String.Empty;
	public string ClientVersion { get; set; } = String.Empty;
	public string? ExeCrc { get; set; }
	public string Ip { get; set; } = String.Empty;
	public string? Country { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
	public void Configure(EntityTypeBuilder<Device> builder)
	{
		builder.ToTable("devices");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.Kind, e.ValueHmac }).IsUnique().HasDatabaseName("ux_devices_user_kind_value");
		builder.HasIndex(e => new { e.Kind, e.ValueHmac }).HasDatabaseName("ix_devices_kind_value");
		builder.HasIndex(e => e.LastSeenAt).HasDatabaseName("ix_devices_last_seen_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16);
		builder.Property(e => e.ValueHmac).HasColumnName("value_hmac").HasMaxLength(Device.ValueHmacLength).IsFixedLength();
		builder.Property(e => e.ValueRaw).HasColumnName("value_raw").HasMaxLength(Device.ValueRawLength);
		builder.Property(e => e.FirstSeenAt).HasColumnName("first_seen_at");
		builder.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
	}
}

public class MachineConfiguration : IEntityTypeConfiguration<Machine>
{
	public void Configure(EntityTypeBuilder<Machine> builder)
	{
		builder.ToTable("machines");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.IdentifiersKey }).IsUnique().HasDatabaseName("ux_machines_user_identifiers");
		builder.HasIndex(e => e.LastSeenAt).HasDatabaseName("ix_machines_last_seen_at");
		builder.HasOne<Device>().WithMany().HasForeignKey(e => e.MachineGuidID).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Device>().WithMany().HasForeignKey(e => e.MacID).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Device>().WithMany().HasForeignKey(e => e.VolumeSerialID).OnDelete(DeleteBehavior.Cascade);

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.MachineGuidID).HasColumnName("machine_guid_id");
		builder.Property(e => e.MacID).HasColumnName("mac_id");
		builder.Property(e => e.VolumeSerialID).HasColumnName("volume_serial_id");
		builder.Property(e => e.IdentifiersKey).HasColumnName("identifiers_key").HasMaxLength(Machine.IdentifiersKeyLength);
		builder.Property(e => e.FirstSeenAt).HasColumnName("first_seen_at");
		builder.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
	}
}

public class MachineAddressConfiguration : IEntityTypeConfiguration<MachineAddress>
{
	public void Configure(EntityTypeBuilder<MachineAddress> builder)
	{
		builder.ToTable("machine_addresses");

		builder.HasKey(e => new { e.MachineID, e.Ip });
		builder.HasIndex(e => e.LastSeenAt).HasDatabaseName("ix_machine_addresses_last_seen_at");
		builder.HasOne<Machine>().WithMany().HasForeignKey(e => e.MachineID).OnDelete(DeleteBehavior.Cascade);

		builder.Property(e => e.MachineID).HasColumnName("machine_id");
		builder.Property(e => e.Ip).HasColumnName("ip").HasMaxLength(45);
		builder.Property(e => e.FirstSeenAt).HasColumnName("first_seen_at");
		builder.Property(e => e.LastSeenAt).HasColumnName("last_seen_at");
		builder.Property(e => e.SignIns).HasColumnName("sign_ins");
	}
}

public class SessionEventConfiguration : IEntityTypeConfiguration<SessionEvent>
{
	public void Configure(EntityTypeBuilder<SessionEvent> builder)
	{
		builder.ToTable("session_events");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.CreatedAt }).HasDatabaseName("ix_session_events_user_created");
		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_session_events_created_at");

		builder.HasIndex(e => new { e.Ip, e.UserID }).HasDatabaseName("ix_session_events_ip_user");

		builder.HasIndex(e => new { e.Country, e.UserID, e.CreatedAt }).HasDatabaseName("ix_session_events_country_user");
		builder.HasIndex(e => e.MachineID).HasDatabaseName("ix_session_events_machine_id");
		builder.HasOne<Machine>().WithMany().HasForeignKey(e => e.MachineID).OnDelete(DeleteBehavior.SetNull);

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.MachineID).HasColumnName("machine_id");
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16);
		builder.Property(e => e.Result).HasColumnName("result").HasMaxLength(32);
		builder.Property(e => e.Client).HasColumnName("client").HasMaxLength(32);
		builder.Property(e => e.ClientVersion).HasColumnName("client_version").HasMaxLength(32);
		builder.Property(e => e.ExeCrc).HasColumnName("exe_crc").HasMaxLength(16);
		builder.Property(e => e.Ip).HasColumnName("ip").HasMaxLength(45);
		builder.Property(e => e.Country).HasColumnName("country").HasMaxLength(2).IsFixedLength();
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

// Device values are HMAC-SHA-256 of their upper-case MD5 hex, the form every old row has, so imported and new rows compare equal
public static class DeviceHasher
{
	public const int KeyLength = 32;
	public const string DefaultKeyPath = "data/device_hmac.key";

	private static byte[]? s_key;

	public static bool IsInitialized => s_key != null;

	public static string GetKeyPath(IConfiguration config)
	{
		string? path = config.GetSection("Devices").GetValue<string>("hmac_key_path");
		return String.IsNullOrWhiteSpace(path) ? DefaultKeyPath : path;
	}

	public static bool Initialize(string path)
	{
		bool created = false;

		if (!File.Exists(path))
		{
			string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
			if (!String.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}

			byte[] fresh = RandomNumberGenerator.GetBytes(KeyLength);

			// CreateNew never overwrites a key another process wrote first
			try
			{
				using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
				byte[] text = Encoding.ASCII.GetBytes(Convert.ToBase64String(fresh));
				stream.Write(text);
				created = true;
			}
			catch (IOException) when (File.Exists(path))
			{
			}
		}

		byte[] key;
		try
		{
			key = Convert.FromBase64String(File.ReadAllText(path).Trim());
		}
		catch (FormatException)
		{
			throw new InvalidOperationException($"The device HMAC key at {path} is not base64.");
		}

		if (key.Length < KeyLength)
		{
			throw new InvalidOperationException($"The device HMAC key at {path} is {key.Length} bytes, at least {KeyLength} are required.");
		}

		s_key = key;
		return created;
	}

	public static byte[] HashRaw(string rawValue)
	{
		return HashLegacyMd5(Helpers.ComputeMD5Hash(rawValue));
	}

	// Any other identifier (IdentifierHashes): its own input form, so it never equals a device value's hash
	public static byte[] HashIdentifier(string value)
	{
		byte[] key = s_key ?? throw new InvalidOperationException("DeviceHasher is not initialized.");
		return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));
	}

	public static byte[] HashLegacyMd5(string md5Hex)
	{
		byte[] key = s_key ?? throw new InvalidOperationException("DeviceHasher is not initialized.");
		return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(md5Hex.ToUpperInvariant()));
	}

	// Clients send NONE when they cannot read a value; it identifies nothing
	public static bool IsMeaningful(string? rawValue)
	{
		return !String.IsNullOrWhiteSpace(rawValue) && !rawValue.Equals("NONE", StringComparison.OrdinalIgnoreCase);
	}

	public static string? NormalizeRaw(string? rawValue)
	{
		if (!IsMeaningful(rawValue))
		{
			return null;
		}

		string cleaned = TextSanitizer.Clean(rawValue!.Trim().ToUpperInvariant(), Device.ValueRawLength);
		return cleaned.Length == 0 ? null : cleaned;
	}
}

namespace Database
{
	public static class UserDevices
	{
		private static readonly ILogger s_log = AppLog.For(typeof(UserDevices));

		public static Task<int> DeleteOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Devices.Where(d => d.UserID == userID).ExecuteDeleteAsync(cancellationToken);

		// Keeps the hashes for evasion matching and drops the raw values
		public static Task<int> ClearRawValues(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Devices.Where(d => d.UserID == userID).ExecuteUpdateAsync(s => s.SetProperty(d => d.ValueRaw, (string?)null), cancellationToken);

		public static async Task<List<(string Kind, byte[] ValueHmac, string? ValueRaw)>> ValuesOf(AppDbContext db, Int64 userID) =>
			(await db.Devices.Where(d => d.UserID == userID).Select(d => new { d.Kind, d.ValueHmac, d.ValueRaw }).ToListAsync())
			.Select(d => (d.Kind, d.ValueHmac, d.ValueRaw)).ToList();

		// The kind and hash of each stored device with one of these hashes
		public static async Task<List<(string Kind, byte[] ValueHmac)>> KnownValues(AppDbContext db, List<byte[]> hashes) =>
			(await db.Devices.AsNoTracking().Where(d => hashes.Contains(d.ValueHmac)).Select(d => new { d.Kind, d.ValueHmac }).Distinct().ToListAsync())
			.Select(d => (d.Kind, d.ValueHmac)).ToList();

		// The kind and hash of these values that more than maxOwners other accounts hold, counting no owner the excluded query returns
		public static async Task<List<(string Kind, byte[] ValueHmac)>> SharedByMany(AppDbContext db, Int64 userID, List<byte[]> hashes, IQueryable<Int64> excluded, int maxOwners) =>
			(await db.Devices.Where(d => d.UserID != userID && hashes.Contains(d.ValueHmac) && !excluded.Contains(d.UserID))
				.GroupBy(d => new { d.Kind, d.ValueHmac }).Where(g => g.Count() > maxOwners).Select(g => g.Key).ToListAsync())
			.Select(k => (k.Kind, k.ValueHmac)).ToList();

		// The hashes of one kind that more than maxOwners other accounts hold, counting no excluded owner
		public static Task<List<byte[]>> SharedByManyOfKind(AppDbContext db, string kind, Int64 userID, List<byte[]> hashes, List<Int64> excluded, int maxOwners) =>
			db.Devices.Where(d => d.Kind == kind && d.UserID != userID && !excluded.Contains(d.UserID) && hashes.Contains(d.ValueHmac))
				.GroupBy(d => d.ValueHmac).Where(g => g.Count() > maxOwners).Select(g => g.Key).ToListAsync();

		// Which of these owners hold one of the hashes under this kind
		public static Task<List<Int64>> OwnersAmong(AppDbContext db, string kind, List<Int64> owners, List<byte[]> hashes) =>
			db.Devices.Where(d => d.Kind == kind && owners.Contains(d.UserID) && hashes.Contains(d.ValueHmac)).Select(d => d.UserID).Distinct().ToListAsync();

		// Returns the machine of the sign-in, null when it has none or the registration failed
		public static async Task<long?> RegisterUserDevice(AppDbContext db, long userId, string hwid_0, string hwid_1, string hwid_2, string ipAddr)
		{
			try
			{
				// Genuine clients end these values with a marker suffix
				if (!hwid_0.EndsWith("YY", StringComparison.OrdinalIgnoreCase))
				{
					await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 0");
				}

				if (!hwid_1.EndsWith("ZZ", StringComparison.OrdinalIgnoreCase))
				{
					await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 1");
				}

				if (!hwid_2.EndsWith("ZZ", StringComparison.OrdinalIgnoreCase))
				{
					await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userId, 0, "Logged in with potentially spoofed HWID 2");
				}

				var seen = new List<(string Kind, byte[] Value, string? Raw)>();
				if (DeviceHasher.IsMeaningful(hwid_0)) seen.Add((DeviceKinds.MachineGuid, DeviceHasher.HashRaw(hwid_0), DeviceHasher.NormalizeRaw(hwid_0)));
				if (DeviceHasher.IsMeaningful(hwid_1)) seen.Add((DeviceKinds.Mac, DeviceHasher.HashRaw(hwid_1), DeviceHasher.NormalizeRaw(hwid_1)));
				if (DeviceHasher.IsMeaningful(hwid_2)) seen.Add((DeviceKinds.VolumeSerial, DeviceHasher.HashRaw(hwid_2), DeviceHasher.NormalizeRaw(hwid_2)));

				foreach (var (kind, value, raw) in seen)
				{
					await Touch(db, userId, kind, value, raw);
				}
				return await Machines.SignIn(db, userId, seen.Select(s => (s.Kind, s.Value)).ToList(), ipAddr);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "RegisterUserDevice failed");
				return null;
			}
		}

		// The visitor id a sign-up or sign-in page sent, a weak signal kept like the game client identifiers
		public static async Task RegisterBrowserFingerprint(AppDbContext db, long userId, string? visitorId)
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

		private static async Task Touch(AppDbContext db, long userId, string kind, byte[] value, string? raw)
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

	public static class Machines
	{
		// Which of these owners had a machine on the address since the given time
		public static Task<List<Int64>> OwnersSeenAt(AppDbContext db, List<Int64> owners, string ip, DateTime since) =>
			(from a in db.MachineAddresses
				join m in db.Machines on a.MachineID equals m.ID
				where owners.Contains(m.UserID) && a.Ip == ip && a.LastSeenAt >= since
				select m.UserID).Distinct().ToListAsync();

		// Finds or adds the machine of the identifiers a sign-in sent, after their device rows, counts the sign-in on its address and
		// returns the machine, null when the sign-in sent no identifier
		public static async Task<long?> SignIn(AppDbContext db, long userId, IReadOnlyList<(string Kind, byte[] Value)> seen, string ipAddr)
		{
			if (seen.Count == 0)
			{
				return null;
			}

			List<byte[]> hashes = seen.Select(s => s.Value).ToList();
			var rows = await db.Devices.AsNoTracking()
				.Where(d => d.UserID == userId && hashes.Contains(d.ValueHmac))
				.Select(d => new { d.ID, d.Kind, d.ValueHmac })
				.ToListAsync();
			long? IdOf(string kind) => seen.Where(s => s.Kind == kind)
				.Select(s => rows.FirstOrDefault(r => r.Kind == kind && r.ValueHmac.AsSpan().SequenceEqual(s.Value))?.ID).FirstOrDefault();
			long? guid = IdOf(DeviceKinds.MachineGuid), mac = IdOf(DeviceKinds.Mac), volume = IdOf(DeviceKinds.VolumeSerial);
			if (guid == null && mac == null && volume == null)
			{
				return null;
			}

			DateTime now = DateTime.UtcNow;
			string key = Machine.KeyOf(guid, mac, volume);
			long? machineID = await IdOfMachine(db, userId, key, now);
			if (machineID == null)
			{
				db.Machines.Add(new Machine { UserID = userId, MachineGuidID = guid, MacID = mac, VolumeSerialID = volume, IdentifiersKey = key, FirstSeenAt = now, LastSeenAt = now });
				await AddOnce(db);
				machineID = await IdOfMachine(db, userId, key, now);
				if (machineID == null)
				{
					return null;
				}
			}

			string ip = TextSanitizer.Clean(ipAddr ?? "", 45);
			if (ip.Length == 0)
			{
				return machineID;
			}
			int updated = await db.MachineAddresses
				.Where(a => a.MachineID == machineID && a.Ip == ip)
				.ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenAt, now).SetProperty(a => a.SignIns, a => a.SignIns + 1));
			if (updated == 0)
			{
				db.MachineAddresses.Add(new MachineAddress { MachineID = machineID.Value, Ip = ip, FirstSeenAt = now, LastSeenAt = now, SignIns = 1 });
				await AddOnce(db);
			}
			return machineID;
		}

		private static async Task<long?> IdOfMachine(AppDbContext db, long userId, string key, DateTime now)
		{
			long? id = await db.Machines.AsNoTracking().Where(m => m.UserID == userId && m.IdentifiersKey == key).Select(m => (long?)m.ID).FirstOrDefaultAsync();
			if (id != null)
			{
				await db.Machines.Where(m => m.ID == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.LastSeenAt, now));
			}
			return id;
		}

		// A concurrent sign-in may insert the same row first
		private static async Task AddOnce(AppDbContext db)
		{
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}
	}

	public static class SessionEvents
	{
		// Returns the id of the event row
		public static async Task<long> Record(AppDbContext db, long userId, string kind, string result, string client, string ipAddr, string? country, long? machineID = null)
		{
			var row = new SessionEvent
			{
				UserID = userId,
				MachineID = machineID,
				Kind = kind,
				Result = result,
				Client = TextSanitizer.Clean(client, 32),
				ClientVersion = String.Empty,
				Ip = TextSanitizer.Clean(ipAddr, 45),
				Country = country is { Length: 2 } ? country.ToUpperInvariant() : null,
				CreatedAt = DateTime.UtcNow
			};
			db.SessionEvents.Add(row);

			try
			{
				await db.SaveChangesAsync();
				return row.ID;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}
	}

	// A stored device as staff see it: a short fingerprint of the keyed hash. Key is the whole keyed hash for the
	// investigation search; ValueRaw looks up a MAC vendor and leaves the host only on an audited reveal (inspection ?raw=true)
	public sealed record InspectedDevice(string Kind, string Fingerprint, DateTime FirstSeenAt, DateTime LastSeenAt, string Key, string? ValueRaw);

	public sealed record InspectedMachineAddress(string Ip, DateTime FirstSeenAt, DateTime LastSeenAt, int SignIns);

	public sealed record MachineMatch(long MatchID, DateTime StartedAt);

	// The device keys of one machine, with every address it signed in from, latest first, and the latest matches the account played on it
	public sealed record InspectedMachine(IReadOnlyList<string> Keys, DateTime FirstSeenAt, DateTime LastSeenAt, IReadOnlyList<InspectedMachineAddress> Addresses, IReadOnlyList<MachineMatch> Matches);

	public sealed record MatchSessionDevice(string Kind, string Fingerprint, string Key);

	// The device and address of the game session that played a match slot
	public sealed record MatchSession(IReadOnlyList<MatchSessionDevice> Devices, string Ip, string? Country);

	public sealed record InspectedAddress(string Ip, string? Country, DateTime FirstSeenAt, DateTime LastSeenAt, int Events);

	public sealed record LastSession(DateTime At, string Ip, string? Country, string Client);

	// Another account seen on the same device or only on the same address, Shared counts the devices or addresses in common
	// and Kinds names the device kinds that matched, empty for an address match
	public sealed record DuplicateAccount(long UserID, string Name, int NameTag, string State, string Match, int Shared, DateTime LastSeenAt, IReadOnlyList<string> Kinds, IReadOnlyList<DuplicateSanction> Sanctions);

	// An active ban or mute of a duplicate account, no ExpiresAt for one with no end
	public sealed record DuplicateSanction(string Type, DateTime? ExpiresAt);

	public static class DuplicateMatches
	{
		public const string Device = "device";
		public const string Ip = "ip";
	}

	// Every list is capped in the database.
	public static class StaffInspection
	{
		public const int MaximumRows = 100;
		public const int MaximumDuplicates = 50;
		public const int MaximumMachineMatches = 5;
		public const int FingerprintBytes = 4;

		public static string FingerprintOf(byte[] valueHmac) => Convert.ToHexString(valueHmac, 0, Math.Min(FingerprintBytes, valueHmac.Length)).ToLowerInvariant();

		// The whole keyed hash in hex, the device key the investigation search takes; never the raw value
		public static string KeyOf(byte[] valueHmac) => Convert.ToHexString(valueHmac).ToLowerInvariant();

		// shortcut: the queries live on InspectionRepository; this forwards for the match page, gone when the matches take repositories
		private static readonly InspectionRepository s_inspection = new();

		public static Task<Dictionary<long, MatchSession>> GetMatchSessions(AppDbContext db, long matchID, CancellationToken cancellationToken = default) => s_inspection.GetMatchSessions(db, matchID, cancellationToken);
	}

	// Devices are kept 90 days after they were last seen, or for as long as a ban on their account lasts (to find ban
	// evasion), and so are the machines that group them; session events and machine addresses 90 days (Privacy Policy)
	public static class Retention
	{
		public static readonly TimeSpan DeviceRetention = TimeSpan.FromDays(90);
		public static readonly TimeSpan SessionEventRetention = TimeSpan.FromDays(90);

		public static async Task<(int Devices, int SessionEvents)> Purge(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime deviceCutoff = utcNow - DeviceRetention;
			DateTime eventCutoff = utcNow - SessionEventRetention;

			IQueryable<Int64> banned = Moderation.ActiveSanctions(db, SanctionTypes.Ban, utcNow).Select(s => s.UserID);
			int devices = await db.Devices.Where(d => d.LastSeenAt < deviceCutoff && !banned.Contains(d.UserID)).ExecuteDeleteAsync(cancellationToken);
			await db.Machines.Where(m => m.LastSeenAt < deviceCutoff && !banned.Contains(m.UserID)).ExecuteDeleteAsync(cancellationToken);
			int events = await db.SessionEvents.Where(e => e.CreatedAt < eventCutoff).ExecuteDeleteAsync(cancellationToken);
			await db.MachineAddresses.Where(a => a.LastSeenAt < eventCutoff).ExecuteDeleteAsync(cancellationToken);

			return (devices, events);
		}
	}
}
