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
using System.Globalization;

namespace GenOnlineService.Identity
{
	// The users, their identities, agreements, preferences and ratings; registered once and handed to whoever needs it
	public sealed class UserRepository
	{
		public void Add(AppDbContext db, User user) => db.Users.Add(user);

		public Task<User?> GetTrackedByEmail(AppDbContext db, string normalizedEmail) => db.Users.AsTracking().FirstOrDefaultAsync(u => u.EmailNormalized == normalizedEmail);

		public Task<string?> NormalizedEmailOf(AppDbContext db, Int64 userID) => db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.EmailNormalized).FirstOrDefaultAsync();

		public Task SetLastSignIn(AppDbContext db, Int64 userID, DateTime now) => db.Users.Where(u => u.ID == userID).ExecuteUpdateAsync(setters => setters.SetProperty(u => u.LastSignInAt, now));

		// Only while the security stamp is still the one the caller read; the number of rows changed
		public Task<int> SetPassword(AppDbContext db, Int64 userID, string? stamp, string passwordHash, DateTime now) =>
			db.Users.Where(u => u.ID == userID && u.SecurityStamp == stamp).ExecuteUpdateAsync(setters => setters
				.SetProperty(u => u.PasswordHash, passwordHash)
				.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N"))
				.SetProperty(u => u.LockoutEndAt, (DateTime?)null)
				.SetProperty(u => u.FailedSignInCount, 0)
				.SetProperty(u => u.UpdatedAt, now));

		public Task RenewSecurityStamp(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N")));

		// The state of every account that is not active
		public Task<Dictionary<Int64, string>> InactiveStates(AppDbContext db) =>
			db.Users.AsNoTracking().Where(u => u.State != UserStates.Active).ToDictionaryAsync(u => u.ID, u => u.State);

		// The active accounts that owe a new name
		public async Task<HashSet<Int64>> NameRequiredIDs(AppDbContext db) =>
			(await db.Users.AsNoTracking().Where(u => u.NameRequiredAt != null && u.State == UserStates.Active).Select(u => u.ID).ToListAsync()).ToHashSet();

		// The subjects of blocked accounts that still hold an authorization in the given status
		public Task<List<string>> BlockedSubjectsWithValidAuthorizations(AppDbContext db, string valid) =>
			db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>().AsNoTracking()
				.Where(a => a.Status == valid && db.Users.Any(u => u.State == UserStates.Blocked && u.ID.ToString() == a.Subject))
				.Select(a => a.Subject!)
				.Distinct()
				.ToListAsync();

		public Task<List<UserIdentity>> IdentitiesOldestFirst(AppDbContext db, Int64 userID) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).OrderBy(i => i.CreatedAt).ToListAsync();

		public void AddIdentity(AppDbContext db, UserIdentity identity) => db.Identities.Add(identity);

		public Task<UserIdentity?> GetIdentityTracked(AppDbContext db, string provider, string subject) =>
			db.Identities.AsTracking().FirstOrDefaultAsync(i => i.Provider == provider && i.ExternUid == subject);

		public Task<bool> HasIdentity(AppDbContext db, Int64 userID, string provider) => db.Identities.AnyAsync(i => i.UserID == userID && i.Provider == provider);

		public Task<int> IdentityCount(AppDbContext db, Int64 userID, List<string> providers) =>
			db.Identities.AsNoTracking().CountAsync(i => i.UserID == userID && providers.Contains(i.Provider));

		public Task<int> OtherPasskeyCount(AppDbContext db, Int64 userID, byte[] credentialId) =>
			db.UserPasskeys.AsNoTracking().CountAsync(p => p.UserID == userID && p.CredentialId != credentialId);

		public Task<int> DeleteRecoveryCodes(AppDbContext db, Int64 userID) => db.UserRecoveryCodes.Where(c => c.UserID == userID).ExecuteDeleteAsync();

		// The player's tokens that still work, tracked so the caller can revoke them
		public Task<List<ApiToken>> TrackedLiveTokensOf(AppDbContext db, Int64 userID, DateTime now) =>
			db.ApiTokens.AsTracking().Where(t => t.OwnerUserID == userID && (t.RevokedAt == null || t.RevokedAt > now) && t.ExpiresAt > now).ToListAsync();

		public async Task<List<(string Document, string Version)>> AgreedVersionsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			(await db.UserAgreements.AsNoTracking().Where(a => a.UserID == userID).Select(a => new { a.Document, a.Version }).ToListAsync(cancellationToken))
			.Select(a => (a.Document, a.Version)).ToList();

		public Task<List<UserAgreement>> AgreementsOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.UserAgreements.AsNoTracking().Where(a => a.UserID == userID).ToListAsync(cancellationToken);

		public Task<bool> HasAgreed(AppDbContext db, Int64 userID, string document, string version) =>
			db.UserAgreements.AnyAsync(a => a.UserID == userID && a.Document == document && a.Version == version);

		public void AddAgreement(AppDbContext db, UserAgreement agreement) => db.UserAgreements.Add(agreement);

