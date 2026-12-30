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

using GenOnlineService.Catalog;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rules
{
	// Each change and its audit row are one save, then every copy reloads the rules
	public sealed class RuleService
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly AuditRepository m_audit;
		private readonly CatalogSignals m_signals;
		private readonly RuleRepository m_rules;
		private readonly RuleSweepBoard m_sweeps;

		public RuleService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, CatalogSignals signals, RuleRepository rules, RuleSweepBoard sweeps)
		{
			m_dbFactory = dbFactory;
			m_audit = audit;
			m_signals = signals;
			m_rules = rules;
			m_sweeps = sweeps;
		}

		public static Failure Refused(IEnumerable<RuleProblem> problems) =>
			Result.Fail(ErrorCodes.InvalidArgument, new { Field = "document", Problems = problems.Select(p => new { p.Path, p.Reason }).ToList() });

		public async Task<Result<AutomatedRule>> CreateAsync(Database.ModerationActor actor, string? name, string? description, string? mode, bool? enabled, string? documentJson, string? comment)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (CleanName(name) is not string cleanName)
			{
				return Result.Invalid("name");
			}
			if (description != null && description.Length > AutomatedRule.DescriptionMaxLength)
			{
				return Result.Invalid("description");
			}
			mode ??= RuleModes.Watch;
			if (!RuleModes.IsKnown(mode))
			{
				return Result.Invalid("mode");
			}
			if (comment != null && comment.Length > AutomatedRuleVersion.CommentMaxLength)
			{
				return Result.Invalid("comment");
			}
			(RuleDocument? document, List<RuleProblem> problems) = RuleDocuments.Parse(documentJson);
			if (document == null)
			{
				return Refused(problems);
			}

			DateTime now = DateTime.UtcNow;
			var rule = new AutomatedRule
			{
				Name = cleanName,
				Description = String.IsNullOrWhiteSpace(description) ? null : description.Trim(),
				Mode = mode,
				Enabled = enabled ?? false,
				CurrentVersion = 1,
				CreatedBy = actor.Name,
				CreatedAt = now,
				UpdatedBy = actor.Name,
				UpdatedAt = now
			};
			await using (var transaction = await db.Database.BeginTransactionAsync())
			{
				m_rules.Add(db, rule);
				await db.SaveChangesAsync();
				m_rules.AddVersion(db, VersionOf(rule.ID, 1, document, actor, comment, now));
				await db.SaveChangesAsync();
				db.ChangeTracker.Clear();
				await m_audit.AddAuditEntry(db, actor, RuleAudit.Create, RuleAudit.TargetKind, rule.ID, null, new { name = rule.Name, mode = rule.Mode, enabled = rule.Enabled, version = 1, comment });
				await transaction.CommitAsync();
			}
			await SignalAsync(db);
			return Result.Success(rule);
		}

		// Each save is the next immutable version. A base version that is not the current one means another change won.
		public async Task<Result<AutomatedRuleVersion>> SaveVersionAsync(Database.ModerationActor actor, Int64 id, string? documentJson, string? comment, int? baseVersion)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await m_rules.FindToEdit(db, id);
			if (rule == null)
			{
				return Result.NotFound("rule");
			}
			if (baseVersion != null && baseVersion != rule.CurrentVersion)
			{
				return Result.Fail(RestCodes.Conflict, new { What = "version", Current = rule.CurrentVersion });
			}
			if (comment != null && comment.Length > AutomatedRuleVersion.CommentMaxLength)
			{
				return Result.Invalid("comment");
			}
			(RuleDocument? document, List<RuleProblem> problems) = RuleDocuments.Parse(documentJson);
			if (document == null)
			{
				return Refused(problems);
			}

			DateTime now = DateTime.UtcNow;
			int number = rule.CurrentVersion + 1;
			AutomatedRuleVersion version = VersionOf(id, number, document, actor, comment, now);
			rule.CurrentVersion = number;
			Touch(rule, actor, now);
			m_rules.AddVersion(db, version);
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync();
				await db.SaveChangesAsync();
				db.ChangeTracker.Clear();
				await m_audit.AddAuditEntry(db, actor, RuleAudit.Version, RuleAudit.TargetKind, id, null, new { version = number, comment });
				await transaction.CommitAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				db.ChangeTracker.Clear();
				return Result.Fail(RestCodes.Conflict, new { What = "version" });
			}
			await SignalAsync(db);
			return Result.Success(version);
		}

		public async Task<Result<AutomatedRule>> UpdateAsync(Database.ModerationActor actor, Int64 id, string? name, string? description, string? mode, bool? enabled)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await m_rules.FindToEdit(db, id);
			if (rule == null)
			{
				return Result.NotFound("rule");
			}
			object before = Details(rule);
			if (name != null)
			{
				if (CleanName(name) is not string cleanName)
				{
					return Result.Invalid("name");
				}
				rule.Name = cleanName;
			}
			if (description != null)
			{
				if (description.Length > AutomatedRule.DescriptionMaxLength)
				{
					return Result.Invalid("description");
				}
				rule.Description = String.IsNullOrWhiteSpace(description) ? null : description.Trim();
			}
			if (mode != null)
			{
				if (!RuleModes.IsKnown(mode))
				{
					return Result.Invalid("mode");
				}
				rule.Mode = mode;
			}
			if (enabled != null)
			{
				rule.Enabled = enabled.Value;
			}
			return await ChangeAsync(db, actor, rule, RuleAudit.Update, new { from = before, to = Details(rule) });
		}

		public async Task<Result<AutomatedRule>> ArchiveAsync(Database.ModerationActor actor, Int64 id, bool archive)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await m_rules.FindToEdit(db, id);
			if (rule == null)
			{
				return Result.NotFound("rule");
			}
			rule.ArchivedAt = archive ? DateTime.UtcNow : null;
			return await ChangeAsync(db, actor, rule, archive ? RuleAudit.Archive : RuleAudit.Restore, Details(rule));
		}

		// Removes the rule with its versions and recorded matches, refused while a sweep of it runs on this copy
		public async Task<Result<Empty>> DeleteAsync(Database.ModerationActor actor, Int64 id)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await m_rules.GetAsync(db, id);
			if (rule == null)
			{
				return Result.NotFound("rule");
			}
			if (m_sweeps.IsActive(id))
			{
				return Result.Fail(RestCodes.Conflict, new { What = "sweep" });
			}

			await using (var transaction = await db.Database.BeginTransactionAsync())
			{
				(int versions, int matches) = await m_rules.DeleteAsync(db, id);
				await m_audit.AddAuditEntry(db, actor, RuleAudit.Delete, RuleAudit.TargetKind, id, null, new { name = rule.Name, mode = rule.Mode, versions, matches });
				await transaction.CommitAsync();
			}
			await SignalAsync(db);
			return Result.Success();
		}

		// The circuit breaker: an Enforce rule that acted too often falls back to Flag, once, with an audit row
		public async Task<bool> TripAsync(AppDbContext db, Database.ModerationActor actor, Int64 id, int actions, int limit)
		{
			if (!await m_rules.FallBackToFlag(db, id, actor.Name, DateTime.UtcNow))
			{
				return false;
			}
			await m_audit.AddAuditEntry(db, actor, RuleAudit.Breaker, RuleAudit.TargetKind, id, "acted more than the hourly limit",
				new { from = RuleModes.Enforce, to = RuleModes.Flag, actions, limit });
			await SignalAsync(db);
			return true;
		}

		private async Task<Result<AutomatedRule>> ChangeAsync(AppDbContext db, Database.ModerationActor actor, AutomatedRule rule, string action, object details)
		{
			Touch(rule, actor, DateTime.UtcNow);
			await using (var transaction = await db.Database.BeginTransactionAsync())
			{
				await db.SaveChangesAsync();
				db.ChangeTracker.Clear();
				await m_audit.AddAuditEntry(db, actor, action, RuleAudit.TargetKind, rule.ID, null, details);
				await transaction.CommitAsync();
			}
			await SignalAsync(db);
			return Result.Success(rule);
		}

		private Task SignalAsync(AppDbContext db) => m_signals.ChangedAsync(db, CatalogResources.Rules, DateTime.UtcNow.Ticks);

		private static AutomatedRuleVersion VersionOf(Int64 id, int number, RuleDocument document, Database.ModerationActor actor, string? comment, DateTime now) => new AutomatedRuleVersion
		{
			RuleID = id,
			Number = number,
			Document = RuleDocuments.Serialize(document),
			CreatedBy = actor.Name,
			Comment = String.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
			CreatedAt = now
		};

		private static void Touch(AutomatedRule rule, Database.ModerationActor actor, DateTime now)
		{
			rule.UpdatedBy = actor.Name;
			rule.UpdatedAt = now;
		}

		private static object Details(AutomatedRule r) => new { name = r.Name, mode = r.Mode, enabled = r.Enabled, archived = r.ArchivedAt != null };

		private static string? CleanName(string? name)
		{
			string text = (name ?? String.Empty).Trim();
			return text.Length == 0 || text.Length > AutomatedRule.NameMaxLength || text.Any(Char.IsControl) ? null : text;
		}
	}
}
