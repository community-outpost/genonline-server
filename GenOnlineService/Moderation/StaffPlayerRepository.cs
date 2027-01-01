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

using Database;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Linq.Expressions;
using static Database.StaffPlayerLists;

namespace GenOnlineService
{
	// The account lists of the staff pages: the filtered list, the lookup of the top bar and the facts both show
	public sealed class StaffPlayerRepository(StaffRoleMap roleMap)
	{
		public async Task<StaffPlayerList> ListAsync(AppDbContext db, StaffPlayerQuery query, DateTime utcNow, int skip, int take, int totalCap = TotalCap, CancellationToken cancellationToken = default)
		{
			IQueryable<User> users = db.Users.AsNoTracking();
			long termID = 0;
			if (query.Term != null)
			{
				(users, termID) = Matching(users, query.Term);
			}
			if (query.OnlyIDs != null)
			{
				long[] ids = query.OnlyIDs.ToArray();
				users = users.Where(u => ids.Contains(u.ID));
			}
			if (query.Banned)
			{
				users = users.Where(HasActive(db, SanctionTypes.Ban, utcNow));
			}
			if (query.Muted)
			{
				users = users.Where(HasActive(db, SanctionTypes.Mute, utcNow));
			}
			if (query.Staff)
			{
				string[] staffRoles = roleMap.All.Where(roleMap.NeedsTwoFactor).ToArray();
				users = users.Where(u => db.UserRoles.Any(r => r.UserID == u.ID && staffRoles.Contains(r.Role)));
			}
			if (query.Flagged)
			{
				// the unreviewed anti-cheat rows are few and read on their reviewed_at index, two of the tables have no user index
				long[] reviewable = query.AntiCheat ? (await UnreviewedPlayers(db, null, cancellationToken)).ToArray() : [];
				users = users.Where(u => db.PlayerReports.Any(r => r.ReportedUserID == u.ID && r.Status == PlayerReportStatuses.Open) || reviewable.Contains(u.ID));
			}
			if (query.SignedInSince is DateTime since)
			{
				DateTime from = DateTime.SpecifyKind(since, DateTimeKind.Utc);
				users = users.Where(u => u.LastSignInAt != null && u.LastSignInAt >= from);
			}

			int counted = await users.Take(totalCap + 1).CountAsync(cancellationToken);
			string? order = query.OrderBy ?? (query.Term == null ? StaffPlayerOrders.LastSignInAt : null);
			List<StaffPlayerRow> page = order == StaffPlayerOrders.LastSignInAt
				? await BySignInAsync(users, query.Descending ?? true, skip, take + 1, cancellationToken)
				: await Rows(Ordered(db, users, query, termID).Skip(skip).Take(take + 1), cancellationToken);
			bool hasNext = page.Count > take;
			if (hasNext)
			{
				page.RemoveAt(page.Count - 1);
			}
			return new StaffPlayerList(counted > totalCap ? null : counted, hasNext, page, await FactsOf(db, page.Select(p => p.ID).ToArray(), query.AntiCheat, utcNow, cancellationToken));
		}

		// The top bar's lookup, run on every pause in typing: an account id on the primary key, and names by prefix on
		// ux_users_username_normalized_name_tag (Name#tag narrows the prefix to the tag). When the prefix leaves room and the
		// name part has MinPartialLength characters, names that hold the term further in fill it, in name order. The player
		// list's search matches the same names. That second part cannot seek: a term in the middle of a name has no place in
		// the index, so the database reads names until take + 1 of them match, and every name when fewer do. Accepted, as
		// the box waits for a pause in typing, the next keystroke cancels the request and the query with it, and the route
		// gives each caller a limited number of lookups a minute.
		public async Task<StaffPlayerLookup> LookupAsync(AppDbContext db, string term, bool antiCheat, DateTime utcNow, int take, CancellationToken cancellationToken = default)
		{
			IQueryable<User> users = db.Users.AsNoTracking();
			long id = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) && parsed > 0 ? parsed : 0;
			StaffPlayerRow? byID = null;
			if (id > 0)
			{
				List<StaffPlayerRow> found = await Rows(users.Where(u => u.ID == id), cancellationToken);
				byID = found.Count > 0 ? found[0] : null;
			}

