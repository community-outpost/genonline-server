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

using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rules
{
	// The automated rules with their versions and recorded matches
	public sealed class RuleRepository
	{
		public async Task<Dictionary<long, string>> NamesOf(AppDbContext db, IReadOnlyCollection<long> ruleIDs, CancellationToken cancellationToken = default) =>
			ruleIDs.Count == 0 ? [] : await db.AutomatedRules.AsNoTracking().Where(r => ruleIDs.Contains(r.ID)).ToDictionaryAsync(r => r.ID, r => r.Name, cancellationToken);

		public Task<List<AutomatedRule>> ListAsync(AppDbContext db, bool archived) =>
			db.AutomatedRules.AsNoTracking().Where(r => (r.ArchivedAt != null) == archived).OrderBy(r => r.Name).ThenBy(r => r.ID).ToListAsync();

		public Task<AutomatedRule?> GetAsync(AppDbContext db, Int64 id) => db.AutomatedRules.AsNoTracking().FirstOrDefaultAsync(r => r.ID == id);

		public Task<AutomatedRule?> FindToEdit(AppDbContext db, Int64 id) => db.AutomatedRules.AsTracking().FirstOrDefaultAsync(r => r.ID == id);

		public Task<List<AutomatedRuleVersion>> VersionsAsync(AppDbContext db, Int64 id) =>
			db.AutomatedRuleVersions.AsNoTracking().Where(v => v.RuleID == id).OrderByDescending(v => v.Number)
				.Select(v => new AutomatedRuleVersion { RuleID = v.RuleID, Number = v.Number, CreatedBy = v.CreatedBy, Comment = v.Comment, CreatedAt = v.CreatedAt })
				.ToListAsync();

		public Task<AutomatedRuleVersion?> GetVersionAsync(AppDbContext db, Int64 id, int number) =>
			db.AutomatedRuleVersions.AsNoTracking().FirstOrDefaultAsync(v => v.RuleID == id && v.Number == number);

		public void Add(AppDbContext db, AutomatedRule rule) => db.AutomatedRules.Add(rule);

		public void AddVersion(AppDbContext db, AutomatedRuleVersion version) => db.AutomatedRuleVersions.Add(version);

		// The rule with its versions and matches, in the caller's transaction
		public async Task<(int Versions, int Matches)> DeleteAsync(AppDbContext db, Int64 id)
		{
			int matches = await db.AutomatedRuleMatches.Where(m => m.RuleID == id).ExecuteDeleteAsync();
			int versions = await db.AutomatedRuleVersions.Where(v => v.RuleID == id).ExecuteDeleteAsync();
			await db.AutomatedRules.Where(r => r.ID == id).ExecuteDeleteAsync();
			return (versions, matches);
		}

		// False when the rule is not in Enforce any more, so only one caller switches it
		public async Task<bool> FallBackToFlag(AppDbContext db, Int64 id, string actor, DateTime now) =>
			await db.AutomatedRules.Where(r => r.ID == id && r.Mode == RuleModes.Enforce)
				.ExecuteUpdateAsync(set => set.SetProperty(r => r.Mode, RuleModes.Flag).SetProperty(r => r.UpdatedBy, actor).SetProperty(r => r.UpdatedAt, now)) != 0;

		// The enabled rules that are not archived, in id order
		public async Task<List<(Int64 ID, int Version, string Mode)>> LiveAsync(AppDbContext db) =>
			(await db.AutomatedRules.AsNoTracking()
				.Where(r => r.Enabled && r.ArchivedAt == null)
				.OrderBy(r => r.ID)
				.Select(r => new { r.ID, r.CurrentVersion, r.Mode })
				.ToListAsync()).Select(r => (r.ID, r.CurrentVersion, r.Mode)).ToList();

		// The document of each rule's current version
		public Task<Dictionary<long, string>> CurrentDocumentsOf(AppDbContext db, IReadOnlyCollection<long> ids) =>
			db.AutomatedRuleVersions.AsNoTracking()
				.Where(v => ids.Contains(v.RuleID))
				.Join(db.AutomatedRules.AsNoTracking(), v => new { v.RuleID, v.Number }, r => new { RuleID = r.ID, Number = r.CurrentVersion }, (v, r) => new { v.RuleID, v.Document })
				.ToDictionaryAsync(v => v.RuleID, v => v.Document);

		public async Task<Dictionary<long, DateTime>> LastMatchesOf(AppDbContext db, IReadOnlyCollection<long> ids)
		{
			var rows = await db.AutomatedRuleMatches.AsNoTracking().Where(m => ids.Contains(m.RuleID))
				.GroupBy(m => m.RuleID).Select(g => new { RuleID = g.Key, Last = g.Max(m => m.MatchedAt) }).ToListAsync();
			return rows.ToDictionary(r => r.RuleID, r => r.Last);
		}

		// Newest first; a null filter leaves that column open
		public async Task<(int Total, List<AutomatedRuleMatch> Rows)> MatchesAsync(AppDbContext db, string? review, long? ruleID, long? userID, string? trigger, string? outcome, int skip, int take)
		{
			IQueryable<AutomatedRuleMatch> query = db.AutomatedRuleMatches.AsNoTracking();
			if (review != null)
			{
				query = query.Where(m => m.ReviewState == review);
			}
			if (ruleID != null)
			{
				query = query.Where(m => m.RuleID == ruleID);
			}
			if (userID != null)
			{
				query = query.Where(m => m.UserID == userID);
			}
			if (trigger != null)
			{
				query = query.Where(m => m.Trigger == trigger);
			}
			if (outcome != null)
			{
				query = query.Where(m => m.Outcome == outcome);
			}
			int total = await query.CountAsync();
			return (total, await query.OrderByDescending(m => m.ID).Skip(skip).Take(take).ToListAsync());
		}

		public Task<bool> HasMatchSince(AppDbContext db, Int64 ruleID, Int64 userID, string trigger, DateTime since) =>
			db.AutomatedRuleMatches.AsNoTracking().AnyAsync(m => m.RuleID == ruleID && m.UserID == userID && m.Trigger == trigger && m.MatchedAt > since);

		public Task<int> EnforcedSince(AppDbContext db, Int64 ruleID, DateTime since) =>
			db.AutomatedRuleMatches.AsNoTracking().CountAsync(m => m.RuleID == ruleID && m.Outcome == RuleOutcomes.Enforced && m.MatchedAt > since);

		public void AddMatch(AppDbContext db, AutomatedRuleMatch match) => db.AutomatedRuleMatches.Add(match);

		// Every player in id order, a batch at a time
		public Task<List<long>> PlayersAfter(AppDbContext db, long after, int take, CancellationToken cancellationToken) =>
			db.Users.AsNoTracking().Where(u => u.ID > after).OrderBy(u => u.ID).Select(u => u.ID).Take(take).ToListAsync(cancellationToken);

		public Task<int> PlayerCount(AppDbContext db) => db.Users.CountAsync();
	}
}
