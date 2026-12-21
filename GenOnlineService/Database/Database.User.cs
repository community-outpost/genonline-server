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
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text;

// Account states: blocked refuses every sign-in, deactivated is closed by its owner or an operator
public static class UserStates
{
	public const string Active = "active";
	public const string Blocked = "blocked";
	public const string Deactivated = "deactivated";
}

public static class IdentityProviders
{
	public const string Steam = "steam";
	public const string Discord = "discord";
	public const string Google = "google";
	public const string GameReplays = "gamereplays";
}

public static class NameNormalizer
{
	public static string Normalize(string value)
	{
		return value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
	}
}

// identity columns follow ASP.NET Core Identity so identity work can map onto them
public class User
{
	public const int UsernameMaxLength = 32;
	public const int EmailMaxLength = 254;

	public Int64 ID { get; set; }
	public string Username { get; set; } = String.Empty;
	public string UsernameNormalized { get; set; } = String.Empty;

	// The display name is not unique; the 4-digit tag makes Name#tag unique (DisplayNames)
	public int NameTag { get; set; }

	// The plugin's look-alike key of Username (NameKey.Of), unique with NameTag. AppDbContext writes it on every save.
	public string NameKey { get; set; } = String.Empty;
	public string? Email { get; set; }
	public string? EmailNormalized { get; set; }
	public DateTime? EmailConfirmedAt { get; set; }

	public string? PasswordHash { get; set; }

	public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
	// The TOTP key, encrypted with Data Protection; null without an authenticator app
	public string? AuthenticatorKey { get; set; }
	public string State { get; set; } = UserStates.Active;
	public bool TwoFactorEnabled { get; set; }
	public DateTime? LockoutEndAt { get; set; }
	public int FailedSignInCount { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime? LastSignInAt { get; set; }
	public DateTime? RenamedAt { get; set; }

	// When the player was asked to choose a name (a provider sign-up, or staff reset an inappropriate one); null once chosen
	public DateTime? NameRequiredAt { get; set; }
}

public class UserUsernameHistory
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Username { get; set; } = String.Empty;

	public int? NameTag { get; set; }
	public DateTime ChangedAt { get; set; } = DateTime.UnixEpoch;

	public string ChangedBy { get; set; } = String.Empty;
}

public class UserIdentity
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Provider { get; set; } = String.Empty;
	public string ExternUid { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime? LastUsedAt { get; set; }
}

public class UserLobbyPreferences
{
	public int favorite_color = -1;
	public int favorite_side = -1;
	public string favorite_map = String.Empty;
	public int favorite_starting_money = -1;
	public bool favorite_limit_superweapons = false;
}

public sealed class UserBanStatus
{
	public bool IsBanned { get; set; }
	public string BanReason { get; set; } = String.Empty;
}

