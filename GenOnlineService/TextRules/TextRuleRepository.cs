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
using System.Text.Json;

namespace GenOnlineService.TextRules
{
	// The queries of the word lists, the exceptions and the decision table
	public sealed class TextRuleRepository(AuditRepository audit)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(TextRuleRepository));

		public Task<string?> RevisionAsync(AppDbContext db) =>
			db.ApplicationSettings.AsNoTracking().Where(s => s.Key == TextChecks.RevisionKey).Select(s => s.Value).FirstOrDefaultAsync();

		public async Task<(List<TextRuleTerm> Terms, List<TextRuleException> Exceptions, string? Table)> LoadAsync(AppDbContext db)
		{
			List<TextRuleTerm> terms = await db.TextRuleTerms.AsNoTracking().OrderBy(t => t.ID).ToListAsync();
			List<TextRuleException> exceptions = await db.TextRuleExceptions.AsNoTracking().OrderBy(e => e.ID).ToListAsync();
			string? table = await db.ApplicationSettings.AsNoTracking().Where(s => s.Key == TextDecisionTable.SettingKey).Select(s => s.Value).FirstOrDefaultAsync();
			return (terms, exceptions, table);
		}

		public Task<List<TextRuleTerm>> TermsAsync(AppDbContext db, string? language, string? category, string? severity)
		{
			IQueryable<TextRuleTerm> rows = db.TextRuleTerms.AsNoTracking();
			if (!String.IsNullOrWhiteSpace(language))
			{
				rows = rows.Where(t => t.Language == language);
			}
			if (!String.IsNullOrWhiteSpace(category))
			{
				rows = rows.Where(t => t.Category == category);
			}
			if (!String.IsNullOrWhiteSpace(severity))
			{
				rows = rows.Where(t => t.Severity == severity);
			}
			return rows.OrderBy(t => t.Language).ThenBy(t => t.Term).ToListAsync();
		}

		public Task<TextRuleTerm?> TermForUpdateAsync(AppDbContext db, Int64 id) => db.TextRuleTerms.AsTracking().FirstOrDefaultAsync(t => t.ID == id);

		public Task<List<TextRuleException>> ExceptionsAsync(AppDbContext db) =>
			db.TextRuleExceptions.AsNoTracking().OrderBy(e => e.Language).ThenBy(e => e.Term).ToListAsync();

		public Task<TextRuleException?> ExceptionForUpdateAsync(AppDbContext db, Int64 id) => db.TextRuleExceptions.AsTracking().FirstOrDefaultAsync(e => e.ID == id);

		public Task<ApplicationSetting?> TableAsync(AppDbContext db) =>
			db.ApplicationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == TextDecisionTable.SettingKey);

		// The row of the decision table, added to the context when the database has none
		public async Task<ApplicationSetting> TableForUpdateAsync(AppDbContext db)
		{
			ApplicationSetting? row = await db.ApplicationSettings.AsTracking().FirstOrDefaultAsync(s => s.Key == TextDecisionTable.SettingKey);
			if (row == null)
			{
				row = new ApplicationSetting { Key = TextDecisionTable.SettingKey };
				db.ApplicationSettings.Add(row);
			}
			return row;
		}

		// The change, the revision and the audit row in one save; false when the word is taken
		public async Task<bool> SaveAsync(AppDbContext db, Database.ModerationActor actor, string action, Func<object> details)
		{
			await TouchAsync(db, actor.Name);
			try
			{
				// the audit row needs the id the first save gives a new word, a failed audit write undoes the change
				await using var transaction = await db.Database.BeginTransactionAsync();
				await db.SaveChangesAsync();
				await audit.AddAuditEntry(db, actor, action, TextRuleAudit.TargetKind, null, null, details());
				await transaction.CommitAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				db.ChangeTracker.Clear();
				return false;
			}
			return true;
		}

		// A database seeded with an older version gets only what later versions added; staff edits and removals stay. One transaction, so a second copy starting at the same time fails and writes nothing.
		public async Task<bool> SeedAsync(AppDbContext db)
		{
			bool seeded = await db.ApplicationSettings.AsNoTracking().AnyAsync(s => s.Key == TextChecks.RevisionKey);
			string? stored = await db.ApplicationSettings.AsNoTracking().Where(s => s.Key == TextChecks.SeedVersionKey).Select(s => s.Value).FirstOrDefaultAsync();
			// a database seeded before versions were kept holds version 1
			int from = !seeded ? 0 : stored == null ? 1 : Int32.Parse(stored, System.Globalization.CultureInfo.InvariantCulture);
			if (from >= TextRuleSeeds.Version)
			{
				return false;
			}

			DateTime now = DateTime.UtcNow;
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync();
				string version = TextRuleSeeds.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
				if (!seeded)
				{
					db.ApplicationSettings.Add(new ApplicationSetting { Key = TextChecks.RevisionKey, Value = NewRevision(), UpdatedBy = "startup", UpdatedAt = now });
				}
				if (stored == null)
				{
					db.ApplicationSettings.Add(new ApplicationSetting { Key = TextChecks.SeedVersionKey, Value = version, UpdatedBy = "startup", UpdatedAt = now });
					await db.SaveChangesAsync();
				}
				else
				{
					ApplicationSetting row = await db.ApplicationSettings.AsTracking().SingleAsync(s => s.Key == TextChecks.SeedVersionKey);
					row.Value = version;
					row.UpdatedAt = now;
				}

				HashSet<(string, string)> termsHeld = (await db.TextRuleTerms.AsNoTracking().Select(t => new { t.Language, t.Term }).ToListAsync()).Select(t => (t.Language, t.Term)).ToHashSet();
				HashSet<(string, string)> exceptionsHeld = (await db.TextRuleExceptions.AsNoTracking().Select(e => new { e.Language, e.Term }).ToListAsync()).Select(e => (e.Language, e.Term)).ToHashSet();
				List<TextRuleTerm> terms = TextRuleSeeds.Terms(from).Where(t => !termsHeld.Contains((t.Language, t.Term))).ToList();
				List<TextRuleException> exceptions = TextRuleSeeds.Exceptions(from).Where(e => !exceptionsHeld.Contains((e.Language, e.Term))).ToList();
				foreach (TextRuleTerm term in terms)
				{
					term.UpdatedBy = "startup";
					term.UpdatedAt = now;
					db.TextRuleTerms.Add(term);
				}
				foreach (TextRuleException exception in exceptions)
				{
					exception.UpdatedBy = "startup";
					exception.UpdatedAt = now;
					db.TextRuleExceptions.Add(exception);
				}

				if (!await db.ApplicationSettings.AnyAsync(s => s.Key == TextDecisionTable.SettingKey))
				{
					db.ApplicationSettings.Add(new ApplicationSetting { Key = TextDecisionTable.SettingKey, Value = TextDecisionTable.Serialize(TextDecisionTable.Defaults), UpdatedBy = "startup", UpdatedAt = now });
				}
				if (seeded)
				{
					await TouchAsync(db, "startup");
				}

				db.AuditLog.Add(new AuditLogEntry
				{
					CreatedAt = now,
					ActorKind = AuditActorKinds.Cli,
					Actor = "startup",
					Action = TextRuleAudit.Seed,
					TargetKind = TextRuleAudit.TargetKind,
					Source = "seed",
					Details = JsonSerializer.Serialize(new { from_version = from, to_version = TextRuleSeeds.Version, terms = terms.Count, exceptions = exceptions.Count })
				});
				await db.SaveChangesAsync();
				await transaction.CommitAsync();
				s_log.LogInformation("Seeded the text rules from version {FromVersion} to {ToVersion}: {TermCount} words, {ExceptionCount} exceptions",
					from, TextRuleSeeds.Version, terms.Count, exceptions.Count);
			}
			catch (Exception ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				return false;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return true;
		}

		private static string NewRevision() => JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));

		private static async Task TouchAsync(AppDbContext db, string updatedBy)
		{
			ApplicationSetting? row = await db.ApplicationSettings.AsTracking().FirstOrDefaultAsync(s => s.Key == TextChecks.RevisionKey);
			if (row == null)
			{
				db.ApplicationSettings.Add(new ApplicationSetting { Key = TextChecks.RevisionKey, Value = NewRevision(), UpdatedBy = updatedBy, UpdatedAt = DateTime.UtcNow });
			}
			else
			{
				row.Value = NewRevision();
				row.UpdatedBy = updatedBy;
				row.UpdatedAt = DateTime.UtcNow;
			}
		}
	}
}
