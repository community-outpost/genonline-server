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

using System.Globalization;
using System.Reflection;
using System.Text;

namespace GenOnlineService.Names
{
	// The character profile that player names and clan tags share. Every character is a letter or digit that UTS #39 marks Allowed in identifiers, in the
	// Basic Multilingual Plane, in NFC and no combining mark, because the game draws one UTF-16 unit per glyph cell. A name or tag has one script, and Latin
	// may mix with one other allowed script.
	public static class NameProfile
	{
		// Unicode 16.0.0: https://www.unicode.org/Public/security/16.0.0/IdentifierStatus.txt and https://www.unicode.org/Public/16.0.0/ucd/Scripts.txt,
		// embedded unchanged
		public const string IdentifierStatusResource = "GenOnlineService.Resources.IdentifierStatus.txt";
		public const string ScriptsResource = "GenOnlineService.Resources.Scripts.txt";

		// Han, Hiragana, Katakana and Hangul stay off until a client render test shows the game draws them
		public static readonly IReadOnlySet<string> AllowedScripts = new HashSet<string>(StringComparer.Ordinal) { "Latin", "Greek", "Cyrillic", "Armenian", "Georgian" };

		public const string Latin = "Latin";

		// Previously valid username punctuation stays valid.
		private const string NamePunctuation = "-_.'[](){}";

		private const string InnerPunctuation = "-_.@|$%!&+";

		private static readonly Lazy<RangeTable> s_status = new(() => RangeTable.Load(IdentifierStatusResource));
		private static readonly Lazy<RangeTable> s_scripts = new(() => RangeTable.Load(ScriptsResource));

		// shortcut: Script_Extensions is not used, a character counts as its Script value only, so the few shared marks and letters of Script_Extensions
		// are held to their main script. Revisit when a script that needs them is allowed.
		public static string? ScriptOf(char c) => s_scripts.Value.Find(c);

		public static bool IsAllowedLetterOrDigit(char c)
		{
			UnicodeCategory category = Char.GetUnicodeCategory(c);
			bool letterOrDigit = category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
				or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber;
			return letterOrDigit && s_status.Value.Find(c) == "Allowed";
		}

		public static bool IsValidTag(string? tag) =>
			tag != null && tag.Length > 0 && tag.IsNormalized(NormalizationForm.FormC)
			&& IsAllowedLetterOrDigit(tag[0]) && IsAllowedLetterOrDigit(tag[^1])
			&& tag.All(c => IsAllowedLetterOrDigit(c) || InnerPunctuation.Contains(c))
			&& ScriptsAreAllowed(tag);

		// A display name: letters and digits, the punctuation, and inner single spaces
		public static bool IsValidName(string? name)
		{
			if (name == null || name.Length == 0 || !name.IsNormalized(NormalizationForm.FormC))
			{
				return false;
			}

			for (int i = 0; i < name.Length; i++)
			{
				char c = name[i];
				if (c == ' ')
				{
					// inner and single
					if (i == 0 || i == name.Length - 1 || name[i - 1] == ' ')
					{
						return false;
					}
				}
				else if (!IsAllowedLetterOrDigit(c) && !NamePunctuation.Contains(c)
					&& (i == 0 || i == name.Length - 1 || !InnerPunctuation.Contains(c)))
				{
					return false;
				}
			}
			return ScriptsAreAllowed(name);
		}

		// Common and Inherited characters (digits, punctuation) belong to no script of their own
		public static bool ScriptsAreAllowed(string text)
		{
			HashSet<string> scripts = new(StringComparer.Ordinal);
			foreach (char c in text)
			{
				if (!Char.IsLetter(c))
				{
					continue;
				}

				string? script = ScriptOf(c);
				if (script is "Common" or "Inherited")
				{
					continue;
				}
				if (script == null || !AllowedScripts.Contains(script))
				{
					return false;
				}
				scripts.Add(script);
			}
			// UTS #39 moderately restrictive: Latin never mixes with Cyrillic or Greek, whose letters pass for Latin ones
			return scripts.Count <= 1 || (scripts.Count == 2 && scripts.Contains(Latin) && !scripts.Contains("Cyrillic") && !scripts.Contains("Greek"));
		}

		// Sorted, non overlapping ranges of one Unicode data file
		private sealed class RangeTable
		{
			private readonly int[] m_start;
			private readonly int[] m_end;
			private readonly string[] m_value;

			private RangeTable(List<(int Start, int End, string Value)> rows)
			{
				rows.Sort((a, b) => a.Start.CompareTo(b.Start));
				m_start = rows.Select(r => r.Start).ToArray();
				m_end = rows.Select(r => r.End).ToArray();
				m_value = rows.Select(r => r.Value).ToArray();
			}

			public static RangeTable Load(string resource)
			{
				using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource) ?? throw new InvalidOperationException($"Resource {resource} is missing");
				using StreamReader reader = new(stream, Encoding.UTF8);
				List<(int, int, string)> rows = new();
				string? line;
				while ((line = reader.ReadLine()) != null)
				{
					int comment = line.IndexOf('#');
					string data = (comment >= 0 ? line[..comment] : line).Trim();
					if (data.Length == 0)
					{
						continue;
					}

					string[] fields = data.Split(';', StringSplitOptions.TrimEntries);
					string[] range = fields[0].Split("..");
					int start = Int32.Parse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
					int end = range.Length > 1 ? Int32.Parse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : start;
					rows.Add((start, end, fields[1]));
				}
				return new RangeTable(rows);
			}

			public string? Find(int codePoint)
			{
				int index = Array.BinarySearch(m_start, codePoint);
				if (index < 0)
				{
					index = ~index - 1;
				}
				return index >= 0 && codePoint <= m_end[index] ? m_value[index] : null;
			}
		}
	}
}
