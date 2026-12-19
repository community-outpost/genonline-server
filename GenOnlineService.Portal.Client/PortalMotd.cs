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

namespace GenOnlineService.Portal.Client
{
	public enum PortalMotdTheme
	{
		ZeroHour,
		Generals
	}

	public enum PortalMotdProblem
	{
		// A backslash followed by more than 8 characters that are no colour code: the game shows the line as written
		InvalidCode,
		// The line is a backslash and at most 8 characters: the game shows it as it is, backslash included
		CodeWithoutText,
		// A bracket tag the game does not know, so it shows the tag as written
		UnknownTag,
		// A colour, link or bold tag that is still open at the end of the line
		UnclosedTag,
		// An image line after the fourth: the game shows it as written
		ExtraImage,
		// A second link with a web address on one line: a click in the game opens only the first
		ExtraLink
	}

	public enum PortalMotdAlign
	{
		Left,
		Center,
		Right
	}

	// A null colour means the colour of the row
	public sealed record PortalMotdRun(string Text, string? Color, bool Bold);

	// ImageId is set on a row that is exactly [img=<32 lowercase hex>], within the first 4 of the message
	// Align is where the row sits: an image line names it with " left", " center" or " right" before its bracket and sits in the middle without one,
	// a text line starts with [left], [center] or [right] and sits at the left without one. LinkUrl is the web address a click on the row opens in the game
	public sealed record PortalMotdRow(string Color, bool Heading, IReadOnlyList<PortalMotdRun> Runs, IReadOnlyList<PortalMotdProblem> Problems, string? ImageId = null,
		PortalMotdAlign Align = PortalMotdAlign.Left, string? LinkUrl = null);

	// The markup as the game client reads it: {0} is the players online, lines are trimmed, an empty line is a blank row,
	// a leading double backslash shows one, a backslash plus more than 8 characters takes 8 as the ARGB colour, "# " starts a heading,
	// [c=role], [c=#RRGGBB], [b] and [link] nest on a stack of at most 8 and never span lines, "[[" shows one bracket
	// [link=<web address>] and a [link] whose text is a web address open that address on a click, the first of a line only.
	// A line that starts with [left], [center] or [right] sits there, a matching closing tag may end it, and it comes before "# " or a colour code.
	public static class PortalMotd
	{
		private const int MaximumDepth = 8;

		private const int MaximumUrlLength = 512;

		private static readonly (string Open, string Close, PortalMotdAlign Align)[] s_sides =
		[
			("[left]", "[/left]", PortalMotdAlign.Left),
			("[center]", "[/center]", PortalMotdAlign.Center),
			("[right]", "[/right]", PortalMotdAlign.Right)
		];

		// The side tag a line starts with, case ignored as the game does, or null
		private static (string Open, string Close, PortalMotdAlign Align)? SideOf(string line)
		{
			foreach ((string Open, string Close, PortalMotdAlign Align) side in s_sides)
			{
				if (line.StartsWith(side.Open, StringComparison.OrdinalIgnoreCase))
				{
					return side;
				}
			}
			return null;
		}

		// The line without its side tags and the side it names, the left without one
		private static (string Body, PortalMotdAlign Align) TakeSide(string line)
		{
			if (SideOf(line) is not { } side)
			{
				return (line, PortalMotdAlign.Left);
			}
			int end = line.Length;
			if (end - side.Open.Length >= side.Close.Length && line.EndsWith(side.Close, StringComparison.OrdinalIgnoreCase))
			{
				end -= side.Close.Length;
			}
			return (line[side.Open.Length..end].Trim(), side.Align);
		}

