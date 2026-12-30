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

using System.Reflection;
using System.Text;

namespace GenOnlineService.TextRules
{
	public sealed record TextCheck(string Kind, string Outcome, string? Rule, IReadOnlyList<TextHit> Hits, IReadOnlyList<TextReading> Readings, TextRuleFacts Facts, string? Message = null);

	// A reload builds a new set and swaps it in whole
	public sealed class TextRuleSet
	{
		private readonly TextMatcher m_names = new();
		private readonly TextMatcher m_text = new();
		private readonly TextMatcher m_arabizi = new();
		private readonly List<TextTermInfo> m_literals = [];

		private readonly Lazy<ChatFilterList> m_chatFilter;
		private readonly Lazy<byte[]> m_chatFilterJson;

		public TextRuleSet(IEnumerable<TextTermInfo> terms, IEnumerable<TextTermInfo> exceptions, string revision, TextDecisionTable? table = null)
		{
			m_chatFilter = new Lazy<ChatFilterList>(() => ChatFilterList.Of(this));
			m_chatFilterJson = new Lazy<byte[]>(() => ChatFilter.ToJson());
			Terms = terms.ToList();
			Exceptions = exceptions.ToList();
			Revision = revision;
			Table = table ?? TextDecisionTable.Defaults;

			foreach (TextTermInfo term in Terms)
			{
				if (term.Match == TextMatchModes.Literal)
				{
					m_literals.Add(term);
					continue;
				}
				bool wholeWord = term.Match == TextMatchModes.Word;
				List<FoldedChar> folded = TextFolding.Fold(term.Term);
				m_names.Add(term, TextFolding.Latin(TextFolding.Words(folded, true), false), wholeWord);
				m_text.Add(term, TextFolding.Latin(TextFolding.Words(folded, false), false), wholeWord);

				if (term.Language == TextLanguages.Arabic && TextFolding.IsArabicText(term.Term))
				{
					string skeleton = TextFolding.ArabicSkeleton(new string(folded.Select(c => c.C).Where(c => !Char.IsWhiteSpace(c)).ToArray()));
					if (skeleton.Length >= 2)
					{
						var runs = skeleton.Select((c, i) => new TextRun(c, 1, 0, 0, i == 0, i == skeleton.Length - 1)).ToList();
						m_arabizi.Add(term, new TextReading(TextFolding.ArabiziReading, runs), wholeWord || skeleton.Length < 3);
					}
				}
			}
			foreach (TextTermInfo exception in Exceptions)
			{
				List<FoldedChar> folded = TextFolding.Fold(exception.Term);
				m_names.Add(exception, TextFolding.Latin(TextFolding.Words(folded, true), false), false);
				m_text.Add(exception, TextFolding.Latin(TextFolding.Words(folded, false), false), false);
			}
			m_names.Build();
			m_text.Build();
			m_arabizi.Build();
		}

		public IReadOnlyList<TextTermInfo> Terms { get; }
		public IReadOnlyList<TextTermInfo> Exceptions { get; }
		public string Revision { get; }
		public TextDecisionTable Table { get; }
		public ChatFilterList ChatFilter => m_chatFilter.Value;
		public byte[] ChatFilterJson => m_chatFilterJson.Value;

		// The player is known for a chat line, a lobby name and a name change, so a block or a flag reaches the automated rules
		public TextCheck Check(string kind, string text, Int64 userID = 0)
		{
			(List<TextHit> distinct, List<TextReading> readings) = Find(kind, text);
			TextRuleFacts facts = TextRuleFacts.Of(kind, distinct);
			TextRuleDecision decision = Table.Decide(facts);
			Rules.RuleTextEvents.Raise(kind, decision, facts, userID);
			return new TextCheck(kind, decision.Outcome, decision.Rule, distinct, readings, facts, decision.Message);
		}

