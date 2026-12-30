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

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace GenOnlineService
{
	// The API tokens that may work and what their owners hold, held in memory so a request needs no query
	public sealed class ApiTokenCache(StaffRoleMap staffRoles, Rest.TokenRepository tokenRows, Rest.IntegrationRepository integrations)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(ApiTokenCache));

		public sealed class Entry
		{
			public Int64 ID { get; init; }
			public string Name { get; init; } = String.Empty;
			public string Last4 { get; init; } = String.Empty;
			public string OwnerKind { get; init; } = String.Empty;
			public Int64 OwnerID { get; init; }
			public string OwnerLabel { get; init; } = String.Empty;
			public IReadOnlyList<string> Scopes { get; init; } = Array.Empty<string>();
			public IReadOnlyList<IPNetwork> AllowedIPs { get; init; } = Array.Empty<IPNetwork>();
			public DateTime ExpiresAt { get; init; }
			public DateTime? RevokedAt { get; init; }
		}

		private sealed class Snapshot
		{
			public Dictionary<string, Entry> ByHash = new(StringComparer.Ordinal);
			public Dictionary<Int64, HashSet<string>> ServiceGrants = new();
			public HashSet<Int64> ActiveServiceAccounts = new();
			public HashSet<Int64> ActiveUserOwners = new();
		}

		private volatile Snapshot m_snapshot = new();
		private readonly ConcurrentDictionary<Int64, (DateTime At, string IP)> m_lastUsed = new();
		private DateTime m_lastAllowListCheck = DateTime.MinValue;

		public IEnumerable<Entry> ActiveTokens => m_snapshot.ByHash.Values;

		public async Task Reload(AppDbContext db)
		{
			DateTime now = DateTime.UtcNow;

			List<ApiToken> tokens = await tokenRows.Live(db, now);
			List<ServiceAccount> accounts = await integrations.All(db);
			List<ServiceAccountPermission> grants = await integrations.AllPermissions(db);
			List<Int64> userOwnerIDs = tokens.Where(t => t.OwnerUserID != null).Select(t => t.OwnerUserID!.Value).Distinct().ToList();
			HashSet<Int64> activeUsers = await tokenRows.ActiveOwnersAmong(db, userOwnerIDs, now);

			Dictionary<Int64, string> accountNames = accounts.ToDictionary(a => a.ID, a => a.Name);

			var next = new Snapshot
			{
				ActiveServiceAccounts = accounts.Where(a => a.DisabledAt == null).Select(a => a.ID).ToHashSet(),
				ActiveUserOwners = activeUsers
			};

			foreach (IGrouping<Int64, ServiceAccountPermission> group in grants.GroupBy(g => g.ServiceAccountID))
			{
				next.ServiceGrants[group.Key] = group.Select(g => g.Permission).ToHashSet(StringComparer.Ordinal);
			}

			foreach (ApiToken token in tokens)
			{
				List<IPNetwork> allowed;
				try
				{
					allowed = ApiTokenFormat.ParseAllowedIPs(token.AllowedIPs);
				}
				catch (FormatException ex)
				{
					// an unreadable allow-list disables the token instead of opening it
					s_log.LogError("API token {TokenID} has an unreadable allowed_ips value and is ignored: {Error}", token.ID, ex.Message);
					continue;
				}

				bool bService = token.OwnerServiceID != null;
				Int64 ownerID = bService ? token.OwnerServiceID!.Value : token.OwnerUserID!.Value;

				next.ByHash[Convert.ToHexString(token.TokenHash)] = new Entry
				{
					ID = token.ID,
					Name = token.Name,
					Last4 = token.TokenLast4,
					OwnerKind = bService ? ApiTokenOwnerKinds.ServiceAccount : ApiTokenOwnerKinds.User,
					OwnerID = ownerID,
					OwnerLabel = bService ? "service:" + accountNames.GetValueOrDefault(ownerID, ownerID.ToString(CultureInfo.InvariantCulture)) : "user:" + ownerID,
					Scopes = ApiTokenFormat.ParseScopes(token.Scopes),
					AllowedIPs = allowed,
					ExpiresAt = token.ExpiresAt,
					RevokedAt = token.RevokedAt
				};
			}

			m_snapshot = next;
			AppMetrics.RecordActiveApiTokens(next.ByHash.Values);
		}

		public Entry? Find(string token)
		{
			return m_snapshot.ByHash.GetValueOrDefault(Convert.ToHexString(ApiTokenFormat.Hash(token)));
		}

		public bool IsOwnerActive(Entry entry)
		{
			Snapshot snapshot = m_snapshot;
			return entry.OwnerKind == ApiTokenOwnerKinds.ServiceAccount
				? snapshot.ActiveServiceAccounts.Contains(entry.OwnerID)
				: snapshot.ActiveUserOwners.Contains(entry.OwnerID);
		}

		// Effective permissions are the token scopes the owner still holds right now
		public List<string> EffectivePermissions(Entry entry)
		{
			Snapshot snapshot = m_snapshot;
			var result = new List<string>();

			foreach (string scope in entry.Scopes)
			{
				bool bHeld = entry.OwnerKind == ApiTokenOwnerKinds.ServiceAccount
					? snapshot.ServiceGrants.TryGetValue(entry.OwnerID, out HashSet<string>? grants) && grants.Contains(scope)
					: !Permissions.IsMachine(scope) && staffRoles.HasPermission(entry.OwnerID, scope);

				if (bHeld)
				{
					result.Add(scope);
				}
			}

			return result;
		}

		public void RecordUse(Int64 tokenID, string ip)
		{
			m_lastUsed[tokenID] = (DateTime.UtcNow, ip);
		}

		public async Task FlushLastUsed(AppDbContext db)
		{
			foreach (Int64 tokenID in m_lastUsed.Keys.ToList())
			{
				if (!m_lastUsed.TryRemove(tokenID, out (DateTime At, string IP) used))
				{
					continue;
				}

				string ip = used.IP.Length > 45 ? used.IP.Substring(0, 45) : used.IP;
				await tokenRows.SetLastUsed(db, tokenID, used.At, ip);
			}
		}

		private DateTime m_lastHousekeeping = DateTime.MinValue;

		public async Task Housekeeping(AppDbContext db, ApiTokenSettings settings)
		{
			DateTime now = DateTime.UtcNow;
			if (now - m_lastHousekeeping < TimeSpan.FromDays(1))
			{
				return;
			}

			m_lastHousekeeping = now;
			DateTime cutoff = now.AddDays(-settings.RetentionDays);
			int deleted = await tokenRows.DeleteEndedBefore(db, cutoff);
			if (deleted > 0)
			{
				s_log.LogInformation("Deleted {Count} API token rows past the {Days} day retention", deleted, settings.RetentionDays);
			}

			foreach (Entry token in ActiveTokens.Where(t => t.ExpiresAt < now.AddDays(settings.ExpiryWarningDays)).OrderBy(t => t.ExpiresAt))
			{
				s_log.LogWarning("API token {TokenID} {Name} of {Owner} expires {ExpiresAt:u}", token.ID, token.Name, token.OwnerLabel, token.ExpiresAt);
			}
		}

		// Behind an unconfigured proxy every caller looks like the proxy, so an allow-list would match the proxy
		public void CheckAllowListBehindProxy(HttpContext context, bool bTrustedProxiesConfigured)
		{
			if (bTrustedProxiesConfigured || !context.Request.Headers.ContainsKey("X-Forwarded-For"))
			{
				return;
			}

			DateTime now = DateTime.UtcNow;
			if (now - m_lastAllowListCheck < TimeSpan.FromHours(1) || !ActiveTokens.Any(t => t.AllowedIPs.Count > 0))
			{
				return;
			}

			m_lastAllowListCheck = now;
			s_log.LogError("API tokens with allowed_ips are active, TrustedProxies is empty and requests carry X-Forwarded-For: every caller appears as the proxy address");
		}
	}
}
