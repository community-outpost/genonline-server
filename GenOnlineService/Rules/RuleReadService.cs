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

using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rules
{
	public static class RuleActorPlayers
	{
		private const string UserPrefix = "user:";

		public static long? UserIDOf(string? actor) =>
			actor != null && actor.StartsWith(UserPrefix, StringComparison.Ordinal) && Int64.TryParse(actor.AsSpan(UserPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id) ? id : null;

		public static async Task<Dictionary<string, Member>> OfAsync(PlayerCards cards, AppDbContext db, Names.LiveNames liveNames, IEnumerable<string?> actors)
		{
			Dictionary<string, long> ids = actors.Distinct().Select(a => (Actor: a, ID: UserIDOf(a))).Where(a => a.ID != null).ToDictionary(a => a.Actor!, a => a.ID!.Value, StringComparer.Ordinal);
			if (ids.Count == 0)
			{
				return new Dictionary<string, Member>(StringComparer.Ordinal);
			}
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, ids.Values.Distinct());
			return ids.Where(a => names.ContainsKey(a.Value)).ToDictionary(a => a.Key, a => cards.StaffOf(a.Value, names), StringComparer.Ordinal);
		}
	}

	// The rules and their matches as the staff pages show them
	public sealed class RuleReadService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, AuditRepository audit, Names.LiveNames liveNames, RuleRepository repository, RulePreview preview)
	{
		public async Task<RuleListResponse> ListAsync(bool archived)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return new RuleListResponse { Rules = await ViewsOf(db, await repository.ListAsync(db, archived)) };
		}

		public async Task<RuleView> ViewAsync(AutomatedRule rule)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return (await ViewsOf(db, [rule])).Single();
		}

		private async Task<List<RuleView>> ViewsOf(AppDbContext db, List<AutomatedRule> rules)
		{
			List<long> ids = rules.Select(r => r.ID).ToList();
			Dictionary<long, string> triggers = (await repository.CurrentDocumentsOf(db, ids)).ToDictionary(d => d.Key, d => RuleDocuments.TriggerOf(RuleDocuments.Deserialize(d.Value)));
			Dictionary<long, DateTime> lastMatches = await repository.LastMatchesOf(db, ids);
			Dictionary<string, Member> players = await RuleActorPlayers.OfAsync(cards, db, liveNames, rules.SelectMany(r => new[] { r.CreatedBy, r.UpdatedBy }));
			return rules.Select(r => RuleView.Of(r, triggers.GetValueOrDefault(r.ID, ""), lastMatches.TryGetValue(r.ID, out DateTime last) ? last : null, players)).ToList();
		}

		public async Task<RuleDetailResponse?> DetailAsync(long id)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await repository.GetAsync(db, id);
			if (rule == null)
			{
				return null;
			}
			AutomatedRuleVersion current = (await repository.GetVersionAsync(db, id, rule.CurrentVersion))!;
			RuleDocument document = RuleDocuments.Deserialize(current.Document);
			List<AutomatedRuleVersion> versions = await repository.VersionsAsync(db, id);
			Dictionary<string, Member> players = await RuleActorPlayers.OfAsync(cards, db, liveNames, versions.Select(v => v.CreatedBy).Append(rule.CreatedBy).Append(rule.UpdatedBy));
			return new RuleDetailResponse
			{
				Rule = RuleView.Of(rule, RuleDocuments.TriggerOf(document), (await repository.LastMatchesOf(db, [id])).TryGetValue(id, out DateTime last) ? last : null, players),
				Document = document,
				Versions = versions.Select(v => RuleVersionView.Of(v, document: false, players)).ToList()
			};
		}

		public async Task<RuleVersionView?> VersionAsync(long id, int number)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			AutomatedRuleVersion? version = await repository.GetVersionAsync(db, id, number);
			return version == null ? null : RuleVersionView.Of(version, document: true, await RuleActorPlayers.OfAsync(cards, db, liveNames, [version.CreatedBy]));
		}

		// Who the document would match now, or the saved rule when there is none. Writes only the audit row.
		public async Task<Result<RulePreviewResponse>> PreviewAsync(Database.ModerationActor actor, long? ruleID, string? json, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (json == null && ruleID != null)
			{
				AutomatedRule? rule = await repository.GetAsync(db, ruleID.Value);
				if (rule == null)
				{
					return Result.NotFound("rule");
				}
				json = (await repository.GetVersionAsync(db, rule.ID, rule.CurrentVersion))!.Document;
			}
			(RuleDocument? document, List<RuleProblem> problems) = RuleDocuments.Parse(json);
			if (document == null)
			{
				return RuleService.Refused(problems);
			}

			RulePreviewResult result = await preview.RunAsync(document, cancellationToken);
			await audit.AddAuditEntry(db, actor, RuleAudit.Preview, RuleAudit.TargetKind, ruleID, null, new { trigger = RuleDocuments.TriggerOf(document), scanned = result.Scanned, matched = result.Matched });
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, result.Players.Select(p => p.UserID));
			return Result.Success(new RulePreviewResponse
			{
				Scanned = result.Scanned,
				Matched = result.Matched,
				Complete = result.Complete,
				TimedOut = result.TimedOut,
				Players = result.Players.Select(p => new RulePreviewPlayer { Player = cards.StaffOf(p.UserID, names), Actions = p.Actions, Facts = JsonDocument.Parse(p.Facts).RootElement.Clone() }).ToList()
			});
		}

		// A null review state lists every state
		public async Task<(int Total, RuleMatchListResponse Page)> MatchesAsync(string? review, long? ruleID, long? userID, string? trigger, string? outcome, int skip, int take)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			(int total, List<AutomatedRuleMatch> rows) = await repository.MatchesAsync(db, review, ruleID, userID, trigger, outcome, skip, take);
			return (total, new RuleMatchListResponse { Matches = await MatchViewsOf(db, rows) });
		}

		private async Task<List<RuleMatchView>> MatchViewsOf(AppDbContext db, List<AutomatedRuleMatch> rows)
		{
			List<long> ruleIDs = rows.Select(r => r.RuleID).Distinct().ToList();
			Dictionary<long, string> rules = await repository.NamesOf(db, ruleIDs);
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, rows.Select(r => r.UserID));
			return rows.Select(m => new RuleMatchView
			{
				Id = m.ID,
				RuleId = m.RuleID,
				RuleName = rules.GetValueOrDefault(m.RuleID, ""),
				RuleVersion = m.RuleVersion,
				Player = cards.StaffOf(m.UserID, names),
				Trigger = m.Trigger,
				MatchedAt = m.MatchedAt,
				Mode = m.Mode,
				Actions = m.Actions == null ? [] : m.Actions.Split(','),
				Outcome = m.Outcome,
				Facts = JsonDocument.Parse(RuleFields.CurrentFactsJson(m.Facts)).RootElement.Clone(),
				ReviewState = m.ReviewState,
				ReviewedBy = m.ReviewedBy,
				ReviewedAt = m.ReviewedAt
			}).ToList();
		}
	}
}
