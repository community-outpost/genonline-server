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

		// shortcut: forwards to one shared UserRepository for the modules that do not take it by constructor yet;
		// delete a line when its last caller injects the repository, and the class with phase 11
	public static class Users
	{
		private static readonly GenOnlineService.Identity.UserRepository s_rows = new();

		public static void Add(AppDbContext db, User user) => s_rows.Add(db, user);

		public static Task<User?> GetTrackedByEmail(AppDbContext db, string normalizedEmail) => s_rows.GetTrackedByEmail(db, normalizedEmail);

		public static Task<string?> NormalizedEmailOf(AppDbContext db, Int64 userID) => s_rows.NormalizedEmailOf(db, userID);

		public static Task SetLastSignIn(AppDbContext db, Int64 userID, DateTime now) => s_rows.SetLastSignIn(db, userID, now);

		public static Task<int> SetPassword(AppDbContext db, Int64 userID, string? stamp, string passwordHash, DateTime now) => s_rows.SetPassword(db, userID, stamp, passwordHash, now);

		public static Task RenewSecurityStamp(AppDbContext db, Int64 userID) => s_rows.RenewSecurityStamp(db, userID);

		public static Task<Dictionary<Int64, string>> InactiveStates(AppDbContext db) => s_rows.InactiveStates(db);

		public static Task<HashSet<Int64>> NameRequiredIDs(AppDbContext db) => s_rows.NameRequiredIDs(db);

		public static Task<List<string>> BlockedSubjectsWithValidAuthorizations(AppDbContext db, string valid) => s_rows.BlockedSubjectsWithValidAuthorizations(db, valid);

		public static Task<List<UserIdentity>> IdentitiesOldestFirst(AppDbContext db, Int64 userID) => s_rows.IdentitiesOldestFirst(db, userID);

		public static void AddIdentity(AppDbContext db, UserIdentity identity) => s_rows.AddIdentity(db, identity);

		public static Task<UserIdentity?> GetIdentityTracked(AppDbContext db, string provider, string subject) => s_rows.GetIdentityTracked(db, provider, subject);

		public static Task<bool> HasIdentity(AppDbContext db, Int64 userID, string provider) => s_rows.HasIdentity(db, userID, provider);

		public static Task<int> IdentityCount(AppDbContext db, Int64 userID, List<string> providers) => s_rows.IdentityCount(db, userID, providers);

		public static Task<int> OtherPasskeyCount(AppDbContext db, Int64 userID, byte[] credentialId) => s_rows.OtherPasskeyCount(db, userID, credentialId);

		public static Task<int> DeleteRecoveryCodes(AppDbContext db, Int64 userID) => s_rows.DeleteRecoveryCodes(db, userID);

		public static Task<List<ApiToken>> TrackedLiveTokensOf(AppDbContext db, Int64 userID, DateTime now) => s_rows.TrackedLiveTokensOf(db, userID, now);

		public static Task<List<(string Document, string Version)>> AgreedVersionsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => s_rows.AgreedVersionsOf(db, userID, cancellationToken);

		public static Task<List<UserAgreement>> AgreementsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => s_rows.AgreementsOf(db, userID, cancellationToken);

		public static Task<bool> HasAgreed(AppDbContext db, Int64 userID, string document, string version) => s_rows.HasAgreed(db, userID, document, version);

		public static void AddAgreement(AppDbContext db, UserAgreement agreement) => s_rows.AddAgreement(db, agreement);

		public static Task<User?> GetTracked(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => s_rows.GetTracked(db, userID, cancellationToken);

		public static Task DeletePersonalRows(AppDbContext db, Int64 userID, CancellationToken cancellationToken) => s_rows.DeletePersonalRows(db, userID, cancellationToken);

		public static Task<List<UserIdentity>> IdentitiesOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => s_rows.IdentitiesOf(db, userID, cancellationToken);

		public static Task<int> DeleteIdentities(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => s_rows.DeleteIdentities(db, userID, cancellationToken);

		public static Task<DateTime> CreatedAt(AppDbContext db, Int64 userID) => s_rows.CreatedAt(db, userID);

		public static Task<string?> EmailOf(AppDbContext db, Int64 userID) => s_rows.EmailOf(db, userID);

		public static Task<List<(Int64 ID, string? Email)>> EmailsOf(AppDbContext db, List<Int64> ids) => s_rows.EmailsOf(db, ids);

		public static Task<Dictionary<long, DateTime>> CreatedAtOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) => s_rows.CreatedAtOf(db, ids, cancellationToken);

		public static Task<Dictionary<long, DateTime?>> LastSignInOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) => s_rows.LastSignInOf(db, ids, cancellationToken);

		public static Task<(DateTime CreatedAt, DateTime? LastSignInAt)?> SignUpAndSignInOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_rows.SignUpAndSignInOf(db, userID, cancellationToken);

		public static Task<bool> AddressHeldByOther(AppDbContext db, string? normalizedEmail, Int64 userID, CancellationToken cancellationToken = default) => s_rows.AddressHeldByOther(db, normalizedEmail, userID, cancellationToken);

		public static Task<Dictionary<long, EloData>> GetBulkELOData(AppDbContext db, List<long> userIds, string game) => s_rows.GetBulkELOData(db, userIds, game);

		public static Task<User> Create(AppDbContext db, string username, Int64? userId = null) => s_rows.Create(db, username, userId);

		public static Task<UserBanStatus?> GetUserBanStatus(AppDbContext db, long userId) => s_rows.GetUserBanStatus(db, userId);

		public static Task<bool> Exists(AppDbContext db, long userId) => s_rows.Exists(db, userId);

		public static Task<List<long>> PlayersNamed(AppDbContext db, string text, CancellationToken cancellationToken = default) => s_rows.PlayersNamed(db, text, cancellationToken);

		public static Task<User?> Find(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_rows.Find(db, userID, cancellationToken);

		public static Task<List<UserIdentity>> IdentitiesByProvider(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_rows.IdentitiesByProvider(db, userID, cancellationToken);

		public static Task<string?> UsernameOrNull(AppDbContext db, long userID) => s_rows.UsernameOrNull(db, userID);

		public static Task<string?> StateOf(AppDbContext db, long userID) => s_rows.StateOf(db, userID);

		public static Task<Dictionary<long, string>> UsernamesOf(AppDbContext db, IReadOnlyCollection<long> userIDs) => s_rows.UsernamesOf(db, userIDs);

		public static Task<string> GetDisplayName(AppDbContext db, long userId) => s_rows.GetDisplayName(db, userId);

		public static Task<UserLobbyPreferences?> GetUserLobbyPreferences(AppDbContext db, long userId) => s_rows.GetUserLobbyPreferences(db, userId);

		public static Task SetFavorite_LimitSuperweapons(AppDbContext db, long userId, bool bLimitSuperweapons) => s_rows.SetFavorite_LimitSuperweapons(db, userId, bLimitSuperweapons);

		public static Task SetFavorite_Map(AppDbContext db, long userId, string strMap) => s_rows.SetFavorite_Map(db, userId, strMap);

		public static Task SetFavorite_StartingMoney(AppDbContext db, long userId, int startingMoney) => s_rows.SetFavorite_StartingMoney(db, userId, startingMoney);

		public static Task SetFavorite_Side(AppDbContext db, long userId, int side) => s_rows.SetFavorite_Side(db, userId, side);

		public static Task<bool> SetUndercover(AppDbContext db, long userId, bool undercover) => s_rows.SetUndercover(db, userId, undercover);

		public static Task<List<long>> UndercoverUsers(AppDbContext db, CancellationToken cancellationToken = default) => s_rows.UndercoverUsers(db, cancellationToken);

		public static Task SetFavorite_Color(AppDbContext db, long userId, int color) => s_rows.SetFavorite_Color(db, userId, color);

		public static Task<EloData> GetELOData(AppDbContext db, long userId, string game) => s_rows.GetELOData(db, userId, game);

		public static Task<long?> UpdateLastLoginData(AppDbContext db, long userId, string ipAddr, string client, string? country, bool isReconnect, EUserSessionType? sessionType = null, string? authorizationID = null) => s_rows.UpdateLastLoginData(db, userId, ipAddr, client, country, isReconnect, sessionType, authorizationID);

		public static Task SaveELOData(AppDbContext db, long userId, string game, EloData newEloData, CancellationToken cancellationToken = default) => s_rows.SaveELOData(db, userId, game, newEloData, cancellationToken);

		public static Task<bool> SaveExternalELOData(AppDbContext db, long userId, EloData newEloData, CancellationToken cancellationToken = default) => s_rows.SaveExternalELOData(db, userId, newEloData, cancellationToken);
	}
}