		// The matched words only: decides nothing and tells the automated rules nothing, so staff pages can mark words in text already sent
		public (List<TextHit> Hits, List<TextReading> Readings) Find(string kind, string text)
		{
			bool name = kind == TextKinds.DisplayName;
			List<List<FoldedChar>> words = TextFolding.Words(TextFolding.Fold(text), name);
			TextMatcher matcher = name ? m_names : m_text;

			var readings = new List<TextReading> { TextFolding.Latin(words, false) };
			if (TextFolding.NeedsAlternative(words))
			{
				readings.Add(TextFolding.Latin(words, true));
			}
			var hits = new List<TextHit>();
			string lower = Names.NameKey.LowerRoot(text);
			foreach (TextTermInfo literal in m_literals)
			{
				string word = Names.NameKey.LowerRoot(literal.Term);
				int at = word.Length == 0 ? -1 : lower.IndexOf(word, StringComparison.Ordinal);
				if (at >= 0)
				{
					// lower-casing keeps the length except for a dotted capital I, then the whole text is the span
					bool sameLength = lower.Length == text.Length;
					hits.Add(new TextHit(literal, "literal", sameLength ? at : 0, sameLength ? at + word.Length : text.Length));
				}
			}
			foreach (TextReading reading in readings)
			{
				hits.AddRange(matcher.Find(reading));
			}
			if (TextFolding.Arabizi(words) is TextReading arabizi)
			{
				readings.Add(arabizi);
				hits.AddRange(m_arabizi.Find(arabizi));
			}

			List<TextHit> distinct = hits.DistinctBy(h => (h.Term.ID, h.Term.Term, h.Term.Language, h.Start))
				// the longest match first, so a word and its longer form (sharmota, sharmoota) answer the one typed
				.OrderBy(h => h.Start).ThenByDescending(h => h.End).ThenByDescending(h => h.Term.Term.Length).ToList();
			return (distinct, readings);
		}

		// name.reserved when the rules refuse a chosen display name, null when they allow it
		public Failure? NameRefusal(string name, Int64 userID = 0)
		{
			TextCheck check = Check(TextKinds.DisplayName, name, userID);
			return check.Outcome == TextOutcomes.Block ? TextChecks.Refusal(ErrorCodes.NameReserved, check) : null;
		}

		public Failure? LobbyNameRefusal(string name, Int64 userID = 0)
		{
			TextCheck check = Check(TextKinds.LobbyName, name, userID);
			return check.Outcome == TextOutcomes.Block ? TextChecks.Refusal(ErrorCodes.NameReserved, check) : null;
		}

		// Chat is stored and delivered as written: a block rule refuses it, a filter rule only feeds the client filter list
		public Failure? ChatRefusal(string content, Int64 userID = 0)
		{
			TextCheck check = Check(TextKinds.Chat, content, userID);
			return check.Outcome == TextOutcomes.Block ? TextChecks.Refusal(TextChecks.ChatBlocked, check) : null;
		}
	}

	public static class TextRuleSeeds
	{
		private const string ResourcePrefix = "GenOnlineService.data.textrules.";

		// The seed version: 1 the service's own lists and the plugin's reserved words, 2 the LDNOOBW lists and stricter display name rules,
		// 3 the chat rules that block only extreme and staff words and the German and Russian lists, 4 the decision table in place of the workflows.
		public const int Version = 4;

		// The seed words added after a seed version; a word in more than one list keeps its first entry, so the service's own wins
		public static IReadOnlyList<TextRuleTerm> Terms(int after = 0, Func<string, Stream?>? open = null)
		{
			open ??= Embedded;
			var terms = new List<(TextRuleTerm Term, int Since)>();
			foreach (string language in TextLanguages.All)
			{
				foreach (string[] fields in Lines(language + ".txt", open, !IsOriginal(language)))
				{
					terms.Add((new TextRuleTerm { Term = fields[0], Language = language, Category = fields[1], Severity = fields[2], Match = fields[3], Level = TextLevels.OfCategory(fields[1]), Source = TextRuleSources.Seed }, IsOriginal(language) ? 1 : 3));
				}
			}
			// the plugin's list: a word with anything but letters keeps the plugin's literal rule, as folding would read it otherwise
			foreach (string word in ProfileActions.ReservedNameWords)
			{
				terms.Add((new TextRuleTerm
				{
					Term = word,
					Language = TextLanguages.English,
					Category = word is "admin" or "staff" or "moderator" ? TextCategories.Impersonation : TextCategories.Reserved,
					Severity = TextSeverities.Block,
					Match = word.All(Char.IsLetter) ? TextMatchModes.Anywhere : TextMatchModes.Literal,
					Source = TextRuleSources.Reserved
				}, 1));
			}
			// the LDNOOBW lists (CC BY 4.0, LICENSE-THIRD-PARTY.md), as flag words
			foreach (string language in TextLanguages.All)
			{
				foreach (string[] fields in Lines("ldnoobw-" + language + ".txt", open, !IsOriginal(language)))
				{
					terms.Add((new TextRuleTerm { Term = fields[0], Language = language, Category = fields[1], Severity = fields[2], Match = fields[3], Level = TextLevels.OfCategory(fields[1]), Source = TextRuleSources.Ldnoobw }, IsOriginal(language) ? 2 : 3));
				}
			}
			return terms.DistinctBy(t => (t.Term.Language, t.Term.Term)).Where(t => t.Since > after).Select(t => t.Term).ToList();
		}

