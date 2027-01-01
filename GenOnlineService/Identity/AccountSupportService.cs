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
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Cryptography;
using System.Text.Json;

namespace GenOnlineService.Identity
{
	// Password and two-factor resets and the erasure of an account, for the staff API, the CLI and a player closing their own account.
	// Each takes the caller's context and runs its own transaction; the staff API calls open one
	public sealed class AccountSupportService(IDbContextFactory<AppDbContext> dbFactory, ClanDirectory clans, UndercoverDirectory undercover, AuditRepository audit, UserRepository users, Names.DisplayNameRepository names, Rest.TokenService tokenService, ApiTokenCache tokenCache, SessionRevocation revocation, AccessControl access,
		CaseMediaRepository caseMedia, AccountDataDeletion dataDeletion, MatchRepository matchRows, StaffRoleReload roles, DeviceRepository devices)
	{
		public const string PasswordResetAction = "password_reset";
		public const string TwoFactorResetAction = "two_factor_reset";

		public const string NoPassword = "account.no_password";
		public const string NoTwoFactor = "account.no_two_factor";

		// no look-alikes (0/O, 1/l/I), so the password can be read out to its owner
		private const string PasswordAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
		private const int GeneratedLength = 20;

		public Task<string> ResetPassword(AppDbContext db, Int64 userID, string? password, int minLength, string actor, string? reason)
			=> ResetPassword(db, userID, password, minLength, CliActor(actor), reason, live: false);

		public Task ResetTwoFactor(AppDbContext db, Int64 userID, string actor, string? reason)
			=> ResetTwoFactor(db, userID, CliActor(actor), reason, live: false);

		public async Task<string> ResetPassword(AppDbContext db, Int64 userID, string? password, int minLength, Database.ModerationActor actor, string? reason, bool live)
		{
			User user = await Find(db, userID);
			if (user.Email == null)
			{
				throw new InvalidOperationException($"User {userID} has no email address to sign in with a password; it signs in with a provider only.");
			}

			string chosen = password ?? RandomNumberGenerator.GetString(PasswordAlphabet, GeneratedLength);
			if (chosen.Length < minLength || chosen.Length > PasswordSignInSettings.MaximumLength)
			{
				throw new InvalidOperationException($"Passwords must be at least {minLength} characters and at most {PasswordSignInSettings.MaximumLength}.");
			}

			await using var transaction = await db.Database.BeginTransactionAsync();
			user.PasswordHash = new PasswordHasher<User>().HashPassword(user, chosen);
			Unlock(user);
			(int signIns, int tokens) = await RevokeSignIns(db, userID, actor, PasswordResetAction);
			audit.AddAuditRow(db, Audit(PasswordResetAction, userID, actor, reason, signIns, tokens));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			await EndLive(db, userID, live, tokens, "password reset");
			return chosen;
		}

		public async Task ResetTwoFactor(AppDbContext db, Int64 userID, Database.ModerationActor actor, string? reason, bool live)
		{
			User user = await Find(db, userID);
			await using var transaction = await db.Database.BeginTransactionAsync();
			user.TwoFactorEnabled = false;
			user.AuthenticatorKey = null;
			Unlock(user);
			(int signIns, int tokens) = await RevokeSignIns(db, userID, actor, TwoFactorResetAction);
			audit.AddAuditRow(db, Audit(TwoFactorResetAction, userID, actor, reason, signIns, tokens));
			await db.SaveChangesAsync();
			await users.DeleteRecoveryCodes(db, userID);
			await transaction.CommitAsync();
			await EndLive(db, userID, live, tokens, "two-factor reset");
		}

		internal async Task<(int SignIns, int Tokens)> RevokeSignIns(AppDbContext db, Int64 userID, Database.ModerationActor actor, string action)
		{
			int signIns = await SignInRevocation.RevokeStored(db, userID);
			await Database.GameSessionStore.DeleteUser(db, userID, null);

			DateTime now = DateTime.UtcNow;
			List<ApiToken> owned = await users.TrackedLiveTokensOf(db, userID, now);
			var tokenActor = new Rest.ApiTokenActor(actor.Kind, actor.UserID, actor.Name, actor.Source);
			int tokens = 0;
			foreach (ApiToken token in owned)
			{
				if (await tokenService.Revoke(db, tokenActor, token, action))
				{
					tokens++;
				}
			}
			return (signIns, tokens);
		}

		internal async Task EndLive(AppDbContext db, Int64 userID, bool live, int tokens, string reason)
		{
			if (tokens > 0)
			{
				await tokenCache.Reload(db);
			}
			if (live)
			{
				await revocation.RevokeUser(userID, false, reason);
			}
		}

		private async Task<User> Find(AppDbContext db, Int64 userID)
			=> await users.GetTracked(db, userID) ?? throw new InvalidOperationException($"No user with id {userID}.");

		private static void Unlock(User user)
		{
			user.LockoutEndAt = null;
			user.FailedSignInCount = 0;
			user.SecurityStamp = Guid.NewGuid().ToString("N");
			user.UpdatedAt = DateTime.UtcNow;
		}

		private static Database.ModerationActor CliActor(string actor) => new() { Kind = AuditActorKinds.Cli, Name = actor, Source = ModerationSources.Cli };

		private static AuditLogEntry Audit(string action, Int64 userID, Database.ModerationActor actor, string? reason, int signInsRevoked, int tokensRevoked) => new()
		{
			CreatedAt = DateTime.UtcNow,
			ActorKind = actor.Kind,
			ActorID = actor.UserID,
			Actor = actor.Name.Length > 64 ? actor.Name.Substring(0, 64) : actor.Name,
			Action = action,
			TargetKind = AuditTargetKinds.User,
			TargetID = userID,
			Reason = String.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
			Source = actor.Source,
			Details = JsonSerializer.Serialize(new { sign_ins_revoked = signInsRevoked, tokens_revoked = tokensRevoked })
		};

		// The staff API's reset: refused for a missing account and one that signs in with a provider only
		public async Task<(string? Password, Failure? Refused)> ResetPasswordForStaff(Int64 userID, int minLength, Database.ModerationActor actor, string? reason)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			User? user = await users.Find(db, userID);
			if (user == null)
			{
				return (null, Result.NotFound("user"));
			}
			// the CLI's own rule: without an email address the account signs in with a provider only
			if (user.Email == null)
			{
				return (null, Result.Fail(NoPassword));
			}

			return (await ResetPassword(db, userID, null, minLength, actor, reason, live: true), null);
		}