public class UserConfiguration : IEntityTypeConfiguration<User>
{
	public void Configure(EntityTypeBuilder<User> builder)
	{
		builder.ToTable("users");

		// prim key
		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UsernameNormalized, e.NameTag }).IsUnique().HasDatabaseName("ux_users_username_normalized_name_tag");
		// closes the race between two look-alike names on one tag, which the code checks cannot
		builder.HasIndex(e => new { e.NameKey, e.NameTag }).IsUnique().HasDatabaseName("ux_users_name_key_name_tag");
		// the address is the password account's login identifier, so it is unique per account (like a provider id); the
		// mailbox it belongs to may be shared, and only a ban holds a mailbox (IdentifierHashes)
		builder.HasIndex(e => e.EmailNormalized).IsUnique().HasDatabaseName("ux_users_email_normalized");
		builder.HasIndex(e => new { e.LastSignInAt, e.ID }).IsDescending(true, true).HasDatabaseName("ix_users_last_sign_in_at");
		builder.HasIndex(e => new { e.CreatedAt, e.ID }).HasDatabaseName("ix_users_created_at");
		// the access control reload reads these two sets every few seconds on each copy; both indexes are partial (a btree cannot serve <>)
		builder.HasIndex(e => e.State).HasDatabaseName("ix_users_inactive").HasFilter("state <> 'active'");
		builder.HasIndex(e => e.NameRequiredAt).HasDatabaseName("ix_users_name_required").HasFilter("name_required_at IS NOT NULL");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.Username).HasColumnName("username").HasMaxLength(User.UsernameMaxLength);
		builder.Property(e => e.UsernameNormalized).HasColumnName("username_normalized").HasMaxLength(User.UsernameMaxLength);
		builder.Property(e => e.NameTag).HasColumnName("name_tag");
		builder.Property(e => e.NameKey).HasColumnName("name_key").HasMaxLength(NameKey.MaxLength);
		builder.Property(e => e.Email).HasColumnName("email").HasMaxLength(User.EmailMaxLength);
		builder.Property(e => e.EmailNormalized).HasColumnName("email_normalized").HasMaxLength(User.EmailMaxLength);
		builder.Property(e => e.EmailConfirmedAt).HasColumnName("email_confirmed_at");
		builder.Property(e => e.PasswordHash).HasColumnName("password_hash").HasMaxLength(255);
		builder.Property(e => e.SecurityStamp).HasColumnName("security_stamp").HasMaxLength(64);
		builder.Property(e => e.AuthenticatorKey).HasColumnName("authenticator_key").HasMaxLength(512);
		builder.Property(e => e.State).HasColumnName("state").HasMaxLength(16);
		builder.Property(e => e.TwoFactorEnabled).HasColumnName("two_factor_enabled");
		builder.Property(e => e.LockoutEndAt).HasColumnName("lockout_end_at");
		builder.Property(e => e.FailedSignInCount).HasColumnName("failed_sign_in_count");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
		builder.Property(e => e.LastSignInAt).HasColumnName("last_sign_in_at");
		builder.Property(e => e.RenamedAt).HasColumnName("renamed_at");
		builder.Property(e => e.NameRequiredAt).HasColumnName("name_required_at");
	}
}

public class UserUsernameHistoryConfiguration : IEntityTypeConfiguration<UserUsernameHistory>
{
	public void Configure(EntityTypeBuilder<UserUsernameHistory> builder)
	{
		builder.ToTable("user_username_history");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_user_username_history_user_id");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Username).HasColumnName("username").HasMaxLength(User.UsernameMaxLength);
		builder.Property(e => e.NameTag).HasColumnName("name_tag");
		builder.Property(e => e.ChangedAt).HasColumnName("changed_at");
		builder.Property(e => e.ChangedBy).HasColumnName("changed_by").HasMaxLength(64);
	}
}

// A two-factor recovery code of a password account: only its SHA-256, and when it was used
public class UserRecoveryCode
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string CodeHash { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; }
	public DateTime? UsedAt { get; set; }
}

public class UserRecoveryCodeConfiguration : IEntityTypeConfiguration<UserRecoveryCode>
{
	public void Configure(EntityTypeBuilder<UserRecoveryCode> builder)
	{
		builder.ToTable("user_recovery_codes");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_user_recovery_codes_user_id");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.CodeHash).HasColumnName("code_hash").HasMaxLength(64);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.UsedAt).HasColumnName("used_at");
	}
}

// A version of a document the player agreed to: rules or terms. Add-only; the key keeps each version once.
public class UserAgreement
{
	public const int DocumentMaxLength = 16;

	public Int64 UserID { get; set; }
	public string Document { get; set; } = String.Empty;
	public string Version { get; set; } = String.Empty;
	public DateTime AgreedAt { get; set; }
}

