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
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GenOnlineService.Portal.Client
{
	// The wording and the arithmetic of the game config page, kept out of the markup so tests can read it
	public static class PortalConfig
	{
		public const string ScopeGame = "client";
		public const string ScopeService = "service";

		// These limits mirror FlagRules on the host
		public const int MaximumKeyLength = 128;
		public const int MaximumLabelLength = 80;
		public const int MaximumDescriptionLength = 500;
		public const int MaximumGroupLength = 64;
		public const int MaximumUnitLength = 16;
		public const int MaximumRules = 20;
		public const int MaximumComment = 500;

		private static readonly Regex s_key = new("^[a-z][a-z0-9_]*(\\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant);

		public static bool IsValidKey(string? key) => key != null && key.Length <= MaximumKeyLength && s_key.IsMatch(key) && key != "draft" && key != "revisions";

		// The units the new setting form offers: what the flag stores, and what staff read
		public static readonly IReadOnlyList<(string Value, string Label)> Units =
		[
			("", "None"),
			("ms", "Milliseconds"),
			("seconds", "Seconds"),
			("frames", "Frames"),
			("%", "Percent"),
			("bytes", "Bytes")
		];

		// The game reads the keys under client., which the service sends grouped by their path
		public static string SuggestKey(string scope, string? group, string? name, string? unit)
		{
			List<string> groupWords = Words(group?.Replace("/", " / ", StringComparison.Ordinal));
			var path = new List<string>();
			var segment = new List<string>();
			foreach (string word in groupWords)
			{
				if (word == "/")
				{
					if (segment.Count > 0)
					{
						path.Add(String.Join('_', segment));
						segment.Clear();
					}
					continue;
				}
				segment.Add(word);
			}
			if (segment.Count > 0)
			{
				path.Add(String.Join('_', segment));
			}

			// "Input delay ceiling" in the group "Input delay" is client.input_delay.ceiling
			List<string> nameWords = Words(name).Where(w => w != "/").ToList();
			var flat = groupWords.Where(w => w != "/").ToList();
			int shared = 0;
			while (shared < flat.Count && shared < nameWords.Count - 1 && nameWords[shared] == flat[shared])
			{
				shared++;
			}
			if (shared != flat.Count)
			{
				shared = 0;
			}
			string leaf = String.Join('_', nameWords.Skip(shared));
			string? suffix = unit switch
			{
				"ms" => "ms",
				"seconds" => "seconds",
				"%" => "percent",
				"frames" => "frames",
				"bytes" => "bytes",
				_ => null
			};
			if (leaf.Length > 0 && suffix != null && !leaf.EndsWith("_" + suffix, StringComparison.Ordinal))
			{
				leaf += "_" + suffix;
			}

			var parts = new List<string>();
			if (scope == ScopeGame)
			{
				parts.Add("client");
			}
			parts.AddRange(path);
			if (leaf.Length > 0)
			{
				parts.Add(leaf);
			}
			string key = String.Join('.', parts);

			// a key starts with a letter, so a group or a name that starts with a digit gets one in front
			return key.Length > 0 && !Char.IsAsciiLetterLower(key[0]) ? "x" + key : key;
		}

		private static List<string> Words(string? text)
		{
			var words = new List<string>();
			if (String.IsNullOrWhiteSpace(text))
			{
				return words;
			}
			var current = new StringBuilder();
			foreach (char c in text.Normalize(NormalizationForm.FormD))
			{
				if (Char.IsAsciiLetterOrDigit(c))
				{
					current.Append(Char.ToLowerInvariant(c));
				}
				else if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
				{
					continue;
				}
				else
				{
					if (current.Length > 0)
					{
						words.Add(current.ToString());
						current.Clear();
					}
					if (c == '/')
					{
						words.Add("/");
					}
				}
			}
			if (current.Length > 0)
			{
				words.Add(current.ToString());
			}
			return words;
		}

		// "original=Original, fixed=Fixed", or "original, fixed" with the value as its label
		public static bool TryParseChoices(string? text, out List<PortalFlagChoice> choices, out string? problem)
		{
			choices = new List<PortalFlagChoice>();
			problem = null;
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (string part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				int equals = part.IndexOf('=', StringComparison.Ordinal);
				string value = (equals < 0 ? part : part[..equals]).Trim();
				string label = (equals < 0 ? "" : part[(equals + 1)..]).Trim();
				if (value.Length == 0)
				{
					problem = "Each choice needs a value before its =.";
					return false;
				}
				if (label.Length == 0)
				{
					label = Char.ToUpperInvariant(value[0]) + value[1..];
				}
				if (label.Length > MaximumLabelLength)
				{
					problem = $"A choice label is at most {MaximumLabelLength} characters.";
					return false;
				}
				if (!seen.Add(value))
				{
					problem = $"The choice {value} is there twice.";
					return false;
				}
				choices.Add(new PortalFlagChoice { Value = JsonSerializer.SerializeToElement(value), Label = label });
			}
			if (choices.Count == 0)
			{
				problem = "Enter at least one choice.";
				return false;
			}
			return true;
		}

		// The group of the per-match gameplay fixes: every player in a match gets the host's, so a targeting rule decides the matches a player hosts
		public const string GameplayFixesGroup = "gameplay_fixes";

		public static bool IsGameplayFixes(string? group) => group != null && GroupKey(group) == GameplayFixesGroup;

		// "gameplay_fixes" and "Gameplay fixes" are one group
		private static string GroupKey(string group) => String.Join('_', Words(group).Where(w => w != "/"));

		// A group named by its key reads as words, so "gameplay_fixes" shows as "Gameplay fixes"
		public static string GroupTitle(string group)
		{
			if (group.Length == 0 || group.Contains(' ', StringComparison.Ordinal) || !group.Contains('_', StringComparison.Ordinal))
			{
				return group;
			}
			string text = group.Replace('_', ' ');
			return Char.ToUpperInvariant(text[0]) + text[1..];
		}

		public static string? GroupNote(string group) => IsGameplayFixes(group) ? "Every player in a match gets the fixes of the host, so a targeting rule decides the matches a player hosts." : null;

		public static string ScopeText(string scope) => scope == ScopeService ? "The service only" : "The game";

		public static string KindText(string type) => type switch
		{
			"bool" => "On or off",
			"int" => "Whole number",
			"number" => "Number",
			"choice" => "Choice",
			_ => "Text"
		};

		// "1 to 30 ms", "at most 64 characters", or null when the setting has no limit
		public static string? RangeText(PortalFlag flag)
		{
			string unit = flag.Unit == null ? "" : " " + flag.Unit;
			if (flag.Type == "string")
			{
				return flag.Max is double longest ? $"At most {Number(longest)} characters" : null;
			}
			if (flag.Type != "int" && flag.Type != "number")
			{
				return null;
			}
			if (flag.Min is double min && flag.Max is double max)
			{
				return $"{Number(min)} to {Number(max)}{unit}";
			}
			if (flag.Min is double low)
			{
				return $"At least {Number(low)}{unit}";
			}
			if (flag.Max is double high)
			{
				return $"At most {Number(high)}{unit}";
			}
			return null;
		}

		public static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);

		// "When the role is caster or admin", the start of the sentence a targeting rule reads as
		public static string RuleCondition(PortalFlagRule rule)
		{
			IReadOnlyList<string> values = rule.Values ?? [];
			return rule.Kind switch
			{
				"role" => "When the player holds the role " + OneOf(values),
				"client" => "When the game client is " + OneOf(values),
				"country" => "When the player is from " + OneOf(values),
				"percentage" => $"For {rule.Percent}% of the other players",
				_ => "When " + rule.Kind
			};
		}

		public static string RuleSentence(PortalFlag flag, PortalFlagRule rule) => RuleCondition(rule) + ", use " + PortalFlagText.Display(flag, rule.Value);

		private static string OneOf(IReadOnlyList<string> values) => values.Count switch
		{
			0 => "(none given)",
			1 => values[0],
			_ => String.Join(", ", values.Take(values.Count - 1)) + " or " + values[^1]
		};

		public static string RuleKindText(string kind) => kind switch
		{
			"role" => "Role",
			"client" => "Game client",
			"country" => "Country",
			"percentage" => "Share of players",
			_ => kind
		};

		public static string RuleValuesHint(string kind) => kind switch
		{
			"role" => "Role names, comma separated: caster, moderator, admin, owner",
			"client" => "Client ids, comma separated",
			"country" => "Two-letter country codes, comma separated: NL, DE",
			_ => ""
		};
	}

	// Works out what one player gets the way the service does, where the first matching rule decides and a last percentage rule takes a steady share of the rest
	public sealed record PortalFlagPreviewResult(JsonElement Value, int? Rule, PortalFlagRule? Share);

	public static class PortalFlagPreview
	{
		public static PortalFlagPreviewResult Evaluate(PortalFlag flag, IReadOnlyCollection<string> roles, string? client, string? country)
		{
			var held = new HashSet<string>(roles.Select(r => r.Trim()).Where(r => r.Length > 0), StringComparer.Ordinal);
			string? clientID = String.IsNullOrWhiteSpace(client) ? null : client.Trim();
			string? countryCode = String.IsNullOrWhiteSpace(country) ? null : country.Trim().ToUpperInvariant();
			for (int i = 0; i < flag.Rules.Count; i++)
			{
				PortalFlagRule rule = flag.Rules[i];
				IReadOnlyList<string> values = rule.Values ?? [];
				bool match = rule.Kind switch
				{
					"role" => values.Any(held.Contains),
					"client" => clientID != null && values.Contains(clientID, StringComparer.Ordinal),
					"country" => countryCode != null && values.Contains(countryCode, StringComparer.Ordinal),
					_ => false
				};
				if (match)
				{
					return new PortalFlagPreviewResult(rule.Value, i, null);
				}
				if (rule.Kind == "percentage")
				{
					return new PortalFlagPreviewResult(flag.Value, null, rule);
				}
			}
			return new PortalFlagPreviewResult(flag.Value, null, null);
		}
	}

	// What the draft holds against the live revision, for the config page and its review
	public static class PortalConfigDraft
	{
		public static PortalFlag? LiveOf(PortalFlagChanges? changes, string key) => changes?.Changes.FirstOrDefault(c => c.Key == key)?.Before;

		public static bool IsChanged(PortalDraftFlag draft) => draft.Status != "unchanged";

		public static string StatusText(string status) => status switch
		{
			"added" => "New, not published",
			"archived" => "Archived, not published",
			_ => "Changed, not published"
		};

		// a new setting the service reads cannot be archived, so it cannot be undone either
		public static bool CanUndo(PortalDraftFlag draft, PortalFlagChanges? changes) => draft.Status switch
		{
			"unchanged" => false,
			"archived" => true,
			"added" => !draft.UsedByService,
			_ => LiveOf(changes, draft.Flag.Key) != null
		};

		public static Task<PortalFlagOutcome<PortalDraftFlag>> UndoAsync(PortalApi api, PortalDraftFlag draft, PortalFlagChanges? changes) => draft.Status switch
		{
			"archived" => api.RestoreFlagAsync(draft.Flag.Key, draft.Version),
			"added" => api.ArchiveFlagAsync(draft.Flag.Key, draft.Version),
			_ => api.SaveFlagAsync(LiveOf(changes, draft.Flag.Key)!, draft.Version)
		};

		// Groups sorted by name, so a group keeps its place whatever changes inside it
		public static IEnumerable<IGrouping<string, PortalDraftFlag>> Groups(IEnumerable<PortalDraftFlag> flags, string? search)
		{
			string term = search?.Trim() ?? "";
			return flags
				.Where(f => term.Length == 0
					|| f.Flag.Label.Contains(term, StringComparison.OrdinalIgnoreCase)
					|| f.Flag.Key.Contains(term, StringComparison.OrdinalIgnoreCase)
					|| (f.Flag.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
					|| f.Flag.Group.Contains(term, StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f.Flag.Label, StringComparer.OrdinalIgnoreCase)
				.GroupBy(f => f.Flag.Group)
				.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
		}

		// "group-input-delay-formula", an id an anchor can point to
		public static string GroupAnchor(string group)
		{
			var text = new StringBuilder("group-");
			bool dash = false;
			foreach (char c in group.ToLowerInvariant())
			{
				if (Char.IsAsciiLetterOrDigit(c))
				{
					text.Append(c);
					dash = false;
				}
				else if (!dash)
				{
					text.Append('-');
					dash = true;
				}
			}
			return text.ToString().TrimEnd('-');
		}
	}
}
