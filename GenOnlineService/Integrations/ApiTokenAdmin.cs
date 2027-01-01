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
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GenOnlineService.Rest
{
	public sealed class ApiTokenAdminException : Exception
	{
		public ApiTokenAdminException(string message, Failure failure) : base(message)
		{
			Failure = failure;
		}

		public Failure Failure { get; }
	}

	// The label goes to created_by, granted_by, revoked_by and the audit actor
	public sealed record ApiTokenActor(string Kind, Int64? UserID, string Label, string Source)
	{
		public static ApiTokenActor Cli() => new ApiTokenActor(AuditActorKinds.Cli, null, "cli:" + Environment.UserName, ModerationSources.Cli);

		public static ApiTokenActor User(Int64 userID) => new ApiTokenActor(AuditActorKinds.User, userID, "user:" + userID, ModerationSources.Api);

		// a linked player acting for an integration on the profile pages, with its own source so staff's changes are never read as theirs
		public static ApiTokenActor IntegrationMember(Int64 userID) => new ApiTokenActor(AuditActorKinds.User, userID, "user:" + userID, ModerationSources.IntegrationSelfService);
	}

	public sealed record ApiTokenOwner(string Kind, Int64 ID, string Label)
	{
		public static ApiTokenOwner User(Int64 userID) => new ApiTokenOwner(ApiTokenOwnerKinds.User, userID, "user:" + userID);

		public static ApiTokenOwner Service(ServiceAccount account) => new ApiTokenOwner(ApiTokenOwnerKinds.ServiceAccount, account.ID, "service:" + account.Name);
	}

	public enum ApiTokenCallers { None, Token, GameSession, WebSession }

	// Shared by the CLI and /api/v1; only the CLI is a caller with bFromHost
	public static class ApiTokenAdmin
	{
		public const int MaximumOverlapMinutes = 1440;

		private static readonly Regex s_serviceAccountName = new("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

		private static ApiTokenAdminException Invalid(string field, string message) => new ApiTokenAdminException(message, Result.Invalid(field));

		private static ApiTokenAdminException Forbidden(string permission, string message) => new ApiTokenAdminException(message, Result.Forbidden(permission));

		// A gopat- token never manages tokens, and neither does a session of a game, launcher or chat client
		public static ApiTokenCallers CallerOf(ClaimsPrincipal user, ClientRegistry clients) => CallerOf(user, clientID => clients.FindEnabled(clientID)?.Kind);

		// clientKind maps the session's client_id to the registered client kind; only a first-party app client or the staff pages' sign-in
		// cookie (accepted only by [AllowSignInCookie] routes) counts as a web session. A third-party app counts as a game session: it
		// manages no tokens
		public static ApiTokenCallers CallerOf(ClaimsPrincipal user, Func<string?, string?> clientKind)
		{
			if (user.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == TokenPrincipal.AuthenticationType))
			{
				return ApiTokenCallers.Token;
			}

			if (ApiAuthentication.IsSignInCookie(user))
			{
				return RealtimeClaims.UserID(user) > 0 ? ApiTokenCallers.WebSession : ApiTokenCallers.None;
			}

			ClaimsIdentity? session = user.Identities.FirstOrDefault(i => i.IsAuthenticated && i.AuthenticationType == SessionTokenHandler.AuthenticationType);
			if (session == null || !Int64.TryParse(session.FindFirst(ClaimTypes.NameIdentifier)?.Value, out Int64 userID) || userID <= 0)
			{
				return ApiTokenCallers.None;
			}

			bool bApp = !session.HasClaim(c => c.Type == SessionTokenHandler.SessionTypeClaim)
				&& !session.HasClaim(c => c.Type == SessionTokenHandler.ThirdPartyClaim)
				&& clientKind(session.FindFirst(SessionTokenHandler.ClientIDClaim)?.Value) == ClientKinds.App;
			return bApp ? ApiTokenCallers.WebSession : ApiTokenCallers.GameSession;
		}

		public static string RequirePermission(string permission, string field)
		{
			if (!Permissions.IsKnown(permission))
			{
				throw Invalid(field, $"Unknown permission: {permission}. Known: {String.Join(", ", Permissions.All.OrderBy(p => p, StringComparer.Ordinal))}");
			}

			return permission;
		}

		public static void CheckServiceAccountName(string name)
		{
			if (!s_serviceAccountName.IsMatch(name))
			{
				throw Invalid("name", "A service account name is 1 to 64 characters of a-z, 0-9, '-' and '_', starting with a letter or digit.");
			}
		}

		public static void CheckDescription(string description)
		{
			if (description.Length > 256)
			{
				throw Invalid("description", "The description must be 256 characters or fewer.");
			}
		}

		public static void CheckTokenName(string name)
		{
			if (name.Length == 0 || name.Length > ApiToken.NameMaxLength)
			{
				throw Invalid("name", $"--name is required, at most {ApiToken.NameMaxLength} characters.");
			}
		}

		public static void CheckScopes(string ownerKind, IReadOnlyList<string> scopes, IReadOnlySet<string> held, string ownerLabel, bool bFromHost)
		{
			if (scopes.Count == 0)
			{
				throw Invalid("scopes", "--scopes needs at least one permission.");
			}

			foreach (string scope in scopes)
			{
				RequirePermission(scope, "scopes");
			}

			string? staffOnly = scopes.FirstOrDefault(Permissions.IsPortalOnly);
			if (staffOnly != null)
			{
				throw Forbidden(staffOnly, $"{staffOnly} works through the staff pages only, so no token carries it.");
			}

			if (ownerKind == ApiTokenOwnerKinds.User)
			{
				string? machine = scopes.FirstOrDefault(Permissions.IsMachine);
				if (machine != null)
				{
					throw Forbidden(machine, $"{machine} is a machine permission and only service accounts hold it.");
				}
			}

			string? privileged = bFromHost ? null : scopes.FirstOrDefault(Permissions.IsPrivileged);
			if (privileged != null)
			{
				throw Forbidden(privileged, $"{privileged} is privileged; tokens carrying it are minted through the CLI on the host.");
			}

			string? missing = scopes.FirstOrDefault(s => !held.Contains(s));
			if (missing != null)
			{
				throw Forbidden(missing, $"{ownerLabel} does not hold {missing}; a token never grants more than its owner holds.");
			}
		}

		// Over HTTP a privileged permission is never granted, and a human one only by a caller who holds it
		public static void CheckHttpGrant(string permission, IReadOnlyCollection<string> callerPermissions)
		{
			RequirePermission(permission, "grants");

			if (Permissions.IsPrivileged(permission))
			{
				throw Forbidden(permission, $"{permission} is privileged and is granted through the CLI on the host.");
			}

			RefuseStaffOnly(permission);

			if (!Permissions.IsMachine(permission) && !callerPermissions.Contains(permission))
			{
				throw Forbidden(permission, $"Granting {permission} needs the caller to hold it.");
			}
		}

		// What an integration's tokens may do is an admin's call: an integration's token acts with its permissions, and its people mint tokens.
		// The owner ranks above admin, so the owner may too; the CLI on the host is not bound by this
		public static bool MayManageGrants(StaffRoleMap staffRoles, Int64 userID) => staffRoles.Rank(userID) >= StaffRoles.AdminRank;

		public static void RequireGrantManager(StaffRoleMap staffRoles, Int64 userID)
		{
			if (!MayManageGrants(staffRoles, userID))
			{
				throw new ApiTokenAdminException("Only an admin changes the permissions of a service account.", Result.Fail(ErrorCodes.Forbidden, new { Role = StaffRoles.Admin }));
			}
		}

		// Every permission a service account may hold, each with whether this caller may grant it: never unless bMayManage
		// (MayManageGrants), then as CheckHttpGrant decides
		public static List<ServiceAccountPermissionInfo> PermissionCatalog(IReadOnlyCollection<string> callerPermissions, bool bMayManage)
		{
			return Permissions.All.Where(p => !Permissions.IsPortalOnly(p)).OrderBy(p => p, StringComparer.Ordinal).Select(p => new ServiceAccountPermissionInfo
			{
				Name = p,
				Kind = Permissions.IsMachine(p) ? ServiceAccountPermissionKinds.Machine : ServiceAccountPermissionKinds.Role,
				Privileged = Permissions.IsPrivileged(p),
				Grantable = bMayManage && !Permissions.IsPrivileged(p) && (Permissions.IsMachine(p) || callerPermissions.Contains(p))
			}).ToList();
		}

		public static void CheckAllowedIPs(string? allowedIPs)
		{
			try
			{
				ApiTokenFormat.ParseAllowedIPs(allowedIPs);
			}
			catch (FormatException ex)
			{
				throw Invalid("allowed_ips", ex.Message);
			}
		}

		public static void CheckLifetime(ApiTokenSettings settings, IReadOnlyCollection<string> scopes, string? allowedIPs, DateTime expiresAt, DateTime now)
		{
			if (expiresAt <= now)
			{
				throw Invalid("expires_at", "The expiry date must be in the future.");
			}

			bool bPrivileged = scopes.Any(Permissions.IsPrivileged);
			int maxDays = bPrivileged ? settings.PrivilegedMaxLifetimeDays : settings.MaxLifetimeDays;
			if (expiresAt > now.AddDays(maxDays))
			{
				throw Invalid("expires_at", $"{(bPrivileged ? "A token with a privileged scope" : "A token")} may live at most {maxDays} days.");
			}

			if (bPrivileged && ApiTokenFormat.ParseAllowedIPs(allowedIPs).Count == 0)
			{
				throw Invalid("allowed_ips", "A token with a privileged scope needs --allowed-ips.");
			}
		}

		public static void CheckActiveCount(int activeCount, ApiTokenSettings settings, string ownerLabel)
		{
			if (activeCount >= settings.MaxActivePerOwner)
			{
				throw new ApiTokenAdminException($"{ownerLabel} already has {settings.MaxActivePerOwner} active tokens.", Result.Fail(RestCodes.TokenLimitReached, new { Max = settings.MaxActivePerOwner }));
			}
		}

		public static int CheckOverlap(string? text)
		{
			int overlap = 0;
			if (text != null && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out overlap) || overlap > MaximumOverlapMinutes))
			{
				throw Invalid("overlap_minutes", $"--overlap-minutes is 0 to {MaximumOverlapMinutes}.");
			}

			return overlap;
		}

		// A date is midnight UTC, a timestamp without an offset is UTC
		public static DateTime ParseExpiresAt(string? text)
		{
			if (String.IsNullOrWhiteSpace(text)
				|| !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime value))
			{
				throw Invalid("expires_at", "expires_at must be an ISO 8601 date or UTC timestamp.");
			}

			return DateTime.SpecifyKind(value, DateTimeKind.Utc);
		}

		public static AuditLogEntry Audit(ApiTokenActor actor, string action, string targetKind, Int64 targetID, object details, string? reason = null)
		{
			return new AuditLogEntry
			{
				CreatedAt = DateTime.UtcNow,
				ActorKind = actor.Kind,
				ActorID = actor.UserID,
				Actor = actor.Label.Length > 64 ? actor.Label.Substring(0, 64) : actor.Label,
				Action = action,
				TargetKind = targetKind,
				TargetID = targetID,
				Reason = String.IsNullOrEmpty(reason) ? null : reason,
				Source = actor.Source,
				Details = JsonSerializer.Serialize(details)
			};
		}

		public static IQueryable<ApiToken> OwnedBy(IQueryable<ApiToken> tokens, ApiTokenOwner owner)
		{
			return owner.Kind == ApiTokenOwnerKinds.ServiceAccount ? tokens.Where(t => t.OwnerServiceID == owner.ID) : tokens.Where(t => t.OwnerUserID == owner.ID);
		}

		// A staff-only permission never goes to a service account, over HTTP or on the host
		internal static void RefuseStaffOnly(string permission)
		{
			if (Permissions.IsPortalOnly(permission))
			{
				throw Forbidden(permission, $"{permission} is for staff on the staff pages and is never granted to a service account.");
			}
		}
	}
}
