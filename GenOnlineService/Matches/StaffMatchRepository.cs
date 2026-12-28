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
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace GenOnlineService
{
	// The match search of the staff pages and the match a staff lookup finds by its id
	public sealed class StaffMatchRepository(DisplayNameRepository nameRows)
	{
		// Counting stops here, as GitLab stops counting a long list, so a page of a long history never counts it to the end
		public const int TotalCap = 10_000;

		// A desynced player's details contain this, asked by JSON containment: jsonb does not keep the text it was given
		private const string DesyncedJson = "{\"desynced\":true}";

		public async Task<StaffMatchList> ListAsync(AppDbContext db, StaffMatchQuery query, int skip, int take, int totalCap = TotalCap, CancellationToken cancellationToken = default)
		{
			IQueryable<global::Match> matches = db.Matches.AsNoTracking();
			Expression<Func<MatchPlayer, bool>> desynced = p => p.Details != null && NpgsqlJsonDbFunctionsExtensions.JsonContains(EF.Functions, p.Details, DesyncedJson);
			if (query.Type is ELobbyType type)
			{
				// a match without a stored type shows as a custom lobby, like on its page
				matches = type == ELobbyType.CustomGame ? matches.Where(m => m.LobbyType == null || m.LobbyType == type) : matches.Where(m => m.LobbyType == type);
			}
			if (!String.IsNullOrEmpty(query.Map))
			{
				string map = query.Map.ToLowerInvariant();
				matches = matches.Where(m => m.MapName.ToLower().Contains(map));
			}
			if (query.PlayerIDs != null)
			{
				long[] ids = query.PlayerIDs.ToArray();
				matches = matches.Where(m => m.Players.Any(p => p.UserId != null && ids.Contains(p.UserId.Value)));
			}
			if (query.From is DateTime from)
			{
				DateTime start = DateTime.SpecifyKind(from, DateTimeKind.Utc);
				matches = matches.Where(m => m.StartedAt >= start);
			}
			if (query.To is DateTime to)
			{
				DateTime end = DateTime.SpecifyKind(to, DateTimeKind.Utc);
				matches = matches.Where(m => m.StartedAt < end);
			}
			if (query.Flagged)
			{
				// the unreviewed rows are few and read on their reviewed_at index; match_id has no index of its own
				long[] reviewable = query.AntiCheat ? (await UnreviewedMatches(db, null, cancellationToken)).ToArray() : [];
				matches = matches.Where(m => m.Players.AsQueryable().Any(desynced)
					|| (m.FinishedAt != null && !m.Players.Any(p => p.Result == MatchResults.Win))
					|| reviewable.Contains(m.Id));
			}

			int counted = await matches.Take(totalCap + 1).CountAsync(cancellationToken);
			List<global::Match> page = await matches.OrderByDescending(m => m.Id).Skip(skip).Take(take + 1).ToListAsync(cancellationToken);
			bool hasNext = page.Count > take;
			if (hasNext)
			{
				page.RemoveAt(page.Count - 1);
			}
			return new StaffMatchList(counted > totalCap ? null : counted, hasNext, await RowsOf(db, page, query.AntiCheat, cancellationToken));
		}

		// One match by its id on the primary key, as a list row; null when there is none
		public async Task<StaffMatchRow?> OneAsync(AppDbContext db, long matchID, bool antiCheat, CancellationToken cancellationToken = default)
		{
			List<global::Match> found = await db.Matches.AsNoTracking().Where(m => m.Id == matchID).ToListAsync(cancellationToken);
			List<StaffMatchRow> rows = await RowsOf(db, found, antiCheat, cancellationToken);
			return rows.Count > 0 ? rows[0] : null;
		}

		// The matches with an unreviewed anti-cheat row (a sign-in row has match id 0), of these ids or of all
		private async Task<HashSet<long>> UnreviewedMatches(AppDbContext db, long[]? ids, CancellationToken cancellationToken)
		{
			IQueryable<long> modules = db.AnticheatModuleReports.AsNoTracking().Where(r => r.ReviewedAt == null).Select(r => r.MatchId);
			IQueryable<long> probes = db.AnticheatProbeReports.AsNoTracking().Where(r => r.ReviewedAt == null).Select(r => r.MatchId);
			var found = new HashSet<long>();
			foreach (IQueryable<long> source in new[] { modules, probes })
			{
				IQueryable<long> matchIDs = ids == null ? source.Where(id => id != 0) : source.Where(id => ids.Contains(id));
				found.UnionWith(await matchIDs.Distinct().ToListAsync(cancellationToken));
			}
			return found;
		}

		private async Task<List<StaffMatchRow>> RowsOf(AppDbContext db, List<global::Match> page, bool antiCheat, CancellationToken cancellationToken)
		{
			long[] ids = page.Select(m => m.Id).ToArray();
			if (ids.Length == 0)
			{
				return new List<StaffMatchRow>();
			}

			List<MatchPlayer> players = await db.MatchPlayers.AsNoTracking()
				.Where(p => ids.Contains(p.MatchId))
				.OrderBy(p => p.MatchId).ThenBy(p => p.Slot)
				.ToListAsync(cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, players.Where(p => p.UserId != null).Select(p => p.UserId!.Value).ToHashSet());

			HashSet<long> reviewable = antiCheat ? await UnreviewedMatches(db, ids, cancellationToken) : new HashSet<long>();

			var rows = new List<StaffMatchRow>(page.Count);
			foreach (global::Match match in page)
			{
				// every slot decides the flags, the list names the slots with an account
				List<MatchPlayer> all = players.Where(p => p.MatchId == match.Id).ToList();
				List<StaffMatchPlayer> slots = all.Where(p => p.UserId != null).Select(p =>
				{
					MatchPlayerDetails details = MatchHistory.ReadDetails(p.Details);
					long userID = p.UserId!.Value;
					return new StaffMatchPlayer(userID,
						details.display_name.Length > 0 ? details.display_name : names.TryGetValue(userID, out var current) ? current.Name : "",
						names.TryGetValue(userID, out var named) ? named.Tag : null,
						p.Team, p.Side, p.Result == MatchResults.Win, details.desynced);
				}).ToList();

				var flags = new List<string>();
				if (all.Any(p => MatchHistory.ReadDetails(p.Details).desynced))
				{
					flags.Add(StaffMatchFlags.Desync);
				}
				if (match.FinishedAt != null && !all.Any(p => p.Result == MatchResults.Win))
				{
					flags.Add(StaffMatchFlags.NoResult);
				}
				if (reviewable.Contains(match.Id))
				{
					flags.Add(StaffMatchFlags.AntiCheat);
				}

				rows.Add(new StaffMatchRow(match.Id, match.Name, match.LobbyType, match.MapName, match.MapPath, match.IsOfficialMap, match.StartedAt, match.FinishedAt, slots, flags));
			}
			return rows;
		}
	}
}