		// The seed exceptions added after a seed version; the third field is the version that added one, 1 when left out
		public static IReadOnlyList<TextRuleException> Exceptions(int after = 0) =>
			Lines("exceptions.txt", Embedded, false)
				.Where(f => (f.Length > 2 ? Int32.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture) : 1) > after)
				.Select(f => new TextRuleException { Term = f[0], Language = f[1], Source = TextRuleSources.Seed }).ToList();

		// The German and Russian lists are added when their files are, English and Arabic must be embedded
		private static bool IsOriginal(string language) => language is TextLanguages.English or TextLanguages.Arabic;

		private static Stream? Embedded(string file) => typeof(TextRuleSeeds).Assembly.GetManifestResourceStream(ResourcePrefix + file);

		private static IEnumerable<string[]> Lines(string file, Func<string, Stream?> open, bool optional)
		{
			using Stream? stream = open(file);
			if (stream == null)
			{
				return optional ? [] : throw new InvalidOperationException("The text rules seed " + file + " is not embedded");
			}
			using var reader = new StreamReader(stream, Encoding.UTF8);
			var lines = new List<string[]>();
			while (reader.ReadLine() is string line)
			{
				if (line.Length == 0 || line.StartsWith('#'))
				{
					continue;
				}
				lines.Add(line.Split('\t'));
			}
			return lines;
		}
	}

	// The refusals of the text rules, and the current rules for callers that take no services yet
	public static class TextChecks
	{
		public const string ChatBlocked = "chat.blocked";

		public const string RevisionKey = "text_rules.revision";

		public const string SeedVersionKey = "text_rules.seed_version";

		// shortcut: the clan and name rules are still static, their services take TextRuleService in phase 9
		public static TextRuleSet Current => TextRuleService.Shared?.Current ?? TextRuleService.Defaults;

		public static TextTermInfo Info(TextRuleTerm t) => new TextTermInfo(t.ID, t.Term, t.Language, t.Category, t.Severity, t.Match, false, t.Level ?? TextLevels.OfCategory(t.Category), t.Source);

		public static TextTermInfo Info(TextRuleException e) => new TextTermInfo(e.ID, e.Term, e.Language, String.Empty, String.Empty, TextMatchModes.Anywhere, true);

		public static Failure? NameRefusal(string name, Int64 userID = 0) => Current.NameRefusal(name, userID);

		public const string OtherCategory = "other";
		public const string ExtremeCategory = "extreme";
		public const string CustomCategory = "custom";

		private static readonly string[] s_categoryPriority = [TextCategories.Impersonation, TextCategories.Reserved, TextCategories.Slur, TextCategories.Sexual, TextCategories.Insult, TextCategories.Profanity];

		// The refusal of a text rule, {category, message?}, with the category of the matched words and the staff message of the deciding
		// rule but never the matched word, where name only categories count for display names only and chat has extreme when an extreme
		// word matched and custom for the staff words and rules
		public static Failure Refusal(string code, TextCheck check)
		{
			List<TextTermInfo> terms = check.Hits.Select(h => h.Term).Where(t => check.Kind == TextKinds.DisplayName || !TextCategories.IsNameOnly(t.Category)).ToList();
			if (check.Kind == TextKinds.Chat)
			{
				string chat = terms.Any(t => t.Level == TextLevels.Extreme) ? ExtremeCategory : CustomCategory;
				return Result.Fail(code, check.Message == null ? new { Category = chat } : new { Category = chat, Message = check.Message });
			}
			if (terms.Any(t => t.Severity == TextSeverities.Block))
			{
				terms = terms.Where(t => t.Severity == TextSeverities.Block).ToList();
			}
			string category = s_categoryPriority.FirstOrDefault(c => terms.Any(t => t.Category == c)) ?? OtherCategory;
			return Result.Fail(code, check.Message == null ? new { Category = category } : new { Category = category, Message = check.Message });
		}
	}

	public static class TextRuleAudit
	{
		public const string TargetKind = "text_rules";
		public const string Seed = "text_rules_seed";
		public const string TermAdd = "text_term_add";
		public const string TermUpdate = "text_term_update";
		public const string TermRemove = "text_term_remove";
		public const string ExceptionAdd = "text_exception_add";
		public const string ExceptionRemove = "text_exception_remove";
		public const string TableUpdate = "text_table_update";
	}
}