		private static bool IsImageLine(string line, out string id, out PortalMotdAlign align)
		{
			id = "";
			align = PortalMotdAlign.Center;
			PortalMotdAlign? named = line.Length < 38 ? null : line[37..] switch
			{
				"]" or " center]" => PortalMotdAlign.Center,
				" left]" => PortalMotdAlign.Left,
				" right]" => PortalMotdAlign.Right,
				_ => null
			};
			if (named == null || !line.StartsWith("[img=", StringComparison.Ordinal) || !line[5..37].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
			{
				return false;
			}
			id = line[5..37];
			align = named.Value;
			return true;
		}

		// The image line the toolbar inserts, with no option for the middle
		public static string ImageLine(string id, PortalMotdAlign align) => align switch
		{
			PortalMotdAlign.Left => $"[img={id} left]",
			PortalMotdAlign.Right => $"[img={id} right]",
			_ => $"[img={id}]"
		};

		// Wraps the selection in a link to the address, or inserts the address as a link at the cursor
		public static (string Text, int Start, int End) Link(string text, int start, int end, string url)
			=> start == end
				? (text.Insert(start, $"[link]{url}[/link]"), start + 6, start + 6 + url.Length)
				: Wrap(text, start, end, $"[link={url}]", "[/link]");

		// Puts every line the selection touches at one side: a text line gets the side tag, the left none, and an image line its option.
		// Blank lines stay as they are, and the selection grows to the whole lines.
		public static (string Text, int Start, int End) Align(string text, int start, int end, PortalMotdAlign align)
		{
			int first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
			int last = text.IndexOf('\n', end > start && text[end - 1] == '\n' ? end - 1 : end);
			if (last < 0)
			{
				last = text.Length;
			}
			string[] lines = text[first..last].Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string bare = lines[i].TrimEnd('\r');
				string ending = lines[i][bare.Length..];
				string trimmed = bare.Trim();
				if (trimmed.Length == 0)
				{
					continue;
				}
				if (IsImageLine(trimmed, out string id, out _))
				{
					lines[i] = ImageLine(id, align) + ending;
					continue;
				}
				(string body, _) = TakeSide(trimmed);
				lines[i] = align switch
				{
					PortalMotdAlign.Center => "[center]" + body,
					PortalMotdAlign.Right => "[right]" + body,
					_ => body
				} + ending;
			}
			string joined = String.Join('\n', lines);
			return (text[..first] + joined + text[last..], first, first + joined.Length);
		}

		// MotdImages.MaximumPerMotd on the host
		public const int MaximumImages = 4;

		private const char Backslash = (char)92;

		private const string White = "#FFFFFF";

		private static readonly Dictionary<string, (string ZeroHour, string Generals)> s_roles = new(StringComparer.Ordinal)
		{
			["text"] = ("#FFFFFF", "#FFFFFF"),
			["muted"] = ("#C0C0C0", "#C0C0C0"),
			["dim"] = ("#8589C5", "#A08A6E"),
			["notice"] = ("#FFC20F", "#FFBF00"),
			["error"] = ("#FF5E5E", "#FF5E5E"),
			["success"] = ("#5FD38A", "#5FD38A"),
			["admin"] = ("#00A2E8", "#00A2E8"),
			["mention"] = ("#FF8800", "#FF8800"),
			["link"] = ("#7D86FF", "#E8AB30")
		};

		public static IEnumerable<string> Roles => s_roles.Keys;

		public static string RoleColor(string role, PortalMotdTheme theme)
			=> theme == PortalMotdTheme.Generals ? s_roles[role].Generals : s_roles[role].ZeroHour;

		// GenOnlineMotdLinkUrl in the game: https, at most 512 printable ASCII characters, nothing that needs quoting, a host and no user name
		public static bool IsLinkUrl(string url)
		{
			if (url.Length <= 8 || url.Length > MaximumUrlLength || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			bool inHost = true;
			int hostLength = 0;
			foreach (char c in url.AsSpan(8))
			{
				if (c < '!' || c > '~' || "\"<>\\^`{|}[]".Contains(c))
				{
					return false;
				}
				if (c is '/' or '?' or '#')
				{
					inHost = false;
				}
				else if (inHost && c == '@')
				{
					return false;
				}
				else if (inHost)
				{
					hostLength++;
				}
			}
			return hostLength > 0;
		}

		// String.Format as ConfigSources.FormatMotd runs it, the template kept when it is no format string
		public static string Fill(string template, int playersOnline)
		{
			try
			{
				return String.Format(CultureInfo.InvariantCulture, template, playersOnline);
			}
			catch (FormatException)
			{
				return template;
			}
		}

		// Wraps the selection in a tag pair, line by line because tags never span lines. A selection the same pair already wraps loses it.
		// A heading keeps its "# " outside the tag and blank and image lines stay as they are.
		public static (string Text, int Start, int End) Wrap(string text, int start, int end, string open, string close)
		{
			if (start >= open.Length && end + close.Length <= text.Length
				&& text.AsSpan(start - open.Length, open.Length).SequenceEqual(open) && text.AsSpan(end, close.Length).SequenceEqual(close))
			{
				return (text.Remove(end, close.Length).Remove(start - open.Length, open.Length), start - open.Length, end - open.Length);
			}
			if (end - start >= open.Length + close.Length && text.AsSpan(start, open.Length).SequenceEqual(open) && text.AsSpan(end - close.Length, close.Length).SequenceEqual(close))
			{
				return (text.Remove(end - close.Length, close.Length).Remove(start, open.Length), start, end - open.Length - close.Length);
			}
			if (start == end)
			{
				return (text.Insert(start, open + close), start + open.Length, start + open.Length);
			}

			var wrapped = new StringBuilder();
			string[] lines = text[start..end].Split('\n');
			int innerStart = -1;
			int innerEnd = -1;
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				string ending;
				bool atLineStart = i > 0 || start == 0 || text[start - 1] == '\n';
				string bare = line.TrimEnd('\r');
				// A side tag stays at the start of the line and its closing tag at the end, the "# " of a heading after it
				var side = atLineStart ? SideOf(bare) : null;
				int from = side?.Open.Length ?? 0;
				if (atLineStart && bare.AsSpan(from).StartsWith("# ", StringComparison.Ordinal))
				{
					from += 2;
				}
				if (side is { } named && bare.Length - from >= named.Close.Length && bare.EndsWith(named.Close, StringComparison.OrdinalIgnoreCase))
				{
					line = bare[..^named.Close.Length] + line[bare.Length..];
					ending = bare[^named.Close.Length..];
					bare = bare[..^named.Close.Length];
				}
				else
				{
					ending = "";
				}
				if (i > 0)
				{
					wrapped.Append('\n');
				}
				if (bare.Trim().Length == 0 || from == bare.Length || bare.Trim().StartsWith("[img=", StringComparison.Ordinal))
				{
					wrapped.Append(line, 0, bare.Length).Append(ending).Append(line, bare.Length, line.Length - bare.Length);
					continue;
				}
				wrapped.Append(line, 0, from).Append(open);
				innerStart = start + wrapped.Length;
				wrapped.Append(bare, from, bare.Length - from);
				innerEnd = start + wrapped.Length;
				wrapped.Append(close).Append(ending).Append(line, bare.Length, line.Length - bare.Length);
			}
			// One line keeps the selection inside the new tags, so another colour lands inside and wins
			return lines.Length == 1 && innerStart >= 0
				? (text[..start] + wrapped + text[end..], innerStart, innerEnd)
				: (text[..start] + wrapped + text[end..], start, start + wrapped.Length);
		}