		// The staff API's reset: refused for a missing account and one without two-factor sign-in
		public async Task<Failure?> ResetTwoFactorForStaff(Int64 userID, Database.ModerationActor actor, string? reason)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			User? user = await users.Find(db, userID);
			if (user == null)
			{
				return Result.NotFound("user");
			}
			if (!user.TwoFactorEnabled)
			{
				return Result.Fail(NoTwoFactor);
			}

			await ResetTwoFactor(db, userID, actor, reason, live: true);
			return null;
		}

		// caseMediaStore holds the case videos and screenshots (CaseMediaSettings.Store); without it their rows still go and the files are logged as left behind
		public async Task<ErasureResult> Erase(AppDbContext db, Int64 userID, Database.ModerationActor actor, string? reason, bool live, GenOnlineService.Service.IMatchDataStore? caseMediaStore, CancellationToken cancellationToken = default)
		{
			User? user = await users.GetTracked(db, userID, cancellationToken);
			if (user == null)
			{
				return new ErasureResult(false, false, false, 0);
			}
			if (await db.ErasedAccounts.AnyAsync(e => e.UserID == userID, cancellationToken))
			{
				return new ErasureResult(true, true, false, 0);
			}

			DateTime now = DateTime.UtcNow;
			bool banned = await SanctionRepository.ActiveSanctions(db, SanctionTypes.Ban, now).AnyAsync(s => s.UserID == userID, cancellationToken);
			// read before the row is cleared: a ban keeps its hash
			string? email = user.Email;

			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

			// claim the erased_accounts row first: a concurrent erasure waits on its key and fails, so only one writes and audits
			db.ErasedAccounts.Add(new ErasedAccount { UserID = userID, ErasedAt = now });
			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				await transaction.RollbackAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return new ErasureResult(true, true, false, 0);
			}

			(int signIns, int tokens) = await RevokeSignIns(db, userID, actor, AccountErasure.Action);

			string name = AccountErasure.TombstoneName();
			user.Username = name;
			user.UsernameNormalized = NameNormalizer.Normalize(name);
			user.NameTag = await names.FreeTag(db, name, userID);
			user.Email = null;
			user.EmailNormalized = null;
			user.EmailConfirmedAt = null;
			user.PasswordHash = null;
			user.AuthenticatorKey = null;
			user.TwoFactorEnabled = false;
			user.SecurityStamp = Guid.NewGuid().ToString("N");
			user.LockoutEndAt = null;
			user.FailedSignInCount = 0;
			user.LastSignInAt = null;
			user.RenamedAt = null;
			user.NameRequiredAt = null;
			user.State = UserStates.Deactivated;
			user.UpdatedAt = now;
			await db.SaveChangesAsync(cancellationToken);
			db.ChangeTracker.Clear();

			await users.DeletePersonalRows(db, userID, cancellationToken);
			await dataDeletion.DeleteAsync(db, userID, cancellationToken);
			IReadOnlyList<string> caseMediaFiles = await caseMedia.DeleteOfUser(db, userID, cancellationToken);

			if (banned)
			{
				await HoldForBan(db, userID, email, now, cancellationToken);
			}
			else
			{
				await db.IdentifierHashes.Where(h => h.UserID == userID).ExecuteDeleteAsync(cancellationToken);
				await devices.DeleteOf(db, userID, cancellationToken);
			}
			await users.DeleteIdentities(db, userID, cancellationToken);

			int matches = await matchRows.RemoveNameOf(db, userID, cancellationToken);

			// no name: the staff log outlives the erasure
			audit.AddEntry(db, actor, AccountErasure.Action, AuditTargetKinds.User, userID, reason,
				new { sign_ins = signIns, tokens, matches, ban_held = banned ? 1 : 0, case_media = caseMediaFiles.Count }, now);
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);

			// the files go only once the rows are gone for good; one that cannot be deleted is logged with its key and the erasure stands
			await caseMedia.DeleteFiles(caseMediaStore, caseMediaFiles, CancellationToken.None);

			// the group rows went with the erasure, the clan tag no longer shows on the name
			clans.Set(userID, null);
			undercover.Set(userID, false);

			await EndLive(db, userID, live, tokens, "account erased");
			if (live)
			{
				await access.RevokeInactiveUser(db, userID, UserStates.Deactivated);
				await roles.RunAsync(db);
			}

			return new ErasureResult(true, false, banned, matches);
		}

		private async Task HoldForBan(AppDbContext db, Int64 userID, string? email, DateTime now, CancellationToken cancellationToken)
		{
			Int64 banID = (await SanctionRepository.ActiveSanctions(db, SanctionTypes.Ban, now)
				.Where(s => s.UserID == userID)
				.OrderByDescending(s => s.ExpiresAt == null)
				.ThenByDescending(s => s.ExpiresAt)
				.FirstAsync(cancellationToken)).ID;

			await db.IdentifierHashes.Where(h => h.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			if (IdentifierHashes.EmailHash(email) is byte[] address)
			{
				db.IdentifierHashes.Add(new IdentifierHash { UserID = userID, Kind = HashedIdentifierKinds.Email, ValueHmac = address, SanctionID = banID, CreatedAt = now });
			}

			List<UserIdentity> identities = await users.IdentitiesOf(db, userID, cancellationToken);
			foreach (UserIdentity identity in identities)
			{
				string kind = HashedIdentifierKinds.Provider(identity.Provider);
				db.IdentifierHashes.Add(new IdentifierHash { UserID = userID, Kind = kind, ValueHmac = IdentifierHashes.Hash(kind, identity.ExternUid), SanctionID = banID, CreatedAt = now });
			}
			await db.SaveChangesAsync(cancellationToken);
			db.ChangeTracker.Clear();

			await devices.ClearRawValues(db, userID, cancellationToken);
		}
	}

	public static class AccountWiring
	{
		public static IServiceCollection AddAccountSupport(this IServiceCollection services)
		{
			// the chat adds these too, and a host may have the accounts without it
			services.TryAddSingleton<ChatRepository>();
			services.TryAddSingleton<ReportRepository>();
			services.TryAddSingleton<FeedbackRepository>();
			services.AddMatches();
			return services
				.AddRoles()
				.AddSingleton<AccountDataDeletion>()
				.AddSingleton<AccountSupportService>()
				.AddSingleton<DiscordLinkService>()
				.AddSingleton<AgreementService>()
				.AddSingleton<GameSessionService>()
				.AddSocial()
				.AddClans()
				.AddModeration()
				.AddSessionAccess();
		}

		// Token authentication and the OpenIddict core add these too, and a host may have only one of the three.
		// The session registry comes from the host
		public static IServiceCollection AddSessionAccess(this IServiceCollection services)
		{
			UserWiring.AddUsers(services);
			services.TryAddSingleton<GameSessions>();
			services.TryAddSingleton<Realtime.RealtimeControl>();
			services.TryAddSingleton<ClientRegistry>();
			services.TryAddSingleton<SessionRevocation>();
			services.TryAddSingleton<SignInRevocation>();
			services.TryAddSingleton<AccessControl>();
			return services;
		}
	}
}
