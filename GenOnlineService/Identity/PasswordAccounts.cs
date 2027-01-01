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

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Net.Mail;

namespace GenOnlineService.Identity
{
	public sealed record PasswordAccountResult(User? User, string? Error)
	{
		public static PasswordAccountResult Refused(string error) => new(null, error);
	}

	public sealed partial class PasswordAccounts
	{
		private readonly StaffRoleMap m_staffRoles;
		public const string ErrorHoneypot = "honeypot";
		public const string ErrorInvalidEmail = "invalid_email";
		public const string ErrorEmailDenied = "email_denied";
		public const string ErrorEmailTaken = "email_taken";
		public const string ErrorNameInvalid = "name_invalid";
		public const string ErrorNameLength = "name_length";
		public const string ErrorNameReserved = "name_reserved";
		public const string ErrorPasswordTooShort = "password_too_short";
		public const string ErrorPasswordTooLong = "password_too_long";
		public const string ErrorSignUpFailed = "sign_up_failed";
		public const string ErrorWrongCredentials = "wrong_credentials";
		public const string ErrorBlocked = UpstreamAccounts.ErrorBlocked;
		public const string ErrorDeactivated = UpstreamAccounts.ErrorDeactivated;
		public const string ErrorTwoFactorRequired = "two_factor_required";

		public const string PasswordMethod = "password";

		private static readonly ILogger s_log = AppLog.For(typeof(PasswordAccounts));
		private readonly AuditRepository m_audit;
		private readonly AccountsSettings m_accountsSettings;
		private readonly PasswordSignInSettings m_settings;
		private readonly UserManager<User> m_users;
		private readonly SignInManager<User> m_signIn;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly UserRepository m_accounts;
		private readonly RoleRepository m_roles;
		private readonly DeviceRepository m_devices;
		private readonly TextRules.TextRuleService m_textRules;

		public PasswordAccounts(StaffRoleMap staffRoles, AccountsSettings settings, UserManager<User> users, SignInManager<User> signIn, IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, UserRepository accounts, RoleRepository roles, DeviceRepository devices, TextRules.TextRuleService textRules)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_textRules = textRules;
			m_devices = devices;
			m_accountsSettings = settings;
			m_settings = settings.Password;
			m_users = users;
			m_signIn = signIn;
			m_dbFactory = dbFactory;
			m_accounts = accounts;
			m_roles = roles;
		}

		// Whether a role of the user holds a permission that needs a second factor. Read from the database, not the few-second cache, so a
		// fresh grant counts at once and a failed read fails the request instead of passing as not needed
		public async Task<bool> NeedsTwoFactor(Int64 userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			List<string> roles = await m_roles.NamesOf(db, userID);
			return roles.Any(m_staffRoles.NeedsTwoFactor);
		}

		// A user with a password and no second factor sets it up before any token is issued when a role needs it: Identity rebuilds the cookie every minute, so its claims are not evidence
		public async Task<bool> MustSetUpTwoFactor(User user)
		{
			return !user.TwoFactorEnabled && user.PasswordHash != null && await NeedsTwoFactor(user.ID);
		}

		public async Task<PasswordAccountResult> SignUp(string? displayName, string? email, string? password, string? honeypot)
		{
			if (CheckName(displayName, honeypot, out string name) is string refused)
			{
				return PasswordAccountResult.Refused(refused);
			}

			string? address = ParseEmail(email);
			if (address == null)
			{
				return PasswordAccountResult.Refused(ErrorInvalidEmail);
			}
			if (IsDenied(address))
			{
				return PasswordAccountResult.Refused(ErrorEmailDenied);
			}

			var user = new User { Username = name, State = UserStates.Active, Email = address, EmailNormalized = NameNormalizer.Normalize(address) };
			IdentityResult created = await m_users.CreateAsync(user, password ?? String.Empty);
			if (!created.Succeeded)
			{
				string code = created.Errors.First().Code;
				return PasswordAccountResult.Refused(code switch
				{
					nameof(IdentityErrorDescriber.PasswordTooShort) => ErrorPasswordTooShort,
					MaximumLengthPasswordValidator.ErrorCode => ErrorPasswordTooLong,
					GoUserValidator.DuplicateEmail => ErrorEmailTaken,
					_ => ErrorSignUpFailed
				});
			}

			s_log.LogInformation("Created user {UserId} from a password sign-up", user.ID);
			return new PasswordAccountResult(user, null);
		}