		public static IReadOnlyList<PortalMotdRow> Parse(string? motd, int playersOnline, PortalMotdTheme theme = PortalMotdTheme.ZeroHour)
		{
			var rows = new List<PortalMotdRow>();
			if (String.IsNullOrEmpty(motd))
			{
				return rows;
			}
			// The game strips the private-use characters U+E000 to U+E1FF from the text
			string text = String.Concat(Fill(motd, playersOnline).Where(c => c < '' || c > ''));
			int images = 0;
			foreach (string raw in text.Split('\n'))
			{
				rows.Add(ParseLine(raw, theme, ref images));
			}
			return rows;
		}

		private static PortalMotdRow ParseLine(string raw, PortalMotdTheme theme, ref int images)
		{
			string line = raw.TrimEnd('\r').Trim();
			if (IsImageLine(line, out string id, out PortalMotdAlign imageAlign))
			{
				if (++images <= MaximumImages)
				{
					return new PortalMotdRow(White, false, [], [], id, imageAlign);
				}
				return new PortalMotdRow(White, false, [new PortalMotdRun(line, null, false)], [PortalMotdProblem.ExtraImage]);
			}
			var problems = new List<PortalMotdProblem>();
			(line, PortalMotdAlign side) = TakeSide(line);
			string color = White;
			bool heading = false;
			string body = line;
			if (line.Length > 1 && line[0] == Backslash && (line[1] == Backslash || line[1] == '#'))
			{
				body = line[1..];
			}
			else if (line.Length > 0 && line[0] == Backslash)
			{
				if (line.Length <= 9)
				{
					problems.Add(PortalMotdProblem.CodeWithoutText);
				}
				else
				{
					string code = line.Substring(1, 8);
					if (!code.All(Uri.IsHexDigit))
					{
						problems.Add(PortalMotdProblem.InvalidCode);
						IReadOnlyList<PortalMotdRun> asWritten = ParseRuns(line, heading, theme, problems, out string? asWrittenUrl);
						return new PortalMotdRow(color, heading, asWritten, problems, Align: side, LinkUrl: asWrittenUrl);
					}
					color = $"rgb({Byte(code, 2)} {Byte(code, 4)} {Byte(code, 6)} / {(Byte(code, 0) / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
					body = line[9..];
				}
			}
			else if (line.StartsWith("# ", StringComparison.Ordinal))
			{
				heading = true;
				color = RoleColor("notice", theme);
				body = line[2..];
			}
			IReadOnlyList<PortalMotdRun> runs = ParseRuns(body, heading, theme, problems, out string? url);
			return new PortalMotdRow(color, heading, runs, problems, Align: side, LinkUrl: url);
		}

