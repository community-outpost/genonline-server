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

using GenOnlineService.Portal.Client;
using GenOnlineService.TextRules;
using System.Text.RegularExpressions;

namespace GenOnlineService.Rest
{
	// Marks words in chat for staff: the listed words of the chat filter at its strictest setting, then a small list of threats, insults, slurs
	// and extremist phrases the filter may not list. The second list only draws attention, it never blocks or reports a line
	public static class StaffChatHits
	{
		private static readonly (string Kind, string Severity, Regex Pattern)[] s_suspected =
		[
			("threat", "medium", Words("i will kill you", "i'll kill you", "ill kill you", "gonna kill you", "kill yourself", "kys", "go die", "hope you die", "i will find you",
				"i'll find you", "know where you live", "dox you", "doxx you", "ddos you", "i will ddos", "rape you", "slit your throat", "burn your house")),
			("insult", "low", Words("fuck you", "fuck off", "fuck your mother", "fuck your mom", "your mother is a whore", "son of a bitch", "son of a whore", "motherfucker",
				"piece of shit", "retard", "retarded", "idiot", "moron", "imbecile", "bitch", "whore", "slut", "bastard", "dickhead", "asshole",
				"cunt", "scum", "subhuman", "braindead", "brain dead", "you dog", "you donkey", "you pig", "you animal", "son of a dog")),
			("slur", "high", Words("nigger", "nigga", "faggot", "fag", "tranny", "kike", "spic", "chink", "paki", "you monkey", "you ape", "camel jockey", "sand nigger",
				"towelhead", "raghead", "wetback", "gook")),
			("extremism", "medium", Words("heil hitler", "sieg heil", "hitler was right", "gas the jews", "kill the jews", "kill all jews", "death to israel", "death to america",
				"join isis", "long live isis", "white power", "1488", "kill all muslims", "kill the infidels", "kafir", "rafidi", "rafida",
				"nawasib", "majus", "zionist pig", "holocaust was fake"))
		];

		// Whole words only, and a phrase may stretch over repeated spaces
		private static Regex Words(params string[] words) => new(
			@"(?<![\p{L}\p{N}])(?:" + String.Join("|", words.OrderByDescending(w => w.Length).Select(w => Regex.Escape(w).Replace("\\ ", @"\s+"))) + @")(?![\p{L}\p{N}])",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

		public static string SeverityOf(string level) => level switch
		{
			TextLevels.Extreme => "high",
			TextLevels.Standard => "medium",
			_ => "low"
		};

		// In order and never overlapping, so a page can cut the text at them. A filter word wins over a suspected phrase
		public static IReadOnlyList<PortalWebChatHit> Of(string? text, TextRuleSet? rules = null)
		{
			if (String.IsNullOrEmpty(text))
			{
				return [];
			}
			rules ??= TextChecks.Current;
			List<PortalWebChatHit> found = [];
			if (rules.Table.Filtering)
			{
				found.AddRange(rules.Find(TextKinds.Chat, text).Hits.Where(h => h.Term.Level != null && !TextCategories.IsNameOnly(h.Term.Category))
					.Select(h => new PortalWebChatHit { Start = h.Start, End = h.End, Kind = PortalWebChatHit.Filter, Severity = SeverityOf(h.Term.Level!), Word = h.Term.Term, Category = h.Term.Category }));
			}
			foreach ((string kind, string severity, Regex pattern) in s_suspected)
			{
				found.AddRange(pattern.Matches(text).Select(m => new PortalWebChatHit { Start = m.Index, End = m.Index + m.Length, Kind = PortalWebChatHit.Suspected, Severity = severity, Word = m.Value, Category = kind }));
			}

			List<PortalWebChatHit> kept = [];
			foreach (PortalWebChatHit hit in found.Where(h => h.Start >= 0 && h.End > h.Start && h.End <= text.Length).OrderBy(h => h.Kind == PortalWebChatHit.Filter ? 0 : 1).ThenByDescending(h => h.End - h.Start))
			{
				if (kept.All(k => hit.End <= k.Start || hit.Start >= k.End))
				{
					kept.Add(hit);
				}
			}
			return kept.OrderBy(h => h.Start).ToList();
		}
	}
}
