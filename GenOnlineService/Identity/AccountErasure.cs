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

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GenOnlineService.Identity
{
	public sealed record ErasureResult(bool Found, bool AlreadyErased, bool BanHeld, int MatchesRenamed);

	// Own table, not a users column, so the users table keeps its shape.
	public class ErasedAccount
	{
		public Int64 UserID { get; set; }
		public DateTime ErasedAt { get; set; } = DateTime.UnixEpoch;
	}

	public class ErasedAccountConfiguration : IEntityTypeConfiguration<ErasedAccount>
	{
		public void Configure(EntityTypeBuilder<ErasedAccount> builder)
		{
			builder.ToTable("erased_accounts");
			builder.HasKey(e => e.UserID);
			builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
			builder.Property(e => e.ErasedAt).HasColumnName("erased_at");
		}
	}

	// The users row stays as a tombstone under the same id so matches, stats and sanctions keep pointing at it.
	// During an active ban the email and provider ids stay as keyed hashes (IdentifierHashes) so they cannot sign up again.
	// Device rows keep value_hmac for evasion matching; PurgeEndedHolds drops the hashes once no ban is active, the device purge 90 days later.
	// Replay files and moderation records keep their own retention, except the case videos and screenshots about the player: their rows
	// go with the erasure and their files right after it.
	public static class AccountErasure
	{
		public const string Action = "account_erase";

		// "Deleted" plus six digits: never a chosen name, spread over many names so tags never run out
		public static string TombstoneName() => "Deleted" + Random.Shared.Next(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

		private static readonly string s_tombstoneKey = Names.NameKey.Of("Deleted");
		private static readonly HashSet<string> s_digitKeys = Enumerable.Range(0, 10).Select(d => Names.NameKey.Of(d.ToString(CultureInfo.InvariantCulture))).ToHashSet(StringComparer.Ordinal);

		// Look-alikes of TombstoneName (De1eted, OOOOOO) that no live player may take
		public static bool IsTombstoneShaped(string name)
		{
			return name.Length == 13
				&& String.Equals(Names.NameKey.Of(name.Substring(0, 7)), s_tombstoneKey, StringComparison.Ordinal)
				&& name.Substring(7).All(c => s_digitKeys.Contains(Names.NameKey.Of(c.ToString())));
		}

		// caseMediaStore holds the case videos and screenshots (CaseMediaSettings.Store); without it their rows still go and the files are logged as left behind
		public static async Task<ErasureResult> Erase(AppDbContext db, Int64 userID, Database.ModerationActor actor, string? reason, bool live, GenOnlineService.Service.IMatchDataStore? caseMediaStore, CancellationToken cancellationToken = default)
		{
			User? user = await Database.Users.GetTracked(db, userID, cancellationToken);
			if (user == null)
			{
				return new ErasureResult(false, false, false, 0);
			}
			if (await db.ErasedAccounts.AnyAsync(e => e.UserID == userID, cancellationToken))
			{
				return new ErasureResult(true, true, false, 0);
			}

			DateTime now = DateTime.UtcNow;
			bool banned = await Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now).AnyAsync(s => s.UserID == userID, cancellationToken);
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

			(int signIns, int tokens) = await UserResets.RevokeSignIns(db, userID, actor, Action);

			string name = TombstoneName();
			user.Username = name;
			user.UsernameNormalized = NameNormalizer.Normalize(name);
			user.NameTag = await Database.DisplayNames.FreeTag(db, name, userID);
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

			await Database.Users.DeletePersonalRows(db, userID, cancellationToken);
			await Database.Chat.DeleteUserData(db, userID, cancellationToken);
			IReadOnlyList<string> caseMediaFiles = await Database.CaseMediaStore.DeleteOfUser(db, userID, cancellationToken);

			if (banned)
			{
				await HoldForBan(db, userID, email, now, cancellationToken);
			}
			else
			{
				await db.IdentifierHashes.Where(h => h.UserID == userID).ExecuteDeleteAsync(cancellationToken);
				await Database.UserDevices.DeleteOf(db, userID, cancellationToken);
			}
			await Database.Users.DeleteIdentities(db, userID, cancellationToken);

			int matches = await Database.MatchHistory.RemoveNameOf(db, userID, cancellationToken);

			// no name: the staff log outlives the erasure
			Database.Moderation.AddEntry(db, actor, Action, AuditTargetKinds.User, userID, reason,
				new { sign_ins = signIns, tokens, matches, ban_held = banned ? 1 : 0, case_media = caseMediaFiles.Count }, now);
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);

			// the files go only once the rows are gone for good; one that cannot be deleted is logged with its key and the erasure stands
			await Database.CaseMediaStore.DeleteFiles(caseMediaStore, caseMediaFiles, CancellationToken.None);

			// the group rows went with the erasure, the clan tag no longer shows on the name
			GenOnlineService.ClanDirectory.Set(userID, null);
			GenOnlineService.UndercoverDirectory.Set(userID, false);

			await UserResets.EndLive(db, userID, live, tokens, "account erased");
			if (live)
			{
				await AccessControl.RevokeInactiveUser(db, userID, UserStates.Deactivated);
				await StaffRoles.Reload(db);
			}

			return new ErasureResult(true, false, banned, matches);
		}

		private static async Task HoldForBan(AppDbContext db, Int64 userID, string? email, DateTime now, CancellationToken cancellationToken)
		{
			Int64 banID = (await Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now)
				.Where(s => s.UserID == userID)
				.OrderByDescending(s => s.ExpiresAt == null)
				.ThenByDescending(s => s.ExpiresAt)
				.FirstAsync(cancellationToken)).ID;

			await db.IdentifierHashes.Where(h => h.UserID == userID).ExecuteDeleteAsync(cancellationToken);
			if (IdentifierHashes.EmailHash(email) is byte[] address)
			{
				db.IdentifierHashes.Add(new IdentifierHash { UserID = userID, Kind = HashedIdentifierKinds.Email, ValueHmac = address, SanctionID = banID, CreatedAt = now });
			}

			List<UserIdentity> identities = await Database.Users.IdentitiesOf(db, userID, cancellationToken);
			foreach (UserIdentity identity in identities)
			{
				string kind = HashedIdentifierKinds.Provider(identity.Provider);
				db.IdentifierHashes.Add(new IdentifierHash { UserID = userID, Kind = kind, ValueHmac = IdentifierHashes.Hash(kind, identity.ExternUid), SanctionID = banID, CreatedAt = now });
			}
			await db.SaveChangesAsync(cancellationToken);
			db.ChangeTracker.Clear();

			await Database.UserDevices.ClearRawValues(db, userID, cancellationToken);
		}
	}
}