			IQueryable<User>? named = null;
			string name;
			System.Text.RegularExpressions.Match tagged = s_tagged.Match(term);
			if (tagged.Success)
			{
				name = NameNormalizer.Normalize(tagged.Groups["name"].Value.Trim());
				int tag = Int32.Parse(tagged.Groups["tag"].Value, CultureInfo.InvariantCulture);
				named = users.Where(u => u.NameTag == tag);
			}
			else
			{
				name = NameNormalizer.Normalize(term.TrimEnd('#').Trim());
				if (name.Length >= MinSearchLength)
				{
					named = users;
				}
			}

			List<StaffPlayerRow> rows = named == null ? new List<StaffPlayerRow>()
				: await Rows(named.Where(u => u.UsernameNormalized.StartsWith(name) && u.ID != id).OrderBy(u => u.UsernameNormalized).ThenBy(u => u.NameTag).Take(take + 1), cancellationToken);
			if (named != null && rows.Count <= take && name.Length >= MinPartialLength)
			{
				// the prefix rows are all there are, so leaving them out by id is exact
				long[] shown = rows.Select(r => r.ID).Append(id).ToArray();
				rows.AddRange(await Rows(named.Where(u => u.UsernameNormalized.Contains(name) && !shown.Contains(u.ID))
					.OrderBy(u => u.UsernameNormalized).ThenBy(u => u.NameTag).Take(take + 1 - rows.Count), cancellationToken));
			}
			bool more = rows.Count > take;
			if (more)
			{
				rows.RemoveAt(rows.Count - 1);
			}

			long[] ids = byID is StaffPlayerRow one ? rows.Select(r => r.ID).Append(one.ID).ToArray() : rows.Select(r => r.ID).ToArray();
			HashSet<long> watched = ids.Length == 0 ? new HashSet<long>()
				: (await db.PlayerWatches.AsNoTracking().Where(w => ids.Contains(w.UserID)).Select(w => w.UserID).ToListAsync(cancellationToken)).ToHashSet();
			return new StaffPlayerLookup(byID, rows, more, await FactsOf(db, ids, antiCheat, utcNow, cancellationToken), watched);
		}

		private Task<List<StaffPlayerRow>> Rows(IQueryable<User> users, CancellationToken cancellationToken) =>
			users.Select(u => new StaffPlayerRow(u.ID, u.Username, u.NameTag, u.State, u.CreatedAt, u.LastSignInAt)).ToListAsync(cancellationToken);

		// Last seen in two parts, so ix_users_last_sign_in_at (last_sign_in_at DESC, id DESC) serves each page:
		// the accounts that signed in by time and id, then those that never did by id, last both ways. One ORDER BY with the
		// nulls last would need NULLS LAST, which this plain index does not serve.
		private async Task<List<StaffPlayerRow>> BySignInAsync(IQueryable<User> users, bool descending, int skip, int take, CancellationToken cancellationToken)
		{
			IQueryable<User> signedIn = users.Where(u => u.LastSignInAt != null);
			IQueryable<User> bySignIn = descending
				? signedIn.OrderByDescending(u => u.LastSignInAt).ThenByDescending(u => u.ID)
				: signedIn.OrderBy(u => u.LastSignInAt).ThenBy(u => u.ID);
			List<StaffPlayerRow> page = await Rows(bySignIn.Skip(skip).Take(take), cancellationToken);
			if (page.Count < take)
			{
				// the signed-in part ends on this page, so its length is known without counting it, unless the page starts past it
				int signedInCount = page.Count > 0 || skip == 0 ? skip + page.Count : await signedIn.CountAsync(cancellationToken);
				IQueryable<User> never = users.Where(u => u.LastSignInAt == null);
				never = descending ? never.OrderByDescending(u => u.ID) : never.OrderBy(u => u.ID);
				page.AddRange(await Rows(never.Skip(Math.Max(0, skip - signedInCount)).Take(take - page.Count), cancellationToken));
			}
			return page;
		}