public class UserAgreementConfiguration : IEntityTypeConfiguration<UserAgreement>
{
	public void Configure(EntityTypeBuilder<UserAgreement> builder)
	{
		builder.ToTable("user_agreements");

		builder.HasKey(e => new { e.UserID, e.Document, e.Version });
		builder.HasOne<User>().WithMany().HasForeignKey(e => e.UserID).OnDelete(DeleteBehavior.Cascade);

		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Document).HasColumnName("document").HasMaxLength(UserAgreement.DocumentMaxLength);
		builder.Property(e => e.Version).HasColumnName("version").HasMaxLength(GenOnlineService.Identity.AgreementDocument.VersionMaxLength);
		builder.Property(e => e.AgreedAt).HasColumnName("agreed_at");
	}
}

public class UserIdentityConfiguration : IEntityTypeConfiguration<UserIdentity>
{
	public void Configure(EntityTypeBuilder<UserIdentity> builder)
	{
		builder.ToTable("identities");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.Provider, e.ExternUid }).IsUnique().HasDatabaseName("ux_identities_provider_extern_uid");
		// one identity per provider per user, so two upstream accounts can never both land on one user
		builder.HasIndex(e => new { e.UserID, e.Provider }).IsUnique().HasDatabaseName("ux_identities_user_id_provider");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Provider).HasColumnName("provider").HasMaxLength(32);
		builder.Property(e => e.ExternUid).HasColumnName("extern_uid").HasMaxLength(128);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.LastUsedAt).HasColumnName("last_used_at");
	}
}

namespace Database
{
	public readonly record struct StaffPlayerRow(long ID, string Name, int NameTag, string State, DateTime CreatedAt, DateTime? LastSignInAt);

	public static class Users
	{
		public static void Add(AppDbContext db, User user) => db.Users.Add(user);

		public static Task<User?> GetTrackedByEmail(AppDbContext db, string normalizedEmail) => db.Users.AsTracking().FirstOrDefaultAsync(u => u.EmailNormalized == normalizedEmail);

		public static Task<string?> NormalizedEmailOf(AppDbContext db, Int64 userID) => db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.EmailNormalized).FirstOrDefaultAsync();

		public static Task SetLastSignIn(AppDbContext db, Int64 userID, DateTime now) => db.Users.Where(u => u.ID == userID).ExecuteUpdateAsync(setters => setters.SetProperty(u => u.LastSignInAt, now));

		// Only while the security stamp is still the one the caller read; the number of rows changed
		public static Task<int> SetPassword(AppDbContext db, Int64 userID, string? stamp, string passwordHash, DateTime now) =>
			db.Users.Where(u => u.ID == userID && u.SecurityStamp == stamp).ExecuteUpdateAsync(setters => setters
				.SetProperty(u => u.PasswordHash, passwordHash)
				.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N"))
				.SetProperty(u => u.LockoutEndAt, (DateTime?)null)
				.SetProperty(u => u.FailedSignInCount, 0)
				.SetProperty(u => u.UpdatedAt, now));

		public static Task RenewSecurityStamp(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N")));

		// The state of every account that is not active
		public static Task<Dictionary<Int64, string>> InactiveStates(AppDbContext db) =>
			db.Users.AsNoTracking().Where(u => u.State != UserStates.Active).ToDictionaryAsync(u => u.ID, u => u.State);

		// The active accounts that owe a new name
		public static async Task<HashSet<Int64>> NameRequiredIDs(AppDbContext db) =>
			(await db.Users.AsNoTracking().Where(u => u.NameRequiredAt != null && u.State == UserStates.Active).Select(u => u.ID).ToListAsync()).ToHashSet();

		// The subjects of blocked accounts that still hold an authorization in the given status
		public static Task<List<string>> BlockedSubjectsWithValidAuthorizations(AppDbContext db, string valid) =>
			db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>().AsNoTracking()
				.Where(a => a.Status == valid && db.Users.Any(u => u.State == UserStates.Blocked && u.ID.ToString() == a.Subject))
				.Select(a => a.Subject!)
				.Distinct()
				.ToListAsync();

		public static Task<List<UserIdentity>> IdentitiesOldestFirst(AppDbContext db, Int64 userID) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).OrderBy(i => i.CreatedAt).ToListAsync();