		// Tracked, for an edit the caller saves
		public Task<User?> GetTracked(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) => db.Users.AsTracking().FirstOrDefaultAsync(u => u.ID == userID, cancellationToken);

		// The rows about the player that an erasure removes outright; the users row, matches, devices and moderation records are handled apart
		public async Task DeletePersonalRows(AppDbContext db, Int64 userID, CancellationToken cancellationToken)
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

		public Task<List<UserIdentity>> IdentitiesOf(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).ToListAsync(cancellationToken);

		public Task<int> DeleteIdentities(AppDbContext db, Int64 userID, CancellationToken cancellationToken = default) =>
			db.Identities.Where(i => i.UserID == userID).ExecuteDeleteAsync(cancellationToken);

		// default when there is no such account
		public Task<DateTime> CreatedAt(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).Select(u => u.CreatedAt).FirstOrDefaultAsync();

		public Task<string?> EmailOf(AppDbContext db, Int64 userID) => db.Users.Where(u => u.ID == userID).Select(u => u.Email).FirstOrDefaultAsync();

		public async Task<List<(Int64 ID, string? Email)>> EmailsOf(AppDbContext db, List<Int64> ids) =>
			(await db.Users.Where(u => ids.Contains(u.ID)).Select(u => new { u.ID, u.Email }).ToListAsync()).Select(u => (u.ID, u.Email)).ToList();

		public Task<Dictionary<long, DateTime>> CreatedAtOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.CreatedAt, cancellationToken);

		public Task<Dictionary<long, DateTime?>> LastSignInOf(AppDbContext db, IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().Where(u => ids.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.LastSignInAt, cancellationToken);

		// null when the account does not exist
		public async Task<(DateTime CreatedAt, DateTime? LastSignInAt)?> SignUpAndSignInOf(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var user = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => new { u.CreatedAt, u.LastSignInAt }).FirstOrDefaultAsync(cancellationToken);
			return user == null ? null : (user.CreatedAt, user.LastSignInAt);
		}

		private static readonly ILogger s_log = AppLog.For(typeof(Database.Users));

		private const int FavoriteMapMaxLength = 128;

		// Another account already uses this exact address (the login identifier). The mailbox may be shared; erased accounts
		// keep no address, and provider accounts have none, so neither holds one.
		public Task<bool> AddressHeldByOther(AppDbContext db, string? normalizedEmail, Int64 userID, CancellationToken cancellationToken = default)
		{
			if (normalizedEmail == null)
			{
				return Task.FromResult(false);
			}
			return db.Users.AsNoTracking().AnyAsync(u => u.EmailNormalized == normalizedEmail && u.ID != userID, cancellationToken);
		}

		public async Task<Dictionary<long, EloData>> GetBulkELOData(AppDbContext db, List<long> userIds, string game)
		{
			if (userIds == null || userIds.Count == 0)
				return new();

			// A failed read throws, because a base rating in its place would overwrite the stored one
			Dictionary<long, EloData> results = await Database.PlayerRatings.GetBulk(db, userIds, game);

			foreach (long id in userIds)
			{
				if (!results.ContainsKey(id))
					results[id] = new EloData(EloConfig.BaseRating, EloConfig.BaseRating, 0);
			}

			return results;
		}

		public async Task<User> Create(AppDbContext db, string username, Int64? userId = null)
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
				await Database.DisplayNames.AssignNewUser(db, user, attempt);
				db.Users.Add(user);
				try
				{
					await db.SaveChangesAsync();
					return user;
				}
				catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex) && attempt < Database.DisplayNames.NewUserAttempts)
				{
					// a look-alike sign-up took the same tag at the same moment, so pick another
					db.Entry(user).State = EntityState.Detached;
				}
			}
		}

