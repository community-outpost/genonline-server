using GenOnlineService.Rest;
using GenOnlineService.TextRules;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests
{
	// The word lists and the decision table as the database keeps them: the seed and the staff changes
	public class TextRuleServiceTests
	{
		private static readonly Database.ModerationActor s_staff = new() { Name = "Curator" };

		private static async Task<string?> Setting(ProbeDatabase probe, string key)
		{
			await using AppDbContext db = probe.Open();
			return await db.ApplicationSettings.Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync();
		}

		private static async Task<List<string>> Audit(ProbeDatabase probe)
		{
			await using AppDbContext db = probe.Open();
			return await db.AuditLog.Where(a => a.TargetKind == TextRuleAudit.TargetKind).OrderBy(a => a.ID).Select(a => a.Action).ToListAsync();
		}

		private static TextTermRequest Word(string term) => new() { Term = term, Language = TextLanguages.English, Category = TextCategories.Insult, Severity = TextSeverities.Block, Match = TextMatchModes.Word };

		[ProbeTheory]
		[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
		public async Task TheSeedRunsOnceAndAnUpgradeAddsOnlyTheLaterWords(string provider)
		{
			await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
			if (probe == null) return;
			TextRuleService rules = Rules(probe);

			Assert.True(await rules.SeedAsync());
			string? revision = await Setting(probe, TextChecks.RevisionKey);
			Assert.NotNull(revision);
			Assert.False(await rules.SeedAsync());
			Assert.Equal(revision, await Setting(probe, TextChecks.RevisionKey));

			string english = TextRuleSeeds.Terms().First(t => t.Language == TextLanguages.English).Term;
			string russian = TextRuleSeeds.Terms(2).First(t => t.Language == TextLanguages.Russian).Term;
			await using (AppDbContext db = probe.Open())
			{
				Assert.Equal(TextRuleSeeds.Terms().Count, await db.TextRuleTerms.CountAsync());
				Assert.Equal(TextRuleSeeds.Exceptions().Count, await db.TextRuleExceptions.CountAsync());
				await db.TextRuleTerms.Where(t => t.Term == english && t.Language == TextLanguages.English || t.Term == russian && t.Language == TextLanguages.Russian).ExecuteDeleteAsync();
				await db.ApplicationSettings.Where(s => s.Key == TextChecks.SeedVersionKey).ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "2"));
			}

			// a word staff removed stays removed, the words of later versions come in
			Assert.True(await rules.SeedAsync());
			await using (AppDbContext db = probe.Open())
			{
				Assert.False(await db.TextRuleTerms.AnyAsync(t => t.Term == english && t.Language == TextLanguages.English));
				Assert.True(await db.TextRuleTerms.AnyAsync(t => t.Term == russian && t.Language == TextLanguages.Russian));
			}
			Assert.NotEqual(revision, await Setting(probe, TextChecks.RevisionKey));
			Assert.Equal([TextRuleAudit.Seed, TextRuleAudit.Seed], await Audit(probe));
		}

		[ProbeTheory]
		[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
		public async Task StaffChangesApplyAtOnceAndAreAudited(string provider)
		{
			await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
			if (probe == null) return;
			TextRuleService rules = Rules(probe);
			await rules.SeedAsync();
			await rules.ReloadAsync();
			string Outcome(string text) => rules.Current.Check(TextKinds.Chat, text).Outcome;

			Assert.Equal(TextOutcomes.Allow, Outcome("you zorblax"));
			Result<TextRuleTerm> added = await rules.AddTermAsync(s_staff, Word("Zorblax"));
			Assert.True(added.Ok);
			Assert.Equal(TextOutcomes.Block, Outcome("you zorblax"));
			Assert.Equal((RestCodes.Conflict, TextOutcomes.Block), ((await rules.AddTermAsync(s_staff, Word("zorblax"))).Code, Outcome("you zorblax")));
			Assert.Equal(ErrorCodes.InvalidArgument, (await rules.AddTermAsync(s_staff, Word(" "))).Code);
			Assert.Equal("zorblax", Assert.Single(await rules.TermsAsync("ZORB", TextLanguages.English, TextCategories.Insult, TextSeverities.Block)).Term);
			Assert.Empty(await rules.TermsAsync("zorb", TextLanguages.German, null, null));

			Assert.True((await rules.UpdateTermAsync(s_staff, added.Data!.ID, new TextTermRequest { Severity = TextSeverities.Flag })).Ok);
			Assert.Equal(TextOutcomes.Flag, Outcome("you zorblax"));
			Assert.Equal(ErrorCodes.NotFound, (await rules.UpdateTermAsync(s_staff, -1, new TextTermRequest())).Code);

			Result<TextRuleException> exception = await rules.AddExceptionAsync(s_staff, new TextExceptionRequest { Term = "zorblax", Language = TextLanguages.English });
			Assert.True(exception.Ok);
			Assert.Equal(TextOutcomes.Allow, Outcome("you zorblax"));
			Assert.Contains(await rules.ExceptionsAsync(), e => e.Term == "zorblax" && e.UpdatedBy == "Curator");
			Assert.True((await rules.RemoveExceptionAsync(s_staff, exception.Data!.ID)).Ok);
			Assert.Equal(ErrorCodes.NotFound, (await rules.RemoveExceptionAsync(s_staff, exception.Data!.ID)).Code);

			// a table that does not parse is refused and the stored one stays
			Assert.Equal(ErrorCodes.InvalidArgument, (await rules.SaveTableAsync(s_staff, "{\"kinds\":{\"smoke\":{}}}")).Code);
			Assert.Equal("startup", (await rules.TableAsync())!.UpdatedBy);
			var strict = new TextDecisionTable { Kinds = new Dictionary<string, TextKindDecisions> { [TextKinds.Chat] = new() { Cells = TextDecisionTable.Cells((TextWordClasses.FlagWords, TextOutcomes.Block)), Message = "Be kind" } } };
			Assert.True((await rules.SaveTableAsync(s_staff, TextDecisionTable.Serialize(strict))).Ok);
			Assert.Equal("Be kind", rules.Current.Check(TextKinds.Chat, "you zorblax").Message);
			Assert.Equal("Curator", (await rules.TableAsync())!.UpdatedBy);

			// another copy of the service takes the change on its next reload
			TextRuleService other = Rules(probe);
			Assert.Equal(TextOutcomes.Allow, other.Current.Check(TextKinds.Chat, "you zorblax").Outcome);
			await other.ReloadAsync();
			Assert.Equal(TextOutcomes.Block, other.Current.Check(TextKinds.Chat, "you zorblax").Outcome);

			Assert.True((await rules.RemoveTermAsync(s_staff, added.Data!.ID)).Ok);
			Assert.Equal(TextOutcomes.Allow, Outcome("you zorblax"));
			Assert.Equal(ErrorCodes.NotFound, (await rules.RemoveTermAsync(s_staff, added.Data!.ID)).Code);

			Assert.Equal([TextRuleAudit.Seed, TextRuleAudit.TermAdd, TextRuleAudit.TermUpdate, TextRuleAudit.ExceptionAdd, TextRuleAudit.ExceptionRemove, TextRuleAudit.TableUpdate, TextRuleAudit.TermRemove], await Audit(probe));
		}

		private static TextRuleService Rules(ProbeDatabase probe) => new(new ProbeFactory(probe), new TextRuleRepository(ProbeServices.Audit), ProbeServices.Broadcasts, new GenOnlineService.Rules.RuleTextEvents(ProbeServices.RuleEvents));
	}
}