		public async Task<PasswordAccountResult> SignIn(string? email, string? password)
		{
			string? address = ParseEmail(email);
			User? user = address == null ? null : await m_users.FindByEmailAsync(address);
			if (user == null || String.IsNullOrEmpty(password))
			{
				return PasswordAccountResult.Refused(ErrorWrongCredentials);
			}

			SignInResult checkedPassword = await m_signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
			if (!checkedPassword.Succeeded)
			{
				return PasswordAccountResult.Refused(ErrorWrongCredentials);
			}

			// the account's state is told only to whoever knows its password
			if (user.State == UserStates.Blocked)
			{
				return PasswordAccountResult.Refused(ErrorBlocked);
			}
			if (user.State == UserStates.Deactivated)
			{
				return PasswordAccountResult.Refused(ErrorDeactivated);
			}

			if (await m_users.GetTwoFactorEnabledAsync(user))
			{
				return new PasswordAccountResult(user, ErrorTwoFactorRequired);
			}

			return new PasswordAccountResult(user, null);
		}

		// Only that column is written: the caller's User may predate Identity's save (the failed count reset), and saving the whole row would undo it.
		public async Task RecordSignIn(User user)
		{
			DateTime now = DateTime.UtcNow;
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await m_accounts.SetLastSignIn(db, user.ID, now);
			user.LastSignInAt = now;
		}

		public async Task RecordBrowserFingerprint(User user, string? visitorId)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await m_devices.RegisterBrowserFingerprint(db, user.ID, visitorId);
		}

		// Written only while the stamp is still the one the link was issued against, so the link is single-use even when several requests (on several copies) redeem it at once.
		public async Task<bool> RedeemReset(User user, string passwordHash)
		{
			Int64 userID = user.ID;
			string? stamp = user.SecurityStamp;
			DateTime now = DateTime.UtcNow;
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var transaction = await db.Database.BeginTransactionAsync();
			int updated = await m_accounts.SetPassword(db, userID, stamp, passwordHash, now);
			if (updated == 0)
			{
				return false;
			}
			m_audit.AddAuditRow(db, new AuditLogEntry
			{
				CreatedAt = DateTime.UtcNow,
				ActorKind = AuditActorKinds.User,
				ActorID = userID,
				Actor = $"user:{userID}",
				Action = AccountSupportService.PasswordResetAction,
				TargetKind = AuditTargetKinds.User,
				TargetID = userID,
				Source = "web",
				Details = "{}"
			});
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			return true;
		}

		private static string? ParseEmail(string? email)
		{
			string trimmed = (email ?? String.Empty).Trim();
			if (trimmed.Length == 0 || trimmed.Length > User.EmailMaxLength || !MailAddress.TryCreate(trimmed, out MailAddress? parsed)
				|| !String.Equals(parsed.Address, trimmed, StringComparison.Ordinal) || !parsed.Host.Contains('.') || parsed.Host.EndsWith('.'))
			{
				return null;
			}
			return trimmed;
		}

		private bool IsDenied(string address)
		{
			string domain = address.Substring(address.LastIndexOf('@') + 1).ToLowerInvariant();
			return m_settings.EmailDomainDenyList.Any(d => domain == d || domain.EndsWith("." + d, StringComparison.Ordinal));
		}
	}

	// Identity's own validator assumes unique user names; display names are not (Name#tag).
	// An address is only a login identifier: a +tag or a dot makes another, and an address a ban holds is refused (IdentifierHashes).
	public sealed class GoUserValidator : IUserValidator<User>
	{
		public const string DuplicateEmail = nameof(IdentityErrorDescriber.DuplicateEmail);

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly UserRepository m_accounts;

		public GoUserValidator(IDbContextFactory<AppDbContext> dbFactory, UserRepository accounts)
		{
			m_dbFactory = dbFactory;
			m_accounts = accounts;
		}

		public async Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user)
		{
			if (user.Email == null)
			{
				return IdentityResult.Success;
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			string normalized = NameNormalizer.Normalize(user.Email);
			string? stored = user.ID == 0 ? null : await m_accounts.NormalizedEmailOf(db, user.ID);
			if (user.ID != 0 && String.Equals(stored, normalized, StringComparison.Ordinal))
			{
				return IdentityResult.Success;
			}

			if (await m_accounts.AddressHeldByOther(db, normalized, user.ID))
			{
				return IdentityResult.Failed(new IdentityError { Code = DuplicateEmail, Description = "This email address is already used by another account." });
			}

			bool taken = await IdentifierHashes.EmailHeldByBan(db, user.Email, user.ID, DateTime.UtcNow);
			return taken
				? IdentityResult.Failed(new IdentityError { Code = DuplicateEmail, Description = "This email address cannot be used while a ban on it is active." })
				: IdentityResult.Success;
		}
	}
}