		public static void AddIdentity(AppDbContext db, UserIdentity identity) => db.Identities.Add(identity);

		public static Task<UserIdentity?> GetIdentityTracked(AppDbContext db, string provider, string subject) =>
			db.Identities.AsTracking().FirstOrDefaultAsync(i => i.Provider == provider && i.ExternUid == subject);

		public static Task<bool> HasIdentity(AppDbContext db, Int64 userID, string provider) => db.Identities.AnyAsync(i => i.UserID == userID && i.Provider == provider);

		public static Task<int> IdentityCount(AppDbContext db, Int64 userID, List<string> providers) =>
			db.Identities.AsNoTracking().CountAsync(i => i.UserID == userID && providers.Contains(i.Provider));

		public static Task<int> OtherPasskeyCount(AppDbContext db, Int64 userID, byte[] credentialId) =>
			db.UserPasskeys.AsNoTracking().CountAsync(p => p.UserID == userID && p.CredentialId != credentialId);

		public static Task<int> DeleteRecoveryCodes(AppDbContext db, Int64 userID) => db.UserRecoveryCodes.Where(c => c.UserID == userID).ExecuteDeleteAsync();

		// The player's tokens that still work, tracked so the caller can revoke them
		public static Task<List<ApiToken>> TrackedLiveTokensOf(AppDbContext db, Int64 userID, DateTime now) =>
			db.ApiTokens.AsTracking().Where(t => t.OwnerUserID == userID && (t.RevokedAt == null || t.RevokedAt > now) && t.ExpiresAt > now).ToListAsync();

		public static async Task<List<(string Document, string Version)>> AgreedVersionsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			(await db.UserAgreements.AsNoTracking().Where(a => a.UserID == userID).Select(a => new { a.Document, a.Version }).ToListAsync(cancellationToken))
			.Select(a => (a.Document, a.Version)).ToList();

		public static Task<List<UserAgreement>> AgreementsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.UserAgreements.AsNoTracking().Where(a => a.UserID == userID).ToListAsync(cancellationToken);

		public static Task<bool> HasAgreed(AppDbContext db, Int64 userID, string document, string version) =>
			db.UserAgreements.AnyAsync(a => a.UserID == userID && a.Document == document && a.Version == version);

		public static void AddAgreement(AppDbContext db, UserAgreement agreement) => db.UserAgreements.Add(agreement);

