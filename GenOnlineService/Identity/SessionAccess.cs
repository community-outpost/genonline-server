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
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GenOnlineService.Identity
{
	public sealed record PlayBan(string Reason, DateTime? ExpiresAt);

	// A play-banned player may still call it with their session token: reading their sanctions and appealing them
	[AttributeUsage(AttributeTargets.Method)]
	public sealed class AllowBannedSessionAttribute : Attribute
	{
	}

	// Who may not sign in, play or chat, as this copy last read it
	public sealed class AccessControl(SessionRevocation revocation, GameSessions gameSessions, UserRepository users, SessionRegistry sessions)
	{
		// shortcut: the running service's instance for the callers that are still static, deleted with the last of them
		public static AccessControl Shared { get; set; } = new(new SessionRevocation(null, GameSessions.Shared), GameSessions.Shared, new UserRepository(new Names.DisplayNameRepository(), new SanctionRepository(new SanctionEvidenceRepository())), SessionRegistry.Shared);

		private static readonly ILogger s_log = AppLog.For(typeof(AccessControl));

		private volatile Dictionary<Int64, string> m_inactive = new();
		private volatile Dictionary<Int64, PlayBan> m_banned = new();
		private volatile Dictionary<Int64, DateTime> m_muted = new();
		private bool m_seeded;

		public bool IsInactive(Int64 userID) => m_inactive.ContainsKey(userID);

		public PlayBan? GetPlayBan(Int64 userID) => m_banned.GetValueOrDefault(userID);

		// Until when the player is muted, from the last reload so a lobby update costs no query
		public DateTime? GetMute(Int64 userID) => m_muted.TryGetValue(userID, out DateTime until) && until > DateTime.UtcNow ? until : null;

		// A mute always has an end, one without reads as the latest moment
		public static DateTime MutedUntilOf(Sanction mute) => mute.ExpiresAt == null ? DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc) : DateTime.SpecifyKind(mute.ExpiresAt.Value, DateTimeKind.Utc);

		internal static Dictionary<Int64, DateTime> MutesOf(IEnumerable<Sanction> mutes) => mutes.GroupBy(m => m.UserID).ToDictionary(g => g.Key, g => g.Select(MutedUntilOf).Max());

		private volatile HashSet<Int64> m_nameRequired = new();

		public bool MustChooseName(Int64 userID) => m_nameRequired.Contains(userID);

		private readonly SemaphoreSlim m_reloadGate = new SemaphoreSlim(1, 1);

		// A name chosen or set here lets the player in at once on this copy; other copies catch up on their reconcile tick.
		// Behind the reload gate, so a reload that read the database before the change cannot put the player back.
		public async Task NameChosen(Int64 userID)
		{
			await m_reloadGate.WaitAsync();
			try
			{
				if (m_nameRequired.Contains(userID))
				{
					m_nameRequired = new HashSet<Int64>(m_nameRequired.Where(id => id != userID));
				}
			}
			finally
			{
				m_reloadGate.Release();
			}
		}

		// Moderation calls this right after a ban as well as the reconcile tick, so reloads never overlap
		public async Task Reload(AppDbContext db)
		{
			await m_reloadGate.WaitAsync();
			try
			{
				await ReloadCore(db);
			}
			finally
			{
				m_reloadGate.Release();
			}
		}

		private async Task ReloadCore(AppDbContext db)
		{
			DateTime now = DateTime.UtcNow;

			Dictionary<Int64, string> inactive = await users.InactiveStates(db);

			List<Sanction> bans = await SanctionRepository.ActiveSanctions(db, SanctionTypes.Ban, now).ToListAsync();

			m_muted = MutesOf(await SanctionRepository.ActiveSanctions(db, SanctionTypes.Mute, now).ToListAsync());

			Dictionary<Int64, PlayBan> banned = bans
				.GroupBy(b => b.UserID)
				.ToDictionary(g => g.Key, g =>
				{
					Sanction longest = g.OrderByDescending(b => b.ExpiresAt == null).ThenByDescending(b => b.ExpiresAt).First();
					return new PlayBan(longest.Reason ?? String.Empty, longest.ExpiresAt);
				});

			HashSet<Int64> nameRequired = await users.NameRequiredIDs(db);

			Dictionary<Int64, string> previousInactive = m_inactive;
			Dictionary<Int64, PlayBan> previousBanned = m_banned;
			HashSet<Int64> previousNameRequired = m_nameRequired;
			bool bSeeded = m_seeded;

			m_inactive = inactive;
			m_banned = banned;
			m_nameRequired = nameRequired;
			m_seeded = true;

			// the first load only seeds, so a restart does not act on every existing ban again
			if (!bSeeded)
			{
				return;
			}

			foreach (Int64 userID in inactive.Keys.Where(id => !previousInactive.ContainsKey(id)))
			{
				s_log.LogInformation("User {UserId} became {State}: revoking every authorization", userID, inactive[userID]);
				await RevokeInactiveUser(db, userID, inactive[userID]);
			}

			foreach ((Int64 userID, PlayBan ban) in banned.Where(b => !previousBanned.ContainsKey(b.Key)))
			{
				s_log.LogInformation("User {UserId} was banned: revoking game client authorizations", userID);
				await revocation.RevokeUser(userID, true, "banned", ban);
			}

			// a name reset the API did not kick (the CLI runs apart from the service): a player still connected here is signed out now,
			// so the next sign-in asks for the new name.
			foreach (Int64 userID in nameRequired.Where(id => !previousNameRequired.Contains(id) && IsConnectedHere(id)))
			{
				s_log.LogInformation("User {UserId} must choose a new name: ending their sessions", userID);
				await revocation.RevokeUser(userID, false, "name reset", notice: Names.PlayerNames.ResetNotice((await users.NameResetEntry(db, userID))?.Reason));
			}
		}

		private bool IsConnectedHere(Int64 userID)
		{
			return sessions.GetAllDataFromUser(userID).Count > 0
				|| Enum.GetValues<EUserSessionType>().Any(type => type != EUserSessionType.None && gameSessions.Get(userID, type) != null);
		}

		// The block path and the startup sweep share this, so the two never diverge
		public async Task<int> RevokeInactiveUser(AppDbContext db, Int64 userID, string state)
		{
			await users.RenewSecurityStamp(db, userID);
			return await revocation.RevokeUser(userID, false, "account " + state);
		}

		public async Task SweepBlockedUsers(IDbContextFactory<AppDbContext> dbFactory)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			string valid = OpenIddictConstants.Statuses.Valid;

			List<string> subjects = await users.BlockedSubjectsWithValidAuthorizations(db, valid);

			if (subjects.Count == 0)
			{
				return;
			}

			_ = Task.Run(async () =>
			{
				try
				{
					await using AppDbContext revokeDb = await dbFactory.CreateDbContextAsync();
					foreach (string subject in subjects)
					{
						if (!Int64.TryParse(subject, out Int64 userID))
						{
							continue;
						}

						int revoked = await RevokeInactiveUser(revokeDb, userID, UserStates.Blocked);
						if (revoked == 0)
						{
							continue;
						}

						revokeDb.AuditLog.Add(new AuditLogEntry
						{
							CreatedAt = DateTime.UtcNow,
							ActorKind = AuditActorKinds.Cli,
							Actor = "startup",
							Action = "revoke_sessions",
							TargetKind = AuditTargetKinds.User,
							TargetID = userID,
							Reason = "account blocked while the service was stopped",
							Source = "startup_sweep",
							Details = JsonSerializer.Serialize(new { authorizations = revoked })
						});
						await revokeDb.SaveChangesAsync();
					}

					s_log.LogInformation("Startup sweep revoked the sign-ins of {Count} blocked user(s)", subjects.Count);
				}
				catch (Exception ex)
				{
					s_log.LogError(ex, "Startup sweep of blocked users failed");
				}
			});
		}
	}

	// The rules of OpenIddict's own PruneAsync as plain batched deletes; written while the service also ran on MariaDB, which refuses its LIMIT inside an IN subquery
	public static class OAuthMaintenance
	{
		private static readonly ILogger s_log = AppLog.For(typeof(OAuthMaintenance));
		private static DateTime s_lastPrune = DateTime.MinValue;

		private const int BatchSize = 1000;

		// redeemed refresh tokens stay this long so a late replay is still caught as reuse
		private static readonly TimeSpan s_retention = TimeSpan.FromDays(14);

		// an authorization without tokens is dead once its last refresh token could have expired
		private static readonly TimeSpan s_emptyAuthorizationAge = TimeSpan.FromDays(31);

		public static async Task PruneDaily(IServiceProvider services)
		{
			if (DateTime.UtcNow - s_lastPrune < TimeSpan.FromDays(1))
			{
				return;
			}

			s_lastPrune = DateTime.UtcNow;
			await using AppDbContext db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
			(long tokens, long authorizations) = await Prune(db, DateTime.UtcNow);
			s_log.LogInformation("Pruned {Tokens} OAuth tokens and {Authorizations} authorizations", tokens, authorizations);
		}

		public static async Task<(long Tokens, long Authorizations)> Prune(AppDbContext db, DateTime now)
		{
			DateTime threshold = now - s_retention;
			DateTime emptyThreshold = now - s_emptyAuthorizationAge;
			string valid = OpenIddictConstants.Statuses.Valid;
			string inactive = OpenIddictConstants.Statuses.Inactive;

			IQueryable<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken> deadTokens = db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>()
				.Where(t => t.CreationDate < threshold
					&& ((t.Status != inactive && t.Status != valid)
						|| (t.Authorization != null && t.Authorization.Status != valid)
						|| t.ExpirationDate < now));

			IQueryable<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization> deadAuthorizations = db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>()
				.Where(a => !a.Tokens.Any()
					&& ((a.CreationDate < threshold && (a.Status != valid || a.Type == OpenIddictConstants.AuthorizationTypes.AdHoc))
						|| a.CreationDate < emptyThreshold));

			// oldest first, so each batch reads the creation date index from its start instead of the whole table
			long tokens = await DeleteInBatches(deadTokens.OrderBy(t => t.CreationDate).ThenBy(t => t.Id).Select(t => t.Id!), ids => db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>().Where(t => ids.Contains(t.Id!)).ExecuteDeleteAsync());
			long authorizations = await DeleteInBatches(deadAuthorizations.OrderBy(a => a.Id).Select(a => a.Id!), ids => db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>().Where(a => ids.Contains(a.Id!)).ExecuteDeleteAsync());
			return (tokens, authorizations);
		}

		private static async Task<long> DeleteInBatches(IQueryable<string> ids, Func<List<string>, Task<int>> delete)
		{
			long total = 0;
			while (true)
			{
				// the callers order the ids, which also keeps EF's 10102 warning out of the log; the loop repeats until nothing is left
				List<string> batch = await ids.Take(BatchSize).ToListAsync();
				if (batch.Count == 0)
				{
					return total;
				}

				total += await delete(batch);
				if (batch.Count < BatchSize)
				{
					return total;
				}
			}
		}
	}

	public sealed record GameSessionRegistration(string AuthorizationID, string ClientID, string Game, DateTime RegisteredAt, uint? ExeCrc, uint? IniCrc, int AnticheatID);

	// The database holds them, so every copy and a restarted copy accept the realtime upgrade;
	// memory is this copy's cache, refreshed by the upgrade, so later hub and lobby checks need no database call
	public sealed class GameSessions(IDbContextFactory<AppDbContext>? dbFactory)
	{
		// shortcut: the running service's instance for the callers that are still static, deleted with the last of them
		public static GameSessions Shared { get; set; } = new(null);

		private static readonly ILogger s_log = AppLog.For(typeof(GameSessions));
		private readonly ConcurrentDictionary<(Int64, EUserSessionType), GameSessionRegistration> m_sessions = new();

		public async Task RegisterAsync(AppDbContext db, Int64 userID, EUserSessionType sessionType, GameSessionRegistration registration)
		{
			await Database.GameSessionStore.Save(db, userID, sessionType, registration);
			m_sessions[(userID, sessionType)] = registration;
		}

		public GameSessionRegistration? Get(Int64 userID, EUserSessionType sessionType)
		{
			return m_sessions.GetValueOrDefault((userID, sessionType));
		}

		public async Task<GameSessionRegistration?> LoadAsync(AppDbContext db, Int64 userID, EUserSessionType sessionType, CancellationToken cancellationToken = default)
		{
			GameSessionRegistration? registration = await Database.GameSessionStore.Load(db, userID, sessionType, cancellationToken);
			if (registration == null)
			{
				m_sessions.TryRemove((userID, sessionType), out _);
			}
			else
			{
				m_sessions[(userID, sessionType)] = registration;
			}
			return registration;
		}

		// Removals drop the cached entry first, so this copy refuses at once even when the database write fails
		public Task RemoveAsync(Int64 userID, EUserSessionType sessionType)
		{
			m_sessions.TryRemove((userID, sessionType), out _);
			return Store(db => Database.GameSessionStore.Delete(db, userID, sessionType), "user " + userID);
		}

		public Task RemoveSignInAsync(string authorizationID)
		{
			foreach (var entry in m_sessions.Where(e => e.Value.AuthorizationID == authorizationID))
			{
				m_sessions.TryRemove(entry);
			}
			return Store(db => Database.GameSessionStore.DeleteSignIn(db, authorizationID), "sign-in " + authorizationID);
		}

		public Task RemoveUserAsync(Int64 userID, bool bOnlyForAuthorizations, IReadOnlySet<string>? authorizationIDs = null)
		{
			foreach (var key in m_sessions.Keys.Where(k => k.Item1 == userID))
			{
				if (!bOnlyForAuthorizations || (authorizationIDs != null && m_sessions.TryGetValue(key, out GameSessionRegistration? r) && authorizationIDs.Contains(r.AuthorizationID)))
				{
					m_sessions.TryRemove(key, out _);
				}
			}
			IReadOnlyCollection<string>? only = bOnlyForAuthorizations ? (IReadOnlyCollection<string>?)authorizationIDs ?? Array.Empty<string>() : null;
			return Store(db => Database.GameSessionStore.DeleteUser(db, userID, only), "user " + userID);
		}

		// A failed delete is logged: the cache already refuses here, and the revoked sign-in fails the upgrade's sign-in check on every copy
		private async Task Store(Func<AppDbContext, Task> write, string what)
		{
			if (dbFactory == null)
			{
				return;
			}
			try
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				await write(db);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Removing the stored game session of {What} failed", what);
			}
		}
	}

	// scopes is null only outside the running service, which has no live sessions to end
	public sealed class SessionRevocation(IServiceScopeFactory? scopes, GameSessions gameSessions)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(SessionRevocation));

		public const string AuthRevokedCode = "auth.revoked";

		public static bool IsGameClient(string? clientID)
		{
			RegisteredClient? client = ClientRegistry.Find(clientID);
			return client != null && client.SessionType != EUserSessionType.None;
		}

		// notice reaches the realtime connections just before they close, a ban sends its own
		public async Task<int> RevokeUser(Int64 userID, bool bOnlyGameClients, string reason, PlayBan? ban = null, GenOnlineService.Contracts.ModerationNoticeEvent? notice = null)
		{
			var revoked = new HashSet<string>(StringComparer.Ordinal);

			// a ban is announced before the revocation, which would otherwise close the game connections with auth.revoked first
			if (ban != null)
			{
				await ModerationManager.DisconnectUser(userID, EModerationAction.Ban, ban.Reason, ban.ExpiresAt);
			}

			try
			{
				using IServiceScope scope = (scopes ?? throw new InvalidOperationException("Sign-ins are revoked by the running service only.")).CreateScope();
				var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
				var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
				var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

				var targets = new List<object>();
				await foreach (object authorization in authorizations.FindBySubjectAsync(userID.ToString(CultureInfo.InvariantCulture)))
				{
					if (!await authorizations.HasStatusAsync(authorization, OpenIddictConstants.Statuses.Valid))
					{
						continue;
					}

					if (bOnlyGameClients)
					{
						string? applicationID = await authorizations.GetApplicationIdAsync(authorization);
						object? application = applicationID == null ? null : await applications.FindByIdAsync(applicationID);
						if (!IsGameClient(application == null ? null : await applications.GetClientIdAsync(application)))
						{
							continue;
						}
					}

					targets.Add(authorization);
				}

				foreach (object authorization in targets)
				{
					string? id = await authorizations.GetIdAsync(authorization);
					await authorizations.TryRevokeAsync(authorization);
					if (id != null)
					{
						await tokens.RevokeByAuthorizationIdAsync(id);
						revoked.Add(id);
					}
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Revoking authorizations of user {UserId} failed", userID);
			}

			await gameSessions.RemoveUserAsync(userID, bOnlyGameClients, revoked);

			if (ban == null)
			{
				await CloseRealtime(userID, null, notice);
			}

			s_log.LogInformation("Revoked {Count} still valid authorization(s) of user {UserId}, dropped their game sessions and closed their realtime connections: {Reason}", revoked.Count, userID, reason);
			return revoked.Count;
		}

		public static Task CloseRealtime(Int64 userID, EUserSessionType? onlySessionType, GenOnlineService.Contracts.ModerationNoticeEvent? notice = null)
		{
			return Realtime.RealtimeControl.RequestClose(Realtime.CloseRequest.ForUser(userID, AuthRevokedCode, allowReconnect: false, notice, onlySessionType));
		}
	}

	public sealed class SessionTokenHandler : AuthenticationHandler<AuthenticationSchemeOptions>
	{
		public const string SchemeName = "session";
		public const string AuthenticationType = "session";
		public const string SessionTypeClaim = "session_type";
		public const string ClientIDClaim = "client_id";
		// set for a third-party client: its token signs the player in, and never carries the staff permissions of the account
		public const string ThirdPartyClaim = "go_third_party";
		public const string AuthorizationIDClaim = "oi_au_id";

		private const string BanItemKey = "go_play_ban";

		public static PlayBan? BanOf(HttpContext context) => context.Items.TryGetValue(BanItemKey, out object? value) ? value as PlayBan : null;
		private static readonly ILogger s_log = AppLog.For(typeof(SessionTokenHandler));

		private readonly AccessControl m_access;

		public SessionTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AccessControl access)
			: base(options, logger, encoder)
		{
			m_access = access;
		}

		protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
		{
			if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
			{
				return AuthenticateResult.NoResult();
			}

			AuthenticateResult validated = await Context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
			if (!validated.Succeeded || validated.Principal == null)
			{
				return AuthenticateResult.Fail("invalid token");
			}

			ClaimsPrincipal token = validated.Principal;
			if (!Int64.TryParse(token.GetClaim(OpenIddictConstants.Claims.Subject), out Int64 userID) || userID <= 0)
			{
				return AuthenticateResult.Fail("invalid subject");
			}

			if (m_access.IsInactive(userID))
			{
				s_log.LogInformation("Refused access token of inactive user {UserId}", userID);
				return AuthenticateResult.Fail("inactive user");
			}

			// a name reset ends what the access token still allows within one reconcile tick, CLI resets included
			if (m_access.MustChooseName(userID))
			{
				s_log.LogInformation("Refused access token of user {UserId}, who must choose a new name", userID);
				return AuthenticateResult.Fail("name required");
			}

			// a banned player may still read their sanctions and appeal them; every other route, the hub included, refuses the token
			PlayBan? ban = m_access.GetPlayBan(userID);
			if (ban != null && Context.GetEndpoint()?.Metadata.GetMetadata<AllowBannedSessionAttribute>() == null)
			{
				Context.Items[BanItemKey] = ban;
				return AuthenticateResult.Fail("banned");
			}

			string clientID = token.GetClaim(OpenIddictConstants.Claims.ClientId) ?? token.GetClaim(OpenIddictConstants.Claims.AuthorizedParty) ?? String.Empty;

			// a disabled or removed client's tokens stop at once, before their authorizations are revoked
			RegisteredClient? client = ClientRegistry.FindEnabled(clientID);
			if (client == null)
			{
				s_log.LogInformation("Refused access token of unregistered or disabled client {ClientId}", clientID);
				return AuthenticateResult.Fail("client disabled");
			}

			var claims = new List<Claim>
			{
				new Claim(ClaimTypes.NameIdentifier, userID.ToString(CultureInfo.InvariantCulture)),
				new Claim(JwtRegisteredClaimNames.Name, token.GetClaim(OpenIddictConstants.Claims.Name) ?? String.Empty),
				new Claim(JwtRegisteredClaimNames.Address, IPHelpers.NormalizeIP(Context.Connection.RemoteIpAddress?.ToString())),
				new Claim(ClientIDClaim, clientID),
				new Claim(AuthorizationIDClaim, token.GetClaim(OpenIddictConstants.Claims.Private.AuthorizationId) ?? String.Empty)
			};

			if (!client.FirstParty)
			{
				claims.Add(new Claim(ThirdPartyClaim, "1"));
			}

			// game roles come from the registered client's kind and the game scope, never from the token itself
			EUserSessionType sessionType = client.SessionType;
			if (token.HasScope(AccountsSettings.GameScope) && sessionType != EUserSessionType.None)
			{
				claims.Add(new Claim(SessionTypeClaim, ((int)sessionType).ToString(CultureInfo.InvariantCulture)));
				claims.Add(new Claim(ClaimTypes.Role, "Player"));
				claims.Add(new Claim(ClaimTypes.Role, sessionType.ToString()));
			}

			var identity = new ClaimsIdentity(claims, AuthenticationType, JwtRegisteredClaimNames.Name, ClaimTypes.Role);
			return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
		}

		protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
		{
			if (Context.Items.TryGetValue(BanItemKey, out object? value) && value is PlayBan ban && !Response.HasStarted)
			{
				Response.StatusCode = StatusCodes.Status403Forbidden;

				// a permanent ban has no expires_at
				var parameters = new Dictionary<string, string> { ["reason"] = ban.Reason };
				if (ban.ExpiresAt != null)
				{
					parameters["expires_at"] = ban.ExpiresAt.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
				}

				await Response.WriteAsJsonAsync(new { error = "moderation.banned", @params = parameters });

				return;
			}

			await UniformAuthResponses.WriteUnauthorized(Context);
		}
	}
}
