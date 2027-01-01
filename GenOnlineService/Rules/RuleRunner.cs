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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rules
{
	// duplicate window: a second match of a rule, player and trigger inside it records nothing and acts on nothing.
	// breaker limit: an Enforce rule that already acted this many times in the last hour falls back to Flag.
	public sealed record RuleLimits(TimeSpan DuplicateWindow, int BreakerLimitPerHour);

	// Runs the rules after the events, one event at a time. A failed evaluation is logged and dropped.
	public sealed class RuleRunner(IDbContextFactory<AppDbContext> dbFactory, RuleEvents events, RuleEngine engine, RuleRepository repository, RuleService service, RuleFactSources sources,
		SanctionService sanctions, SanctionRepository sanctionRows, RoleRepository roles, RuleLimits limits)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(RuleRunner));

		private Task? m_consumer;

		// Once, at startup
		public void Start() => m_consumer ??= Task.Run(ConsumeAsync);

		private async Task ConsumeAsync()
		{
			await foreach (RuleEvent ev in events.ReadAllAsync())
			{
				try
				{
					await ProcessAsync(ev, engine.Current.For(ev.Trigger));
				}
				catch (Exception ex)
				{
					s_log.LogError(ex, "The automated rules failed on a {Trigger} event of user {UserId}", ev.Trigger, ev.UserID);
				}
				finally
				{
					events.Done();
				}
			}
		}

		// A rule that fails is logged and the others still run
		public async Task<List<AutomatedRuleMatch>> ProcessAsync(RuleEvent ev, IReadOnlyList<CompiledRule> rules, CancellationToken cancellationToken = default)
		{
			var recorded = new List<AutomatedRuleMatch>();
			if (rules.Count == 0)
			{
				return recorded;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			var facts = new RuleFacts(db, sources, ev, DateTime.UtcNow);
			foreach (CompiledRule rule in rules)
			{
				cancellationToken.ThrowIfCancellationRequested();
				try
				{
					RuleResult result = await rule.RunAsync(facts);
					if (result.Actions.Count == 0)
					{
						continue;
					}
					AutomatedRuleMatch? match = await ActAsync(db, rule, ev, facts, result);
					if (match != null)
					{
						recorded.Add(match);
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					s_log.LogError(ex, "Automated rule {RuleId} version {Version} failed on a {Trigger} event of user {UserId}", rule.RuleID, rule.Version, ev.Trigger, ev.UserID);
				}
			}
			return recorded;
		}

		public static string FactsJson(RuleFacts facts, RuleResult result)
		{
			var values = new SortedDictionary<string, object?[]>(StringComparer.Ordinal);
			foreach (string key in result.FieldsRead)
			{
				RuleField field = RuleFields.Find(key)!;
				values[key] = facts.Values.TryGetValue(key, out object?[]? read) ? read.Select(v => RuleFacts.Describe(field, v)).ToArray() : [];
			}
			return JsonSerializer.Serialize(values);
		}

		private async Task<AutomatedRuleMatch?> ActAsync(AppDbContext db, CompiledRule rule, RuleEvent ev, RuleFacts facts, RuleResult result)
		{
			DateTime now = DateTime.UtcNow;
			DateTime since = now - limits.DuplicateWindow;
			if (await repository.HasMatchSince(db, rule.RuleID, ev.UserID, ev.Trigger, since))
			{
				return null;
			}

			var match = new AutomatedRuleMatch
			{
				RuleID = rule.RuleID,
				RuleVersion = rule.Version,
				UserID = ev.UserID,
				Trigger = ev.Trigger,
				MatchedAt = now,
				Mode = rule.Mode,
				Facts = FactsJson(facts, result),
				ReviewState = RuleReviewStates.None
			};

			// a role holding a permission that needs a second factor keeps its holder out of automated sanctions
			if (await roles.IsExemptFromAutomationAsync(db, ev.UserID))
			{
				match.Outcome = RuleOutcomes.StaffExempt;
				return await SaveAsync(db, match);
			}

			if (match.Mode == RuleModes.Enforce)
			{
				int acted = await repository.EnforcedSince(db, rule.RuleID, now.AddHours(-1));
				if (acted >= limits.BreakerLimitPerHour)
				{
					await service.TripAsync(db, rule.Actor, rule.RuleID, acted, limits.BreakerLimitPerHour);
					match.Mode = RuleModes.Flag;
				}
			}

			switch (match.Mode)
			{
				case RuleModes.Watch:
					match.Outcome = RuleOutcomes.Watched;
					break;
				case RuleModes.Flag:
					match.Outcome = RuleOutcomes.Flagged;
					match.ReviewState = RuleReviewStates.Pending;
					break;
				default:
					await EnforceAsync(db, rule, ev, result, match);
					break;
			}
			return await SaveAsync(db, match);
		}

		// A ban goes first, so a kick is not needed after it. A player already banned or muted keeps that sanction.
		private async Task EnforceAsync(AppDbContext db, CompiledRule rule, RuleEvent ev, RuleResult result, AutomatedRuleMatch match)
		{
			var taken = new List<string>();
			RuleNode? Pick(string kind) => result.Actions.FirstOrDefault(a => a.Action == kind);

			bool banned = await sanctionRows.GetActivePlayBan(db, ev.UserID) != null;
			if (Pick(RuleActionKinds.Ban) is RuleNode ban && !banned)
			{
				if (await ApplyAsync(rule, ev, SanctionType.Ban, ban))
				{
					taken.Add(RuleActionKinds.Ban);
				}
				// another evaluation may have banned the player meanwhile, so no kick follows either way
				banned = true;
			}
			if (Pick(RuleActionKinds.Mute) is RuleNode mute && await sanctionRows.GetActiveMute(db, ev.UserID) == null)
			{
				if (await ApplyAsync(rule, ev, SanctionType.Mute, mute))
				{
					taken.Add(RuleActionKinds.Mute);
				}
			}
			if (Pick(RuleActionKinds.Kick) is RuleNode kick && !banned)
			{
				if (await ApplyAsync(rule, ev, SanctionType.Kick, kick))
				{
					taken.Add(RuleActionKinds.Kick);
				}
			}

			bool flagged = Pick(RuleActionKinds.Flag) != null;
			if (flagged)
			{
				taken.Add(RuleActionKinds.Flag);
				match.ReviewState = RuleReviewStates.Pending;
			}
			match.Actions = taken.Count == 0 ? null : String.Join(',', taken);
			match.Outcome = taken.Any(a => a != RuleActionKinds.Flag) ? RuleOutcomes.Enforced : flagged ? RuleOutcomes.Flagged : RuleOutcomes.NothingToDo;
		}

		private async Task<bool> ApplyAsync(CompiledRule rule, RuleEvent ev, SanctionType type, RuleNode action)
		{
			Result<CreateSanctionResponse> applied = await sanctions.ApplyAsync(rule.Actor, ev.UserID, type, action.DurationS, action.Reason);
			if (!applied.Ok && applied.Code != ErrorCodes.ModerationTargetOffline && applied.Code != GenOnlineService.Rest.RestCodes.Conflict)
			{
				s_log.LogWarning("Automated rule {RuleId} could not {Action} user {UserId}: {Code}", rule.RuleID, action.Action, ev.UserID, applied.Code);
			}
			return applied.Ok;
		}

		private async Task<AutomatedRuleMatch> SaveAsync(AppDbContext db, AutomatedRuleMatch match)
		{
			repository.AddMatch(db, match);
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return match;
		}
	}
}
