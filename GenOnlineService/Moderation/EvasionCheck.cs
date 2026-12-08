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

using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.Realtime;
using GenOnlineService.Rules;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	public static class EvasionSignalKinds
	{
		public const string MachineGuid = DeviceKinds.MachineGuid;
		public const string VolumeSerial = DeviceKinds.VolumeSerial;
		public const string Mac = DeviceKinds.Mac;
		public const string BrowserFingerprint = DeviceKinds.BrowserFingerprint;
		public const string Email = "email";
		public const string Ip = "ip";

		// Only these come from the game client, so only they can justify an automatic ban
		public static bool IsHardware(string kind) => kind is MachineGuid or VolumeSerial or Mac;
	}

	// The "Evasion" configuration section
	public sealed class EvasionSettings
	{
		public bool Enabled { get; set; } = true;
		public bool AutoBan { get; set; } = true;
		public int AutoThreshold { get; set; } = 60;
		public int ReviewThreshold { get; set; } = 30;
		public int IpWindowHours { get; set; } = 24;
		public int MachineGuidWeight { get; set; } = 40;
		public int VolumeSerialWeight { get; set; } = 25;
		public int MacWeight { get; set; } = 15;
		public int BrowserFingerprintWeight { get; set; } = 15;
		public int EmailWeight { get; set; } = 20;
		public int IpWeight { get; set; } = 10;
		// A value more accounts than this already share is generic (a cloned Windows image, a hypervisor's default), not one machine
		public int MaxSharedOwners { get; set; } = 3;

		public int WeightOf(string kind) => kind switch
		{
			EvasionSignalKinds.MachineGuid => MachineGuidWeight,
			EvasionSignalKinds.VolumeSerial => VolumeSerialWeight,
			EvasionSignalKinds.Mac => MacWeight,
			EvasionSignalKinds.BrowserFingerprint => BrowserFingerprintWeight,
			EvasionSignalKinds.Email => EmailWeight,
			EvasionSignalKinds.Ip => IpWeight,
			_ => 0
		};
	}

	public static class EvasionCheck
	{
		private static readonly ILogger s_log = AppLog.For(typeof(EvasionCheck));
		private static EvasionSettings s_settings = new();
		private static IDbContextFactory<AppDbContext>? s_factory;

		public static void Configure(EvasionSettings settings, IDbContextFactory<AppDbContext> factory)
		{
			s_settings = settings;
			s_factory = factory;
		}

		// Lowercase, no +tag, and no dots in the local part for the Google domains, which ignore them
		public static string? NormalizeEmail(string? email)
		{
			int at = email?.LastIndexOf('@') ?? -1;
			if (email == null || at <= 0 || at == email.Length - 1)
			{
				return null;
			}
			string local = email.Substring(0, at).Trim().ToLowerInvariant();
			string domain = email.Substring(at + 1).Trim().ToLowerInvariant();
			int plus = local.IndexOf('+');
			if (plus >= 0)
			{
				local = local.Substring(0, plus);
			}
			if (domain is "gmail.com" or "googlemail.com")
			{
				local = local.Replace(".", "");
				domain = "gmail.com";
			}
			return local.Length == 0 ? null : $"{local}@{domain}";
		}

		public static int Score(IEnumerable<string> kinds, EvasionSettings settings) => kinds.Distinct().Sum(settings.WeightOf);

		public enum Verdict { None, Logged, Review, Ban }

		// Never a ban on browser, IP and email alone
		public static Verdict Decide(IReadOnlyCollection<string> kinds, EvasionSettings settings)
		{
			int score = Score(kinds, settings);
			if (score >= settings.AutoThreshold && settings.AutoBan && kinds.Any(EvasionSignalKinds.IsHardware))
			{
				return Verdict.Ban;
			}
			return score >= settings.ReviewThreshold ? Verdict.Review : score > 0 ? Verdict.Logged : Verdict.None;
		}

		// Fails open: the sign-in goes on when the check breaks, and the failure is logged. Returns the ban it placed, if any.
		public static async Task<PlayBan?> CheckAsync(Int64 userID, string? ip = null)
		{
			try
			{
				return s_factory == null ? null : await RunAsync(s_factory, s_settings, userID, ip, DateTime.UtcNow);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Evasion check of user {UserId} failed", userID);
				return null;
			}
		}

		public static IActionResult Refusal(PlayBan ban)
		{
			var parameters = new Dictionary<string, string> { ["reason"] = ban.Reason };
			if (ban.ExpiresAt != null)
			{
				parameters["expires_at"] = ban.ExpiresAt.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
			}
			return new ObjectResult(new { error = "moderation.banned", @params = parameters }) { StatusCode = StatusCodes.Status403Forbidden };
		}

		private sealed record BannedAccount(Int64 UserID, Int64 SanctionID, DateTime? ExpiresAt);

		public const string AddressBlockReason = "new accounts from this address are blocked for now";

		public static async Task<PlayBan?> RunAsync(IDbContextFactory<AppDbContext> factory, EvasionSettings settings, Int64 userID, string? ip, DateTime now)
		{
			if (!settings.Enabled)
			{
				return null;
			}

			await using AppDbContext db = await factory.CreateDbContextAsync();
			if (await Database.Moderation.GetActivePlayBan(db, userID) != null)
			{
				return null;
			}

			// a locally administered MAC is a virtual adapter or a randomized address, which says nothing about the machine
			var mine = (await db.Devices.Where(d => d.UserID == userID).Select(d => new { d.Kind, d.ValueHmac, d.ValueRaw }).ToListAsync())
				.Where(d => d.Kind != EvasionSignalKinds.Mac || IsHardwareMac(d.ValueRaw)).ToList();

			// a device a ban targets: staff chose it, so it bans without a score
			List<byte[]> hardware = mine.Where(d => EvasionSignalKinds.IsHardware(d.Kind)).Select(d => d.ValueHmac).ToList();
			if (hardware.Count > 0)
			{
				var targeted = await (from t in Database.Moderation.ActiveDeviceTargets(db, now)
					join s in db.Sanctions on t.SanctionID equals s.ID
					where s.UserID != userID && hardware.Contains(t.ValueHmac!)
					select new { t.Kind, t.ValueHmac, s.UserID, s.ID, s.ExpiresAt }).ToListAsync();
				// the same hash under another kind is another identifier
				targeted.RemoveAll(t => !mine.Any(d => d.Kind == t.Kind && d.ValueHmac.AsSpan().SequenceEqual(t.ValueHmac)));
				var longest = targeted.OrderByDescending(t => t.ExpiresAt == null).ThenByDescending(t => t.ExpiresAt).ThenBy(t => t.ID).FirstOrDefault();
				if (longest != null)
				{
					string matched = String.Join(", ", targeted.Where(t => t.ID == longest.ID).Select(t => t.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal));
					// a value many accounts in good standing share is generic, and carried on it would ban them on their next sign-in
					IQueryable<Int64> bannedNow = Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now).Select(s => s.UserID);
					var generic = await db.Devices.Where(d => d.UserID != userID && hardware.Contains(d.ValueHmac) && !bannedNow.Contains(d.UserID))
						.GroupBy(d => new { d.Kind, d.ValueHmac }).Where(g => g.Count() > settings.MaxSharedOwners).Select(g => g.Key).ToListAsync();
					List<SanctionTarget> carried = mine.Where(d => EvasionSignalKinds.IsHardware(d.Kind) && !generic.Any(g => g.Kind == d.Kind && g.ValueHmac.AsSpan().SequenceEqual(d.ValueHmac)))
						.Select(d => new SanctionTarget { Kind = d.Kind, ValueHmac = d.ValueHmac }).ToList();
					PlayBan? placed = await BanAsync(factory, userID, new BannedAccount(longest.UserID, longest.ID, longest.ExpiresAt), $"hardware ban: {matched}", carried);
					if (placed != null)
					{
						return placed;
					}
				}
			}

			await ScoreAsync(db, settings, userID, ip, now, mine.Select(d => (d.Kind, d.ValueHmac)).ToList());

			// an address block holds back accounts made since it began, never older ones that share the address
			if (!String.IsNullOrEmpty(ip))
			{
				DateTime created = await db.Users.Where(u => u.ID == userID).Select(u => u.CreatedAt).FirstOrDefaultAsync();
				DateTime? until = await db.SanctionTargets.AsNoTracking()
					.Where(t => t.Kind == SanctionTargetKinds.Ip && t.Ip == ip && t.ExpiresAt > now && t.CreatedAt <= created
						&& Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID && s.UserID != userID))
					.MaxAsync(t => t.ExpiresAt);
				if (until != null)
				{
					s_log.LogInformation("Refused user {UserId}: their address is blocked for new accounts until {Until}", userID, until);
					return new PlayBan(AddressBlockReason, until);
				}
			}
			return null;
		}

		// Shared signals with a banned account put the account in the staff queue, they never ban it
		private static async Task ScoreAsync(AppDbContext db, EvasionSettings settings, Int64 userID, string? ip, DateTime now, List<(string Kind, byte[] ValueHmac)> mine)
		{
			// the longest ban of an account stands for it
			List<BannedAccount> banned = (await Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now).Where(s => s.UserID != userID).ToListAsync())
				.GroupBy(s => s.UserID)
				.Select(g => g.OrderByDescending(s => s.ExpiresAt == null).ThenByDescending(s => s.ExpiresAt).First())
				.Select(s => new BannedAccount(s.UserID, s.ID, s.ExpiresAt))
				.ToList();
			if (banned.Count == 0)
			{
				return;
			}

			Dictionary<Int64, HashSet<string>> shared = banned.ToDictionary(b => b.UserID, _ => new HashSet<string>());
			List<Int64> bannedIDs = shared.Keys.ToList();

			foreach (string kind in new[] { EvasionSignalKinds.MachineGuid, EvasionSignalKinds.VolumeSerial, EvasionSignalKinds.Mac, EvasionSignalKinds.BrowserFingerprint })
			{
				List<byte[]> hashes = mine.Where(d => d.Kind == kind).Select(d => d.ValueHmac).ToList();
				if (hashes.Count == 0)
				{
					continue;
				}
				// only accounts in good standing count: banned ones are the evader's own earlier accounts, which would otherwise
				// make a repeat evader's machine generic after a few bans
				List<byte[]> generic = await db.Devices.Where(d => d.Kind == kind && d.UserID != userID && !bannedIDs.Contains(d.UserID) && hashes.Contains(d.ValueHmac))
					.GroupBy(d => d.ValueHmac).Where(g => g.Count() > settings.MaxSharedOwners).Select(g => g.Key).ToListAsync();
				if (generic.Count > 0)
				{
					s_log.LogInformation("User {UserId} has {Count} {Kind} value(s) more than {Max} other accounts share, which do not score", userID, generic.Count, kind, settings.MaxSharedOwners);
				}
				hashes.RemoveAll(h => generic.Any(g => g.AsSpan().SequenceEqual(h)));
				if (hashes.Count == 0)
				{
					continue;
				}
				List<Int64> owners = await db.Devices.Where(d => d.Kind == kind && bannedIDs.Contains(d.UserID) && hashes.Contains(d.ValueHmac)).Select(d => d.UserID).Distinct().ToListAsync();
				foreach (Int64 owner in owners)
				{
					shared[owner].Add(kind);
				}
			}

			string? email = NormalizeEmail(await db.Users.Where(u => u.ID == userID).Select(u => u.Email).FirstOrDefaultAsync());
			if (email != null)
			{
				foreach (var other in await db.Users.Where(u => bannedIDs.Contains(u.ID)).Select(u => new { u.ID, u.Email }).ToListAsync())
				{
					if (NormalizeEmail(other.Email) == email)
					{
						shared[other.ID].Add(EvasionSignalKinds.Email);
					}
				}
			}

			if (!String.IsNullOrEmpty(ip))
			{
				DateTime since = now.AddHours(-settings.IpWindowHours);
				List<Int64> owners = await (from a in db.MachineAddresses
					join m in db.Machines on a.MachineID equals m.ID
					where bannedIDs.Contains(m.UserID) && a.Ip == ip && a.LastSeenAt >= since
					select m.UserID).Distinct().ToListAsync();
				foreach (Int64 owner in owners)
				{
					shared[owner].Add(EvasionSignalKinds.Ip);
				}
			}

			BannedAccount? best = banned.Where(b => shared[b.UserID].Count > 0)
				.OrderByDescending(b => Score(shared[b.UserID], settings)).ThenBy(b => b.UserID).FirstOrDefault();
			if (best == null)
			{
				return;
			}

			List<string> kinds = shared[best.UserID].OrderBy(k => k, StringComparer.Ordinal).ToList();
			int score = Score(kinds, settings);
			string evidence = $"score {score}: {String.Join(", ", kinds)}";
			// only a device a ban targets follows the player to a new account on its own, so a score that would ban goes to staff
			if (Decide(kinds, settings) is Verdict.Ban or Verdict.Review)
			{
				await OpenReviewAsync(db, userID, best, evidence, now);
			}
			else
			{
				s_log.LogInformation("User {UserId} shares {Evidence} with banned user {BannedUserId}", userID, evidence, best.UserID);
			}
		}

		private static bool IsHardwareMac(string? raw) => MacAddresses.DigitsOf(raw) is string digits && !MacAddresses.IsLocallyAdministered(digits) && !MacAddresses.IsHypervisor(digits);

		// SanctionActions refuses a duration that is not a whole number of minutes, so the remaining time rounds up to one.
		internal static long WholeMinutes(double seconds) => ((long)Math.Ceiling(seconds) + 59) / 60 * 60;

		private static async Task<PlayBan?> BanAsync(IDbContextFactory<AppDbContext> factory, Int64 userID, BannedAccount original, string evidence, List<SanctionTarget> targets)
		{
			var actor = new Database.ModerationActor { Kind = AuditActorKinds.Automation, Name = "evasion", Source = ModerationSources.AutomatedRules };
			string reason = $"ban evasion of #{original.UserID}";
			long? durationS = original.ExpiresAt == null ? null
				: Math.Clamp(WholeMinutes((original.ExpiresAt.Value - DateTime.UtcNow).TotalSeconds), SanctionActions.MinimumDurationS, SanctionActions.MaximumDurationS);

			// targets this account's devices in turn, so the next account on one of them is banned as well
			Result<CreateSanctionResponse> applied = await SanctionActions.ApplyAsync(factory, actor, userID, SanctionType.Ban, durationS, reason, targets);
			if (!applied.Ok)
			{
				s_log.LogWarning("Evasion ban of user {UserId} was not placed: {Code}", userID, applied.Code);
				return null;
			}

			await using AppDbContext db = await factory.CreateDbContextAsync();
			DateTime now = DateTime.UtcNow;
			db.ModerationCases.Add(new ModerationCase
			{
				UserID = userID, Status = ModerationCaseStatuses.Closed, OpenedAt = now, ClosedAt = now, Outcome = ModerationCaseOutcomes.Sanctioned,
				SanctionID = applied.Data!.SanctionId, Note = Cap($"{reason}, {evidence}")
			});
			await db.SaveChangesAsync();
			s_log.LogInformation("Banned user {UserId} for evading the ban of user {BannedUserId} ({Evidence})", userID, original.UserID, evidence);
			return new PlayBan(reason, original.ExpiresAt);
		}

		// A pending rule match is what puts a player in the staff queue, and the staff claim opens the case. A pair gets one review, so a dismissal stays dismissed.
		private static async Task OpenReviewAsync(AppDbContext db, Int64 userID, BannedAccount original, string evidence, DateTime now)
		{
						// Facts is a JSON column on some providers, which reorder its keys and have no text search on it
			List<string> pending = await db.AutomatedRuleMatches.Where(m => m.UserID == userID && m.Trigger == ReviewTrigger).Select(m => m.Facts).ToListAsync();
			if (pending.Any(f => System.Text.Json.JsonDocument.Parse(f).RootElement.TryGetProperty("alt_of", out var id) && id.GetInt64() == original.UserID))
			{
				return;
			}
			string note = Cap($"possible alt of #{original.UserID}, {evidence}");
			db.AutomatedRuleMatches.Add(new AutomatedRuleMatch
			{
				RuleID = 0, RuleVersion = 0, UserID = userID, Trigger = ReviewTrigger, MatchedAt = now, Mode = RuleModes.Flag, Outcome = RuleOutcomes.Flagged,
				ReviewState = RuleReviewStates.Pending, Facts = System.Text.Json.JsonSerializer.Serialize(new { alt_of = original.UserID, note })
			});
			await db.SaveChangesAsync();
			s_log.LogInformation("Queued user {UserId} for review: {Note}", userID, note);
		}

		private const string ReviewTrigger = RuleTriggers.SignIn;

		private static string Cap(string text) => text.Length <= ModerationManager.MaximumReasonLength ? text : text.Substring(0, ModerationManager.MaximumReasonLength);
	}
}