#if DEBUG
		internal async Task CreateUserIfNotExists_DevAccount(AppDbContext db, long userId, string displayName)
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

		public async Task<UserBanStatus?> GetUserBanStatus(AppDbContext db, long userId)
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

		// Every account a typed id, name or name#tag stands for
		public async Task<List<long>> PlayersNamed(AppDbContext db, string text, CancellationToken cancellationToken = default)
		{
			if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
			{
				return [id];
			}

			int hash = text.LastIndexOf('#');
			if (hash > 0 && Int32.TryParse(text.AsSpan(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int tag) && text.Length - hash - 1 <= 4)
			{
				string tagged = NameNormalizer.Normalize(text.Substring(0, hash).Trim());
				return await db.Users.AsNoTracking().Where(u => u.UsernameNormalized == tagged && u.NameTag == tag).Select(u => u.ID).ToListAsync(cancellationToken);
			}

			string name = NameNormalizer.Normalize(text);
			return await db.Users.AsNoTracking().Where(u => u.UsernameNormalized == name).Select(u => u.ID).ToListAsync(cancellationToken);
		}

		public async Task<bool> Exists(AppDbContext db, long userId)
		{
			return await db.Users.AsNoTracking().AnyAsync(u => u.ID == userId);
		}

		public Task<User?> Find(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.ID == userID, cancellationToken);

		public Task<List<UserIdentity>> IdentitiesByProvider(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Identities.AsNoTracking().Where(i => i.UserID == userID).OrderBy(i => i.Provider).ToListAsync(cancellationToken);

		public Task<string?> UsernameOrNull(AppDbContext db, long userID) =>
			db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => (string?)u.Username).FirstOrDefaultAsync();

		public Task<string?> StateOf(AppDbContext db, long userID) =>
			db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => (string?)u.State).FirstOrDefaultAsync();

		public Task<Dictionary<long, string>> UsernamesOf(AppDbContext db, IReadOnlyCollection<long> userIDs) =>
			db.Users.AsNoTracking().Where(u => userIDs.Contains(u.ID)).Select(u => new { u.ID, u.Username }).ToDictionaryAsync(u => u.ID, u => u.Username);

		public async Task<string> GetDisplayName(AppDbContext db, long userId)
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

		public async Task<UserLobbyPreferences?> GetUserLobbyPreferences(AppDbContext db, long userId)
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

		private async Task<bool> SetPreference(AppDbContext db, long userId, Action<PlayerPreference> apply, string operation)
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

		public Task SetFavorite_LimitSuperweapons(AppDbContext db, long userId, bool bLimitSuperweapons)
		{
			return SetPreference(db, userId, p => p.LimitSuperweapons = bLimitSuperweapons, "SetFavorite_LimitSuperweapons");
		}

		public Task SetFavorite_Map(AppDbContext db, long userId, string strMap)
		{
			string cleanMap = TextSanitizer.Clean(strMap, FavoriteMapMaxLength);
			return SetPreference(db, userId, p => p.Map = cleanMap, "SetFavorite_Map");
		}

		public Task SetFavorite_StartingMoney(AppDbContext db, long userId, int startingMoney)
		{
			return SetPreference(db, userId, p => p.StartingMoney = startingMoney, "SetFavorite_StartingMoney");
		}

		public Task SetFavorite_Side(AppDbContext db, long userId, int side)
		{
			return SetPreference(db, userId, p => p.Side = side, "SetFavorite_Side");
		}

		public async Task<bool> SetUndercover(AppDbContext db, long userId, bool undercover)
		{
			return await SetPreference(db, userId, p => p.Undercover = undercover, "SetUndercover");
		}

		public Task<List<long>> UndercoverUsers(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.PlayerPreferences.AsNoTracking().Where(p => p.Undercover).Select(p => p.UserID).ToListAsync(cancellationToken);

		public Task SetFavorite_Color(AppDbContext db, long userId, int color)
		{
			return SetPreference(db, userId, p => p.Color = color, "SetFavorite_Color");
		}

		// The rating of the external leaderboard when it rates the game, else the stored one
		public async Task<EloData> GetELOData(AppDbContext db, long userId, string game)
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
				Dictionary<long, EloData> stored = await Database.PlayerRatings.GetBulk(db, new List<long> { userId }, game);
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
		public async Task<long?> UpdateLastLoginData(AppDbContext db, long userId, string ipAddr, string client, string? country, bool isReconnect, EUserSessionType? sessionType = null, string? authorizationID = null)
		{
			try
			{
				DateTime now = DateTime.UtcNow;

				await db.Users
					.Where(u => u.ID == userId)
					.ExecuteUpdateAsync(setters => setters.SetProperty(u => u.LastSignInAt, now));

				long? machineID = sessionType == EUserSessionType.GameClient && authorizationID != null
					? await Database.GameSessionStore.MachineOf(db, userId, EUserSessionType.GameClient, authorizationID)
					: null;
				return await Database.SessionEvents.Record(db, userId, isReconnect ? SessionEventKinds.Refresh : SessionEventKinds.Start, SessionEventResults.Ok, client, ipAddr, country, machineID);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "UpdateLastLoginData failed");
				return null;
			}
		}

		public async Task SaveELOData(AppDbContext db, long userId, string game, EloData newEloData, CancellationToken cancellationToken = default)
		{
			try
			{
				await Database.PlayerRatings.Save(db, userId, game, newEloData, cancellationToken);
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

		public async Task<bool> SaveExternalELOData(AppDbContext db, long userId, EloData newEloData, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(db);
			ArgumentNullException.ThrowIfNull(newEloData);

			if (!await db.Users.AnyAsync(u => u.ID == userId, cancellationToken))
			{
				return false;
			}

			await Database.PlayerRatings.Save(db, userId, ClientGames.ZeroHour, newEloData, cancellationToken);
			return true;
		}

		// The staff name reset that left the player owing a name, null when no name is owed or a new account owes one
		public async Task<AuditLogEntry?> NameResetEntry(AppDbContext db, Int64 userID)
		{
			DateTime? since = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.NameRequiredAt).FirstOrDefaultAsync();
			if (since == null)
			{
				return null;
			}
			return await db.AuditLog.AsNoTracking()
				.Where(e => e.Action == ModerationActions.NameReset && e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.CreatedAt >= since)
				.OrderByDescending(e => e.ID)
				.FirstOrDefaultAsync();
		}
	}
}