		private static List<PortalMotdRun> ParseRuns(string body, bool heading, PortalMotdTheme theme, List<PortalMotdProblem> problems, out string? url)
		{
			var runs = new List<PortalMotdRun>();
			// LinkStart is where the shown text of a [link] without an address starts, -1 for any other tag
			var colors = new List<(bool Link, string Color, int LinkStart)>();
			var text = new StringBuilder();
			var shown = new StringBuilder();
			bool bold = false;
			string? firstUrl = null;

			void Offer(string address)
			{
				if (firstUrl == null)
				{
					firstUrl = address;
				}
				else if (!problems.Contains(PortalMotdProblem.ExtraLink))
				{
					problems.Add(PortalMotdProblem.ExtraLink);
				}
			}

			void Flush()
			{
				if (text.Length == 0)
				{
					return;
				}
				string? color = colors.Count > 0 ? colors[^1].Color : null;
				bool isBold = bold || heading;
				if (runs.Count > 0 && runs[^1].Color == color && runs[^1].Bold == isBold)
				{
					runs[^1] = runs[^1] with { Text = runs[^1].Text + text };
				}
				else
				{
					runs.Add(new PortalMotdRun(text.ToString(), color, isBold));
				}
				text.Clear();
			}

			bool Push(bool link, string color, bool opensText = false)
			{
				if (colors.Count >= MaximumDepth)
				{
					return false;
				}
				Flush();
				colors.Add((link, color, opensText ? shown.Length : -1));
				return true;
			}

			bool Pop(bool link)
			{
				if (colors.Count == 0 || colors[^1].Link != link)
				{
					return false;
				}
				Flush();
				int start = colors[^1].LinkStart;
				colors.RemoveAt(colors.Count - 1);
				if (start >= 0 && IsLinkUrl(shown.ToString(start, shown.Length - start)))
				{
					Offer(shown.ToString(start, shown.Length - start));
				}
				return true;
			}

			bool Apply(string tag)
			{
				if (tag.Length > 5 && tag.StartsWith("link=", StringComparison.OrdinalIgnoreCase))
				{
					string address = tag[5..];
					if (!IsLinkUrl(address) || !Push(true, RoleColor("link", theme)))
					{
						return false;
					}
					Offer(address);
					return true;
				}
				string lower = tag.ToLowerInvariant();
				switch (lower)
				{
					case "b":
						if (bold)
						{
							return false;
						}
						Flush();
						bold = true;
						return true;
					case "/b":
						if (!bold)
						{
							return false;
						}
						Flush();
						bold = false;
						return true;
					case "link":
						return Push(true, RoleColor("link", theme), true);
					case "/link":
						return Pop(true);
					case "/c":
						return Pop(false);
				}
				if (!lower.StartsWith("c=", StringComparison.Ordinal))
				{
					return false;
				}
				string value = lower[2..];
				if (s_roles.ContainsKey(value))
				{
					return Push(false, RoleColor(value, theme));
				}
				return value.Length == 7 && value[0] == '#' && value[1..].All(Uri.IsHexDigit) && Push(false, value.ToUpperInvariant());
			}

			for (int i = 0; i < body.Length;)
			{
				if (body[i] != '[')
				{
					shown.Append(body[i]);
					text.Append(body[i++]);
					continue;
				}
				if (i + 1 < body.Length && body[i + 1] == '[')
				{
					shown.Append('[');
					text.Append('[');
					i += 2;
					continue;
				}
				int end = body.IndexOf(']', i + 1);
				if (end < 0 || !Apply(body[(i + 1)..end]))
				{
					shown.Append('[');
					text.Append('[');
					i++;
					if (!problems.Contains(PortalMotdProblem.UnknownTag))
					{
						problems.Add(PortalMotdProblem.UnknownTag);
					}
					continue;
				}
				i = end + 1;
			}
			Flush();
			if (colors.Count > 0 || bold)
			{
				problems.Add(PortalMotdProblem.UnclosedTag);
			}
			url = firstUrl;
			return runs;
		}

		// Two hex digits of a colour code that IsHexDigit already accepted
		private static byte Byte(string code, int at)
		{
			int value = 0;
			for (int i = at; i < at + 2; i++)
			{
				int digit = HexValue(code[i]);
				if (digit < 0)
				{
					break;
				}
				value = value * 16 + digit;
			}
			return (byte)value;
		}

		private static int HexValue(char c) => c switch
		{
			>= '0' and <= '9' => c - '0',
			>= 'a' and <= 'f' => c - 'a' + 10,
			>= 'A' and <= 'F' => c - 'A' + 10,
			_ => -1
		};
	}
}
