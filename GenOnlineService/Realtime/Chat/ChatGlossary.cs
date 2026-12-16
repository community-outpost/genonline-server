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

using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GenOnlineService.Realtime
{
	// The chat slang and game terms a translator mangles, which stay as written and never count as text to translate
	public static partial class ChatGlossary
	{
		public static readonly IReadOnlySet<string> Terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"gg", "ggs", "ggwp", "wp", "gl", "hf", "glhf", "gj", "afk", "brb", "bbl", "ty", "thx", "tyvm", "np", "nvm", "lol", "lmao", "rofl", "omg", "wtf",
			"idk", "imo", "ez", "rekt", "noob", "n00b", "pls", "plz", "rdy", "re", "bg", "ns", "nt", "ffs", "ffa", "ok", "kk", "xd", "haha", "hehe",
			"1v1", "2v2", "3v3", "4v4", "5v5", "6v6",
			"USA", "GLA", "China", "SCUD", "dozer", "dozers", "overlord", "overlords", "humvee", "humvees", "quad", "quads", "gattling", "gatt", "gatts",
			"technical", "technicals", "paladin", "paladins", "crusader", "crusaders", "tomahawk", "tomahawks", "raptor", "raptors", "aurora", "auroras",
			"comanche", "comanches", "chinook", "chinooks", "helix", "MiG", "MiGs", "nuke", "nukes", "EMP", "rpg", "rpgs", "jarmen", "kell", "burton",
			"lotus", "pathfinder", "pathfinders", "ranger", "rangers", "toxin", "toxins", "demo", "stealth", "tunnel", "tunnels", "supply", "arty",
			"inferno", "nuker", "tox", "sw", "superweapon", "superweapons", "particle", "rush", "rushing", "spam", "micro", "macro", "lag", "ping",
			"desync", "mismatch", "cheater", "maphack", "obs", "replay", "quickmatch", "Zero", "Hour", "Generals", "GenOnline",
		};

		// A link, a mention, or a run of letters, digits and apostrophes
		[GeneratedRegex(@"https?://\S+|www\.\S+|@[\p{L}\p{N}_\-\.]+|[\p{L}\p{N}_']+", RegexOptions.CultureInvariant)]
		private static partial Regex Token();

		[GeneratedRegex(@"</?span[^>]*>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
		private static partial Regex Span();

		private static bool IsKept(string token) =>
			token.StartsWith('@') || token.StartsWith("http", StringComparison.OrdinalIgnoreCase) || token.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || Terms.Contains(token);

		// The words left for the translator: no links, mentions, glossary terms or numbers
		public static string Core(string text)
		{
			IEnumerable<string> words = Token().Matches(text).Select(m => m.Value).Where(t => !IsKept(t) && t.Any(Char.IsLetter));
			return String.Join(' ', words);
		}

		// A line needs three letters outside the glossary, or two in a script other than Latin, where a word can be that short
		public static bool WorthTranslating(string text)
		{
			string core = Core(text);
			int letters = core.Count(Char.IsLetter);
			int other = core.Count(c => Char.IsLetter(c) && c > 'ɏ');
			return letters >= 3 || other >= 2;
		}

		public static bool HasKeptTokens(string text) => Token().Matches(text).Any(m => IsKept(m.Value));

		// Only the three characters HTML reserves are escaped, as a translator must still read every letter as itself
		private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

		// The line as HTML with every kept token in a span both translators leave alone: Azure reads the class, LibreTranslate the attribute
		public static string Protect(string text)
		{
			StringBuilder html = new();
			int at = 0;
			foreach (System.Text.RegularExpressions.Match match in Token().Matches(text))
			{
				html.Append(Escape(text[at..match.Index]));
				string encoded = Escape(match.Value);
				html.Append(IsKept(match.Value) ? "<span class=\"notranslate\" translate=\"no\">" + encoded + "</span>" : encoded);
				at = match.Index + match.Length;
			}
			html.Append(Escape(text[at..]));
			return html.ToString();
		}

		public static string Unprotect(string html) => WebUtility.HtmlDecode(Span().Replace(html, ""));
	}
}