		// Tracked, for an edit the caller saves
		public static Task<User?> GetTracked(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => db.Users.AsTracking().FirstOrDefaultAsync(u => u.ID == userID, cancellationToken);

		// The rows about the player that an erasure removes outright; the users row, matches, devices and moderation records are handled apart
		public static async Task DeletePersonalRows(AppDbContext db, Int64 userID, CancellationToken cancellationToken)
		{
			await db.UserUsernameHistory.Where(h => h.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.NameReservations.Where(r => r.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.UserRecoveryCodes.Where(c => c.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.UserPasskeys.Where(p => p.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.UserAgreements.Where(a => a.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.UserRoles.Where(r => r.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.ServiceAccountMembers.Where(m => m.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.DiscordBotLinks.Where(l => l.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.Friendships.Where(f => f.UserIdLow == userID || f.UserIdHigh == userID).ExecuteDeleteAsync(cancellationToken);
			await db.FriendRequests.Where(f => f.FromUserId == userID || f.ToUserId == userID).ExecuteDeleteAsync(cancellationToken);
			await db.Blocks.Where(b => b.UserId == userID || b.BlockedUserId == userID).ExecuteDeleteAsync(cancellationToken);
			await db.PlayerPreferences.Where(p => p.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.PlayerNetwork.Where(p => p.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.SessionEvents.Where(e => e.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.PlayerNotes.Where(n => n.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.PlayerWatches.Where(w => w.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.StaffNotices.Where(n => n.PlayerID == userID || n.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			await db.MachineAddresses.Where(a => db.Machines.Where(m => m.UserID == userID).Select(m => m.ID).Contains(a.MachineID)).ExecuteDeleteAsync(cancellationToken);
		}

		public static Task<List<UserIdentity>> IdentitiesOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).ToListAsync(cancellationToken);

		public static Task<int> DeleteIdentities(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Identities.Where(i => i.UserID == userID).ExecuteDeleteAsync(cancellationToken);

		// default when there is no such account
		public static Task<DateTime> CreatedAt(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).Select(u => u.CreatedAt).FirstOrDefaultAsync();

		public static Task<string?> EmailOf(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).Select(u => u.Email).FirstOrDefaultAsync();

		public static async Task<List<(Int64 ID, string? Email)>> EmailsOf(AppDbContext db, List<Int64> ids) =>
			(await db.Users.Where(u => ids.Contains(u.ID)).Select(u => new { u.ID, u.Email }).ToListAsync()).Select(u => (u.ID, u.Email)).ToList();

		public static Task<Dictionary<long, DateTime>> CreatedAtOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.CreatedAt, cancellationToken);

		public static Task<Dictionary<long, DateTime?>> LastSignInOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.LastSignInAt, cancellationToken);

		// null when the account does not exist
		public static async Task<(DateTime CreatedAt, DateTime? LastSignInAt)?> SignUpAndSignInOf(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var user = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => new { u.CreatedAt, u.LastSignInAt }).FirstOrDefaultAsync(cancellationToken);
			return user == null ? null : (user.CreatedAt, user.LastSignInAt);
		}

		private static readonly ILogger s_log = AppLog.For(typeof(Users));

		private const int FavoriteMapMaxLength = 128;

		// Another account already uses this exact address (the login identifier). The mailbox may be shared; erased accounts
		// keep no address, and provider accounts have none, so neither holds one.
		public static Task<bool> AddressHeldByOther(AppDbContext db, string? normalizedEmail, Int64 userID, CancellationToken cancellationToken = default)
		{
			if (normalizedEmail == null)
			{
				return Task.FromResult(false);
			}
			return db.Users.AsNoTracking().AnyAsync(u => u.EmailNormalized == normalizedEmail && u.ID != userID, cancellationToken);
		}

		public static async Task<Dictionary<long, EloData>> GetBulkELOData(AppDbContext db, List<long> userIds, string game)
		{
			if (userIds == null || userIds.Count == 0)
				return new();

			// A failed read throws, because a base rating in its place would overwrite the stored one
			Dictionary<long, EloData> results = await PlayerRatings.GetBulk(db, userIds, game);

			foreach (long id in userIds)
			{
				if (!results.ContainsKey(id))
					results[id] = new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
			}

			return results;
		}

		public static async Task<User> Create(AppDbContext db, string username, Int64? userId = null)
		{
			DateTime now = DateTime.UtcNow;
			var user = new User
			{
				Username = username,
				CreatedAt = now,
				UpdatedAt = now
			};
			if (userId != null)
			{
				user.ID = userId.Value;
			}

			for (int attempt = 1; ; attempt++)
			{
				await DisplayNames.AssignNewUser(db, user, attempt);
				db.Users.Add(user);
				try
				{
					await db.SaveChangesAsync();
					return user;
				}
				catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex) && attempt < DisplayNames.NewUserAttempts)
				{
					// a look-alike sign-up took the same tag at the same moment, so pick another
					db.Entry(user).State = EntityState.Detached;
				}
			}
		}

#if DEBUG
		internal static async Task CreateUserIfNotExists_DevAccount(AppDbContext db, long userId, string displayName)
		{
			displayName = displayName?.Trim() ?? String.Empty;

			if (await db.Users.AnyAsync(u => u.ID == userId))
			{
				return;
			}

			// The debug client repeats this call, so a concurrent insert is expected
			try
			{
				await Create(db, displayName, userId);
			}
			catch
			{
			}
		}
#endif

		public static async Task<UserBanStatus?> GetUserBanStatus(AppDbContext db, long userId)
		{
			try
			{
				Sanction? ban = await Database.Moderation.GetActivePlayBan(db, userId);
				if (ban == null)
				{
					return new UserBanStatus { IsBanned = false };
				}

				string reason = ban.ExpiresAt == null ? ban.Reason ?? String.Empty : $"{ban.Reason} (until {ban.ExpiresAt.Value:yyyy-MM-dd HH:mm} UTC)";
				return new UserBanStatus { IsBanned = true, BanReason = reason };
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetUserBanStatus failed");
				return null;
			}
		}

		public static async Task<bool> Exists(AppDbContext db, long userId)
		{
			return await db.Users.AsNoTracking().AnyAsync(u => u.ID == userId);
		}

		public static Task<User?> Find(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.ID == userID, cancellationToken);

		public static Task<List<UserIdentity>> IdentitiesByProvider(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).OrderBy(i => i.Provider).ToListAsync(cancellationToken);

		public static Task<string?> UsernameOrNull(AppDbContext db, long userID) =>
			db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => (string?)u.Username).FirstOrDefaultAsync();

		public static Task<string?> StateOf(AppDbContext db, long userID) =>
			db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => (string?)u.State).FirstOrDefaultAsync();

		public static Task<Dictionary<long, string>> UsernamesOf(AppDbContext db, IReadOnlyCollection<long> userIDs) =>
			db.Users.AsNoTracking().Where(u => userIDs.Contains(u.ID)).Select(u => new { u.ID, u.Username }).ToDictionaryAsync(u => u.ID, u => u.Username);

		public static async Task<string> GetDisplayName(AppDbContext db, long userId)
		{
			try
			{
				return await db.Users.AsNoTracking().Where(u => u.ID == userId).Select(u => u.Username).FirstOrDefaultAsync() ?? string.Empty;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetDisplayName failed");
				return string.Empty;
			}
		}

		public static async Task<UserLobbyPreferences?> GetUserLobbyPreferences(AppDbContext db, long userId)
		{
			try
			{
				PlayerPreference? row = await db.PlayerPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserID == userId);
				if (row == null)
				{
					return new UserLobbyPreferences();
				}

				return new UserLobbyPreferences
				{
					favorite_color = row.Color ?? -1,
					favorite_side = row.Side ?? -1,
					favorite_map = row.Map ?? String.Empty,
					favorite_starting_money = row.StartingMoney ?? -1,
					favorite_limit_superweapons = row.LimitSuperweapons ?? false
				};
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetUserLobbyPreferences failed");
				return null;
			}
		}

		private static async Task<bool> SetPreference(AppDbContext db, long userId, Action<PlayerPreference> apply, string operation)
		{
			for (int attempt = 0; attempt < 2; attempt++)
			{
				try
				{
					PlayerPreference? row = await db.PlayerPreferences.AsTracking().FirstOrDefaultAsync(p => p.UserID == userId);
					if (row == null)
					{
						row = new PlayerPreference { UserID = userId };
						db.PlayerPreferences.Add(row);
					}

					apply(row);
					row.UpdatedAt = DateTime.UtcNow;
					await db.SaveChangesAsync();
					return true;
				}
				catch (DbUpdateException ex) when (attempt == 0 && DbHelpers.IsUniqueViolation(ex))
				{
					// A concurrent call created the row first, so the second attempt updates it
					db.ChangeTracker.Clear();
				}
				catch (Exception ex)
				{
					s_log.LogError(ex, "{Operation} failed", operation);
					db.ChangeTracker.Clear();
					return false;
				}
			}
			return false;
		}

		public static Task SetFavorite_LimitSuperweapons(AppDbContext db, long userId, bool bLimitSuperweapons)
		{
			return SetPreference(db, userId, p => p.LimitSuperweapons = bLimitSuperweapons, "SetFavorite_LimitSuperweapons");
		}

		public static Task SetFavorite_Map(AppDbContext db, long userId, string strMap)
		{
			string cleanMap = TextSanitizer.Clean(strMap, FavoriteMapMaxLength);
			return SetPreference(db, userId, p => p.Map = cleanMap, "SetFavorite_Map");
		}

		public static Task SetFavorite_StartingMoney(AppDbContext db, long userId, int startingMoney)
		{
			return SetPreference(db, userId, p => p.StartingMoney = startingMoney, "SetFavorite_StartingMoney");
		}

		public static Task SetFavorite_Side(AppDbContext db, long userId, int side)
		{
			return SetPreference(db, userId, p => p.Side = side, "SetFavorite_Side");
		}

		public static async Task<bool> SetUndercover(AppDbContext db, long userId, bool undercover)
		{
			return await SetPreference(db, userId, p => p.Undercover = undercover, "SetUndercover");
		}

		public static Task<List<long>> UndercoverUsers(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.PlayerPreferences.AsNoTracking().Where(p => p.Undercover).Select(p => p.UserID).ToListAsync(cancellationToken);

		public static Task SetFavorite_Color(AppDbContext db, long userId, int color)
		{
			return SetPreference(db, userId, p => p.Color = color, "SetFavorite_Color");
		}

		// The rating of the external leaderboard when it rates the game, else the stored one
		public static async Task<EloData> GetELOData(AppDbContext db, long userId, string game)
		{
			try
			{
				var apiElo = await ExternalLeaderboardsClient.GetEloFromApi(userId, game);
				if (apiElo != null)
				{
					// The stored rating is the fallback when the external API is unavailable
					await SaveELOData(db, userId, game, apiElo);
					return apiElo;
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetELOData API call failed");
			}

			try
			{
				Dictionary<long, EloData> stored = await PlayerRatings.GetBulk(db, new List<long> { userId }, game);
				if (stored.TryGetValue(userId, out EloData? result))
					return result;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetELOData fallback failed");
			}

			return new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
		}

		// Returns the id of the session event, null when it was not written
		public static async Task<long?> UpdateLastLoginData(AppDbContext db, long userId, string ipAddr, string client, string? country, bool isReconnect, EUserSessionType? sessionType = null, string? authorizationID = null)
		{
			try
			{
				DateTime now = DateTime.UtcNow;

				await db.Users
					.Where(u => u.ID == userId)
					.ExecuteUpdateAsync(setters => setters.SetProperty(u => u.LastSignInAt, now));

				long? machineID = sessionType == EUserSessionType.GameClient && authorizationID != null
					? await GameSessionStore.MachineOf(db, userId, EUserSessionType.GameClient, authorizationID)
					: null;
				return await SessionEvents.Record(db, userId, isReconnect ? SessionEventKinds.Refresh : SessionEventKinds.Start, SessionEventResults.Ok, client, ipAddr, country, machineID);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "UpdateLastLoginData failed");
				return null;
			}
		}

		public static async Task SaveELOData(AppDbContext db, long userId, string game, EloData newEloData, CancellationToken cancellationToken = default)
		{
			try
			{
				await PlayerRatings.Save(db, userId, game, newEloData, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "SaveELOData failed");
			}
		}

		public static async Task<bool> SaveExternalELOData(AppDbContext db, long userId, EloData newEloData, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(db);
			ArgumentNullException.ThrowIfNull(newEloData);

			if (!await db.Users.AnyAsync(u => u.ID == userId, cancellationToken))
			{
				return false;
			}

			await PlayerRatings.Save(db, userId, ClientGames.ZeroHour, newEloData, cancellationToken);
			return true;
		}
	}
}
