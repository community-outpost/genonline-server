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

using Microsoft.Extensions.DependencyInjection.Extensions;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace GenOnlineService.TextRules
{
	// The current text rules and the staff changes to them. Word lists and rules live in the database: this copy rebuilds at once after a
	// change, the other copies on their 5 s reload when text_rules.revision changes.
	public sealed class TextRuleService
	{
		public const int TestTextMaxLength = 512;

		private static readonly ILogger s_log = AppLog.For(typeof(TextRuleService));
		private static readonly Lazy<TextRuleSet> s_defaults = new(() => Seeded(null));

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly TextRuleRepository m_rules;
		private readonly IBroadcastNotices m_notices;
		private readonly Rules.RuleTextEvents m_events;
		private readonly Lazy<TextRuleSet> m_unread;
		private readonly SemaphoreSlim m_reload = new(1, 1);
		private volatile TextRuleSet? m_current;

		public TextRuleService(IDbContextFactory<AppDbContext> dbFactory, TextRuleRepository rules, IBroadcastNotices notices, Rules.RuleTextEvents events)
		{
			m_dbFactory = dbFactory;
			m_rules = rules;
			m_notices = notices;
			m_events = events;
			m_unread = new(() => Seeded(events));
		}

		// The seeded words with the default table, telling no automated rule
		public static TextRuleSet Defaults => s_defaults.Value;

		// The seeded words apply until the database is read and where there is none
		public TextRuleSet Current => m_current ?? m_unread.Value;

		private static TextRuleSet Seeded(Rules.RuleTextEvents? events) =>
			new(TextRuleSeeds.Terms().Select(TextChecks.Info), TextRuleSeeds.Exceptions().Select(TextChecks.Info), String.Empty, events: events);

		public async Task<bool> SeedAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_rules.SeedAsync(db);
		}

		public async Task ReloadAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await ReloadAsync(db);
		}

		private async Task ReloadAsync(AppDbContext db)
		{
			await m_reload.WaitAsync();
			try
			{
				string? revision = await m_rules.RevisionAsync(db);
				if (revision == null)
				{
					m_current = null;
					return;
				}
				if (m_current != null && m_current.Revision == revision)
				{
					return;
				}

				(List<TextRuleTerm> terms, List<TextRuleException> exceptions, string? stored) = await m_rules.LoadAsync(db);
				(TextDecisionTable? table, string? error) = TextDecisionTable.Parse(stored);
				if (stored != null && table == null)
				{
					s_log.LogError("The stored text decision table is invalid ({Error}); the default table applies", error);
				}

				string filterBefore = Current.ChatFilter.Revision;
				m_current = new TextRuleSet(terms.Select(TextChecks.Info), exceptions.Select(TextChecks.Info), revision, table, m_events);
				if (m_current.ChatFilter.Revision != filterBefore)
				{
					m_notices.ChatFilterChanged(m_current.ChatFilter.Revision);
				}
			}
			finally
			{
				m_reload.Release();
			}
		}

		public static string? CleanTerm(string? term)
		{
			string text = String.Join(' ', (term ?? String.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
			text = Names.NameKey.LowerRoot(text).Normalize(NormalizationForm.FormC);
			if (text.Length == 0 || text.Length > TextRuleTerm.TermMaxLength || text.Any(Char.IsControl))
			{
				return null;
			}
			// a term that folds to nothing or to stray spaces would make clients drop the whole filter list
			return ChatFilterList.IsClean(ChatFilterList.ExportText(text, TextMatchModes.Word)) ? text : null;
		}

		public async Task<List<TextRuleTerm>> TermsAsync(string? query, string? language, string? category, string? severity)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			List<TextRuleTerm> terms = await m_rules.TermsAsync(db, language, category, severity);
			string? needle = CleanTerm(query);
			return needle == null ? terms : terms.Where(t => t.Term.Contains(needle, StringComparison.Ordinal)).ToList();
		}

		public async Task<Result<TextRuleTerm>> AddTermAsync(Database.ModerationActor actor, TextTermRequest request)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			var term = new TextRuleTerm { Source = TextRuleSources.Staff };
			if (Apply(term, request, true) is Failure invalid)
			{
				return invalid;
			}
			term.UpdatedBy = actor.Name;
			term.UpdatedAt = DateTime.UtcNow;
			db.Add(term);
			return await SaveAsync(db, actor, TextRuleAudit.TermAdd, () => Details(term), term);
		}

		public async Task<Result<TextRuleTerm>> UpdateTermAsync(Database.ModerationActor actor, Int64 id, TextTermRequest request)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			TextRuleTerm? term = await m_rules.TermForUpdateAsync(db, id);
			if (term == null)
			{
				return Result.NotFound("term");
			}
			object before = Details(term);
			if (Apply(term, request, false) is Failure invalid)
			{
				return invalid;
			}
			term.UpdatedBy = actor.Name;
			term.UpdatedAt = DateTime.UtcNow;
			return await SaveAsync(db, actor, TextRuleAudit.TermUpdate, () => new { from = before, to = Details(term) }, term);
		}

		public async Task<Result<Empty>> RemoveTermAsync(Database.ModerationActor actor, Int64 id)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			TextRuleTerm? term = await m_rules.TermForUpdateAsync(db, id);
			if (term == null)
			{
				return Result.NotFound("term");
			}
			db.Remove(term);
			Result<TextRuleTerm> saved = await SaveAsync(db, actor, TextRuleAudit.TermRemove, () => Details(term), term);
			return saved.Ok ? Result.Success() : new Failure(saved.Code!, saved.Params!);
		}

		public async Task<List<TextRuleException>> ExceptionsAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_rules.ExceptionsAsync(db);
		}

		public async Task<Result<TextRuleException>> AddExceptionAsync(Database.ModerationActor actor, TextExceptionRequest request)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			string? term = CleanTerm(request.Term);
			if (term == null)
			{
				return Result.Invalid("term");
			}
			if (!TextLanguages.All.Contains(request.Language ?? String.Empty, StringComparer.Ordinal))
			{
				return Result.Invalid("language");
			}
			var exception = new TextRuleException { Term = term, Language = request.Language!, Source = TextRuleSources.Staff, UpdatedBy = actor.Name, UpdatedAt = DateTime.UtcNow };
			db.Add(exception);
			return await SaveAsync(db, actor, TextRuleAudit.ExceptionAdd, () => new { id = exception.ID, term = exception.Term, language = exception.Language }, exception);
		}

		public async Task<Result<Empty>> RemoveExceptionAsync(Database.ModerationActor actor, Int64 id)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			TextRuleException? exception = await m_rules.ExceptionForUpdateAsync(db, id);
			if (exception == null)
			{
				return Result.NotFound("exception");
			}
			db.Remove(exception);
			Result<TextRuleException> saved = await SaveAsync(db, actor, TextRuleAudit.ExceptionRemove, () => new { id = exception.ID, term = exception.Term, language = exception.Language }, exception);
			return saved.Ok ? Result.Success() : new Failure(saved.Code!, saved.Params!);
		}

		public async Task<ApplicationSetting?> TableAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_rules.TableAsync(db);
		}

		// The reason of a refusal is in params.reason
		public async Task<Result<ApplicationSetting>> SaveTableAsync(Database.ModerationActor actor, string json)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			(TextDecisionTable? table, string? error) = TextDecisionTable.Parse(json);
			if (table == null)
			{
				return Result.Fail(ErrorCodes.InvalidArgument, new { Field = "table", Reason = error });
			}
			string stored = TextDecisionTable.Serialize(table);
			ApplicationSetting row = await m_rules.TableForUpdateAsync(db);
			string? previous = row.Value == "null" ? null : row.Value;
			row.Value = stored;
			row.UpdatedBy = actor.Name;
			row.UpdatedAt = DateTime.UtcNow;
			return await SaveAsync(db, actor, TextRuleAudit.TableUpdate, () => new { from = previous, to = stored }, row);
		}

		private static object Details(TextRuleTerm t) => new { id = t.ID, term = t.Term, language = t.Language, category = t.Category, severity = t.Severity, level = t.Level, match = t.Match };

		public static Failure? Apply(TextRuleTerm term, TextTermRequest request, bool create)
		{
			if (request.Term != null || create)
			{
				string? cleaned = CleanTerm(request.Term);
				if (cleaned == null)
				{
					return Result.Invalid("term");
				}
				term.Term = cleaned;
			}
			if (Pick(request.Language, term.Language, create, TextLanguages.All) is not string language)
			{
				return Result.Invalid("language");
			}
			if (Pick(request.Category, term.Category, create, TextCategories.All) is not string category)
			{
				return Result.Invalid("category");
			}
			if (Pick(request.Severity, term.Severity, create, TextSeverities.All) is not string severity)
			{
				return Result.Invalid("severity");
			}
			if (Pick(request.Match, term.Match, create, TextMatchModes.All) is not string match)
			{
				return Result.Invalid("match");
			}
			// a level that is not given follows the category when the term is new or the category changes
			string? level = request.Level != null ? request.Level : create || category != term.Category ? TextLevels.OfCategory(category) : term.Level;
			if (TextCategories.IsNameOnly(category) ? !String.IsNullOrEmpty(level) : level == null || !TextLevels.All.Contains(level, StringComparer.Ordinal))
			{
				return Result.Invalid("level");
			}
			(term.Language, term.Category, term.Severity, term.Match, term.Level) = (language, category, severity, match, String.IsNullOrEmpty(level) ? null : level);
			return null;
		}

		private static string? Pick(string? requested, string current, bool create, IReadOnlyList<string> allowed)
		{
			if (requested == null)
			{
				return create ? null : current;
			}
			return allowed.Contains(requested, StringComparer.Ordinal) ? requested : null;
		}

		// Saves the change, then this copy rebuilds; a taken word is a conflict
		private async Task<Result<T>> SaveAsync<T>(AppDbContext db, Database.ModerationActor actor, string action, Func<object> details, T value) where T : class
		{
			if (!await m_rules.SaveAsync(db, actor, action, details))
			{
				return Result.Fail(RestCodes.Conflict, new { What = "term" });
			}
			await ReloadAsync(db);
			return Result.Success(value);
		}
	}

	public static class TextRuleWiring
	{
		public static IServiceCollection AddTextRules(this IServiceCollection services)
		{
			services.AddBroadcasts();
			Rules.RuleWiring.AddRuleEvents(services);
			services.TryAddSingleton<TextRuleRepository>();
			services.TryAddSingleton<AuditRepository>();
			services.TryAddSingleton<TextRuleService>();
			return services;
		}
	}
}