		// The term anywhere in the name ignoring case or the exact player id, as the staff search always matched; Name#tag
		// narrows the name part to that tag
		private static (IQueryable<User> Users, long ID) Matching(IQueryable<User> users, string term)
		{
			System.Text.RegularExpressions.Match tagged = s_tagged.Match(term);
			if (tagged.Success)
			{
				string name = NameNormalizer.Normalize(tagged.Groups["name"].Value.Trim());
				int tag = Int32.Parse(tagged.Groups["tag"].Value, CultureInfo.InvariantCulture);
				return (users.Where(u => u.UsernameNormalized.Contains(name) && u.NameTag == tag), 0);
			}

			string normalized = NameNormalizer.Normalize(term);
			long id = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) ? parsed : 0;
			return (users.Where(u => u.UsernameNormalized.Contains(normalized) || u.ID == id), id);
		}

		private static Expression<Func<User, bool>> HasActive(AppDbContext db, string type, DateTime utcNow)
		{
			return u => db.Sanctions.Any(s => s.UserID == u.ID && s.Type == type && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > utcNow));
		}

		// Ties go by the account id in the same direction, so a page boundary never repeats or skips an account
		private IQueryable<User> Ordered(AppDbContext db, IQueryable<User> users, StaffPlayerQuery query, long termID)
		{
			string? order = query.OrderBy;
			if (order == null && query.Term != null)
			{
				return users.OrderByDescending(u => u.ID == termID).ThenBy(u => u.UsernameNormalized).ThenBy(u => u.ID);
			}

			order ??= StaffPlayerOrders.LastSignInAt;
			bool descending = query.Descending ?? StaffPlayerOrders.DescendingByDefault(order);
			switch (order)
			{
				// (name, tag) is unique, so ux_users_username_normalized_name_tag orders the whole list
				case StaffPlayerOrders.Name:
					return descending
						? users.OrderByDescending(u => u.UsernameNormalized).ThenByDescending(u => u.NameTag)
						: users.OrderBy(u => u.UsernameNormalized).ThenBy(u => u.NameTag);
				case StaffPlayerOrders.CreatedAt:
					return descending
						? users.OrderByDescending(u => u.CreatedAt).ThenByDescending(u => u.ID)
						: users.OrderBy(u => u.CreatedAt).ThenBy(u => u.ID);
				case StaffPlayerOrders.Matches:
					return descending
						? users.OrderByDescending(u => db.MatchPlayers.Count(p => p.UserId == u.ID)).ThenByDescending(u => u.ID)
						: users.OrderBy(u => db.MatchPlayers.Count(p => p.UserId == u.ID)).ThenBy(u => u.ID);
				default:
					throw new ArgumentOutOfRangeException(nameof(query), order, "Last seen pages through BySignInAsync");
			}
		}

		private IQueryable<long>[] UnreviewedSources(AppDbContext db) =>
		[
			db.AnticheatModuleReports.AsNoTracking().Where(r => r.ReviewedAt == null).Select(r => r.UserId),
			db.AnticheatProbeReports.AsNoTracking().Where(r => r.ReviewedAt == null).Select(r => r.UserId),
			db.AutomatedRuleMatches.AsNoTracking().Where(m => m.ReviewState == GenOnlineService.Rules.RuleReviewStates.Pending).Select(m => m.UserID),
			db.AnticheatEacFindings.AsNoTracking().Where(r => r.ReviewedAt == null).Select(r => r.UserId)
		];

		private async Task<HashSet<long>> UnreviewedPlayers(AppDbContext db, long[]? ids, CancellationToken cancellationToken)
		{
			var found = new HashSet<long>();
			foreach (IQueryable<long> source in UnreviewedSources(db))
			{
				found.UnionWith(await (ids == null ? source : source.Where(id => ids.Contains(id))).Distinct().ToListAsync(cancellationToken));
			}
			return found;
		}

		// The rows that flag one account in the list, open reports and for an anti-cheat reviewer the unreviewed rows too
		public async Task<int> WaitingSignalsAsync(AppDbContext db, long userID, bool antiCheat, CancellationToken cancellationToken = default)
		{
			int waiting = await db.PlayerReports.AsNoTracking().CountAsync(r => r.ReportedUserID == userID && r.Status == PlayerReportStatuses.Open, cancellationToken);
			if (antiCheat)
			{
				foreach (IQueryable<long> source in UnreviewedSources(db))
				{
					waiting += await source.CountAsync(id => id == userID, cancellationToken);
				}
			}
			return waiting;
		}

		// The player page reads its facts here so it always agrees with the list
		public async Task<StaffPlayerFacts> FactsOfAsync(AppDbContext db, long userID, bool antiCheat, DateTime utcNow, CancellationToken cancellationToken = default) =>
			(await FactsOf(db, [userID], antiCheat, utcNow, cancellationToken))[userID];

		// One query per kind of fact for the page's accounts, each on an index that starts with the user id
		private async Task<Dictionary<long, StaffPlayerFacts>> FactsOf(AppDbContext db, long[] ids, bool antiCheat, DateTime utcNow, CancellationToken cancellationToken)
		{
			if (ids.Length == 0)
			{
				return new Dictionary<long, StaffPlayerFacts>();
			}

			var roles = await db.UserRoles.AsNoTracking().Where(r => ids.Contains(r.UserID)).Select(r => new { r.UserID, r.Role }).ToListAsync(cancellationToken);
			var sanctions = await db.Sanctions.AsNoTracking()
				.Where(s => ids.Contains(s.UserID) && (s.Type == SanctionTypes.Ban || s.Type == SanctionTypes.Mute) && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > utcNow))
				.Select(s => new { s.UserID, s.Type })
				.ToListAsync(cancellationToken);

			var flagged = (await db.PlayerReports.AsNoTracking().Where(r => ids.Contains(r.ReportedUserID) && r.Status == PlayerReportStatuses.Open).Select(r => r.ReportedUserID).Distinct().ToListAsync(cancellationToken)).ToHashSet();
			if (antiCheat)
			{
				flagged.UnionWith(await UnreviewedPlayers(db, ids, cancellationToken));
			}

			Dictionary<long, int> matches = await db.MatchPlayers.AsNoTracking()
				.Where(p => p.UserId != null && ids.Contains(p.UserId.Value))
				.GroupBy(p => p.UserId!.Value)
				.Select(g => new { UserID = g.Key, Count = g.Count() })
				.ToDictionaryAsync(g => g.UserID, g => g.Count, cancellationToken);

			Dictionary<long, int> ratings = await db.PlayerRatings.AsNoTracking()
				.Where(r => ids.Contains(r.UserID) && r.Game == ClientGames.ZeroHour && r.Kind == RatingKinds.AllTime && r.MatchesPlayed > 0)
				.ToDictionaryAsync(r => r.UserID, r => r.Rating, cancellationToken);

			return ids.ToDictionary(id => id, id => new StaffPlayerFacts(
				Banned: sanctions.Any(s => s.UserID == id && s.Type == SanctionTypes.Ban),
				Muted: sanctions.Any(s => s.UserID == id && s.Type == SanctionTypes.Mute),
				Flagged: flagged.Contains(id),
				Matches: matches.GetValueOrDefault(id),
				Rating: ratings.TryGetValue(id, out int rating) ? rating : null,
				// known roles only, so an unknown role never shows a badge (staffRoles.RolesOf)
				Roles: roles.Where(r => r.UserID == id && roleMap.IsKnown(r.Role)).Select(r => r.Role).Distinct().Order(StringComparer.Ordinal).ToList()));
		}
	}
}
