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
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GenOnlineService.Portal.Client
{
	// The lines of the open web chat by conversation, oldest first. The stream sends a line again when it was translated or deleted, which replaces the one shown
	public sealed class PortalWebChatFeed
	{
		public const int Cap = 500;

		private readonly Dictionary<string, List<PortalWebChatLine>> m_rooms = [];
		private readonly HashSet<string> m_loaded = [];

		private readonly Dictionary<string, int> m_flagged = [];
		private readonly List<(DateTime At, long Id)> m_passed = [];
		private long? m_event;
		private DateTime? m_heardAt;

		// Removals by line, as a history read from before one can still arrive after it
		private readonly Dictionary<long, PortalWebChatLine> m_removed = [];

		// Every line that came, as a reconnect can bring one again that a full conversation has dropped
		private readonly HashSet<long> m_known = [];

		// A reconnect starts this far back, as the host sends a line again when it changes. The lines known already are only replaced
		public static readonly TimeSpan Overlap = TimeSpan.FromSeconds(25);

		// The newest event the stream has passed
		public long? LastId => m_passed.Count == 0 ? null : m_passed[^1].Id;

		// Where a new stream starts. Before the first event that is the newest line of the last minutes, so a failed first try loses nothing
		public long? ResumeAfter(DateTime utcNow)
		{
			if (m_passed.Count == 0)
			{
				return m_rooms.Values.SelectMany(l => l).Where(l => utcNow - l.Line.CreatedAt < TimeSpan.FromMinutes(5)).Max(l => (long?)l.Id);
			}
			return (m_passed.FindLast(p => utcNow - p.At >= Overlap) is { Id: > 0 } old ? old : m_passed[0]).Id;
		}

		// The seconds since the stream last brought a new line or a sign of life, which a new stream looks back over for removals.
		// The id a stream opens with and the changes of older lines that follow do not count, as the stream can break before the last of them
		public long AwaySeconds(DateTime utcNow)
		{
			m_heardAt ??= utcNow;
			return Math.Max(0, (long)Math.Ceiling((utcNow - m_heardAt.Value).TotalSeconds));
		}

		public IReadOnlyList<PortalWebChatLine> Lines(string conversation) => m_rooms.GetValueOrDefault(conversation) ?? [];

		// True once the history of the conversation was read, after which live lines keep it complete
		public bool IsLoaded(string conversation) => m_loaded.Contains(conversation);

		// False while the host has a newer line of the conversation than the page
		public bool IsCurrent(string conversation, DateTime? lastAt) => lastAt == null || Lines(conversation).Concat(m_removed.Values.Where(l => l.Line.Conversation == conversation)).Any(l => l.Line.CreatedAt >= lastAt);

		// The newest line of the conversation that came, removed ones too, null before the first
		public long? Newest(string conversation) => Lines(conversation).Concat(m_removed.Values.Where(l => l.Line.Conversation == conversation)).Max(l => (long?)l.Id);

		// Counted once after each change, as the page asks for every room at every drawing
		public int Flagged(string conversation)
		{
			if (!m_flagged.TryGetValue(conversation, out int count))
			{
				m_flagged[conversation] = count = Lines(conversation).Count(l => l.Flagged && !l.Line.Deleted);
			}
			return count;
		}

		public void Seed(string conversation, IEnumerable<PortalWebChatLine> lines)
		{
			m_loaded.Add(conversation);
			foreach (PortalWebChatLine line in lines)
			{
				Put(conversation, line);
			}
		}

		// The conversations with held lines, each with its newest held line
		public List<(string Conversation, long Newest)> Held() =>
			m_rooms.Where(r => r.Value.Any(l => l.Held)).Select(r => (r.Key, r.Value.Last(l => l.Held).Id)).ToList();

		// Fills in the held lines that a newer read of the conversation brings with their text, and answers those. A held line up to the newest one asked for
		// that the read leaves out, as its writer is blocked by now, goes away, so the next read reaches the older ones
		public List<PortalWebChatLine> Reveal(string conversation, long newest, PortalWebChatPage page)
		{
			IReadOnlyList<PortalWebChatLine> read = page.Messages;
			HashSet<long> there = read.Select(l => l.Id).ToHashSet();
			long oldest = page.HasMore && read.Count > 0 ? read.Min(l => l.Id) : 0;
			if (m_rooms.TryGetValue(conversation, out List<PortalWebChatLine>? lines) && lines.RemoveAll(l => l.Held && l.Id >= oldest && l.Id <= newest && !there.Contains(l.Id)) > 0)
			{
				m_flagged.Remove(conversation);
			}
			HashSet<long> held = Lines(conversation).Where(l => l.Held).Select(l => l.Id).ToHashSet();
			List<PortalWebChatLine> revealed = read.Where(l => !l.Held && held.Contains(l.Id)).ToList();
			foreach (PortalWebChatLine line in revealed)
			{
				Put(conversation, line);
			}
			return revealed;
		}

		// Adds or replaces a line, true when it was not known. A copy from before a line was translated or deleted can arrive after that news and never takes either away
		public bool Put(string conversation, PortalWebChatLine line)
		{
			if (!m_rooms.TryGetValue(conversation, out List<PortalWebChatLine>? lines))
			{
				m_rooms[conversation] = lines = [];
			}
			m_flagged.Remove(conversation);
			line = line.Line.Deleted ? line : m_removed.GetValueOrDefault(line.Id, line);
			int at = lines.Count;
			while (at > 0 && lines[at - 1].Id > line.Id)
			{
				at--;
			}
			if (at > 0 && lines[at - 1].Id == line.Id)
			{
				PortalWebChatLine known = lines[at - 1];
				if (line.Line.Deleted)
				{
					lines[at - 1] = line;
				}
				// a held copy never takes away a text that came since
				else if (!known.Line.Deleted && !line.Held)
				{
					lines[at - 1] = line.Line.Translation == null && known.Line.Translation != null
						? line with { Line = line.Line with { Translation = known.Line.Translation }, TranslationHits = known.TranslationHits }
						: line;
				}
				return false;
			}
			lines.Insert(at, line);
			return m_known.Add(line.Id);
		}

		// Drops the oldest lines of a long conversation, true when there were any. Never while someone reads back in it
		public bool Trim(string conversation)
		{
			if (!m_rooms.TryGetValue(conversation, out List<PortalWebChatLine>? lines) || lines.Count <= Cap)
			{
				return false;
			}
			lines.RemoveRange(0, lines.Count - Cap);
			m_flagged.Remove(conversation);
			return true;
		}

		// Forgets the lobbies and matches that are over: not listed any more and quiet for a while. Answers which
		public List<string> Forget(IReadOnlySet<string> listed, string? open, DateTime utcNow)
		{
			List<string> over = m_rooms.Where(r => PortalWebChatText.KindOf(r.Key) is PortalWebChatKinds.Lobby or PortalWebChatKinds.Match && r.Key != open && !listed.Contains(r.Key)
				&& (r.Value.Count == 0 || utcNow - r.Value[^1].Line.CreatedAt > TimeSpan.FromMinutes(2))).Select(r => r.Key).ToList();
			foreach (string conversation in over)
			{
				m_rooms.Remove(conversation);
				m_loaded.Remove(conversation);
				m_flagged.Remove(conversation);
			}
			return over;
		}

		// Reads one line of the event stream: a data line holds one chat line, and the resume point moves at the end of an event, so one that was cut off comes again
		public (PortalWebChatLine Line, bool New)? Read(string text, DateTime utcNow)
		{
			if (text.Length == 0)
			{
				if (m_event is long passed && passed > (LastId ?? -1))
				{
					m_passed.Add((utcNow, passed));
					m_passed.RemoveRange(0, Math.Max(0, m_passed.FindLastIndex(p => utcNow - p.At >= Overlap)));
				}
				m_event = null;
				return null;
			}
			if (text.StartsWith(':'))
			{
				m_heardAt = utcNow;
			}
			if (text.StartsWith("id: ", StringComparison.Ordinal) && long.TryParse(text.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out long id))
			{
				m_event = id;
			}
			else if (text.StartsWith("data: ", StringComparison.Ordinal) && JsonSerializer.Deserialize<PortalWebChatLine>(text.AsSpan(6), PortalJson.Options) is PortalWebChatLine line)
			{
				if (line.Id > (LastId ?? -1))
				{
					m_heardAt = utcNow;
				}
				if (line.Line.Deleted)
				{
					m_removed[line.Id] = line;
				}
				// the removal of an old line that is not loaded shows nothing here
				return (line, (!line.Line.Deleted || Lines(line.Line.Conversation).Any(l => l.Id == line.Id)) && Put(line.Line.Conversation, line));
			}
			return null;
		}
	}

	public sealed record PortalWebChatAlert
	{
		public long LineId { get; init; }
		public string Conversation { get; init; } = "";
		public long PlayerId { get; init; }
		public string Player { get; init; } = "";

		// Never stored, as it can be a private message: null once the page was opened again, and empty for a deleted line
		[JsonIgnore]
		public string? Text { get; init; }
		public string Kind { get; init; } = PortalWebChatHit.Filter;
		public string Category { get; init; } = "";
		public string Severity { get; init; } = "low";

		// The severity of the line itself, as the alert keeps the worst one of its repeats. Null in an alert that an earlier version stored
		public string? LineSeverity { get; init; }
		public DateTime At { get; init; }
		public int Times { get; init; } = 1;
		public bool Read { get; init; }
	}

	// The flagged lines seen while the web chat was open, newest first and kept in the browser for a week without their text
	public sealed class PortalWebChatAlerts
	{
		public const int Cap = 200;
		public static readonly TimeSpan Repeat = TimeSpan.FromMinutes(2);
		public static readonly TimeSpan Kept = TimeSpan.FromDays(7);

		private List<PortalWebChatAlert> m_items = [];
		private readonly Dictionary<long, int> m_seen = [];

		public IReadOnlyList<PortalWebChatAlert> Items => m_items;

		// What the filter of the list leaves
		public IEnumerable<PortalWebChatAlert> Listed(PortalWebChatSettings settings) =>
			m_items.Where(a => (settings.AlertKind.Length == 0 || a.Kind == settings.AlertKind) && Rank(a.Severity) >= Rank(settings.AlertSeverity));

		// The number on the bell: unread alerts that pass the filter of the list and the lowest severity to notify for
		public int Unread(PortalWebChatSettings settings) => Listed(settings).Count(a => !a.Read && Rank(a.Severity) >= Rank(settings.Severity));

		public static int Rank(string severity) => severity switch { "high" => 2, "medium" => 1, _ => 0 };

		public static PortalWebChatHit? Worst(PortalWebChatLine line) => line.Hits.Concat(line.TranslationHits).OrderByDescending(h => Rank(h.Severity)).ThenBy(h => h.Kind == PortalWebChatHit.Filter ? 0 : 1).FirstOrDefault();

		public void Load(IEnumerable<PortalWebChatAlert> items, DateTime utcNow)
		{
			m_items = items.Where(a => utcNow - a.At < Kept).OrderByDescending(a => a.At).ThenByDescending(a => Rank(a.Severity)).DistinctBy(a => a.LineId).Take(Cap).ToList();
			foreach (PortalWebChatAlert item in m_items)
			{
				m_seen[item.LineId] = Rank(item.LineSeverity ?? item.Severity);
			}
		}

		// Null for a line without a hit, an own line or a line that alerted before, unless its translation turned out worse. The same player with the same kind of hit in the same room within two minutes counts up instead
		public PortalWebChatAlert? Add(PortalWebChatLine line, long me)
		{
			if (line.Line.Deleted || line.Line.Sender.Id == me || Worst(line) is not PortalWebChatHit hit || (m_seen.TryGetValue(line.Id, out int rank) && rank >= Rank(hit.Severity)))
			{
				return null;
			}
			// a line that alerts again for a worse translation was counted the first time
			bool counted = m_seen.ContainsKey(line.Id);
			m_seen[line.Id] = Rank(hit.Severity);
			PortalWebChatAlert alert = new()
			{
				LineId = line.Id,
				Conversation = line.Line.Conversation,
				PlayerId = line.Line.Sender.Id,
				Player = line.Line.Sender.Tag == null ? line.Line.Sender.Name : line.Line.Sender.Name + "#" + line.Line.Sender.Tag,
				Text = line.Line.Text,
				Kind = hit.Kind,
				Category = hit.Category,
				Severity = hit.Severity,
				LineSeverity = hit.Severity,
				At = line.Line.CreatedAt
			};
			// a line has one alert, also when the worse hit is of the other kind
			int same = m_items.FindIndex(a => a.LineId == line.Id);
			same = same >= 0 ? same : m_items.FindIndex(a => a.PlayerId == alert.PlayerId && a.Kind == alert.Kind && a.Conversation == alert.Conversation && (alert.At - a.At).Duration() <= Repeat);
			if (same >= 0)
			{
				PortalWebChatAlert before = m_items[same];
				int times = counted ? before.Times : before.Times + 1;
				// a milder repeat does not make a read alert unread again
				alert = Rank(before.Severity) > Rank(alert.Severity) ? alert with { Times = times, Severity = before.Severity, Read = before.Read } : alert with { Times = times };
				m_items.RemoveAt(same);
			}
			m_items.Insert(0, alert);
			if (m_items.Count > Cap)
			{
				// the oldest of the mildest goes first, so many mild ones never push out a serious one
				int mildest = m_items.Min(a => Rank(a.Severity));
				m_items.RemoveAt(m_items.FindLastIndex(a => Rank(a.Severity) == mildest));
			}
			return alert;
		}

		// Leaves an alert only the text the reader may still see once its line is deleted. True when there was one
		public bool Removed(PortalWebChatLine line)
		{
			int at = line.Line.Deleted ? m_items.FindIndex(a => a.LineId == line.Id) : -1;
			if (at < 0)
			{
				return false;
			}
			m_items[at] = m_items[at] with { Text = line.Line.Text };
			return true;
		}

		public void MarkRead(long? lineID = null) => m_items = m_items.Select(a => lineID == null || a.LineId == lineID ? a with { Read = true } : a).ToList();

		// Drops the alerts of conversations the user may not read any more: groups without them, and the lobbies and matches of the chat log. True when there were any
		public bool Restrict(IReadOnlySet<string> listed, bool logs) => m_items.RemoveAll(a => PortalWebChatText.KindOf(a.Conversation) switch
		{
			PortalWebChatKinds.Group => !listed.Contains(a.Conversation),
			PortalWebChatKinds.Lobby or PortalWebChatKinds.Match => !logs,
			_ => false
		}) > 0;

		public void Clear() => m_items.Clear();
	}

	// Kept in the browser for each user, so each device has its own
	public sealed record PortalWebChatSettings
	{
		public bool Notify { get; init; }
		public bool Sound { get; init; }
		public string Severity { get; init; } = "medium";
		public bool OnlyHidden { get; init; } = true;

		// The filter of the alert list: a kind of hit, empty for all, and the lowest severity
		public string AlertKind { get; init; } = "";
		public string AlertSeverity { get; init; } = "low";
		public bool ShowTranslations { get; init; } = true;
		public string Language { get; init; } = "es";

		// The groups of conversations folded in the list. Lobbies and matches start folded, as there can be hundreds
		public IReadOnlyList<string> Folded { get; init; } = ["Lobbies", "Matches"];
	}

	public sealed record PortalWebChatOutcome(PortalWebChatSent? Sent, PortalError? Failure)
	{
		public long RetryAfterMs => Failure?.Params is JsonElement { ValueKind: JsonValueKind.Object } details && details.TryGetProperty("retry_after_ms", out JsonElement wait) && wait.TryGetInt64(out long ms) ? ms : 0;
	}

	// The calls of the staff chat page and its parts
	public static class PortalWebChatCalls
	{
		// A dropped connection and an answer that is cut off count as an error like any other
		public static async Task<PortalAnswer<T>> AskAsync<T>(Task<PortalAnswer<T>> call) where T : class
		{
			try
			{
				return await call;
			}
			catch (Exception ex) when (IsLost(ex))
			{
				return new PortalAnswer<T>(null, "service.unavailable");
			}
		}

		public static bool IsLost(Exception ex) => ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException;
	}

	public static class PortalWebChatText
	{
		public static readonly IReadOnlyList<(string Title, string[] Kinds)> RoomGroups =
		[
			("Staff", [PortalWebChatKinds.Staff]),
			("Public rooms", [PortalWebChatKinds.Channel]),
			("Private", [PortalWebChatKinds.Direct, PortalWebChatKinds.Group, PortalWebChatKinds.Clan]),
			("Lobbies", [PortalWebChatKinds.Lobby]),
			("Matches", [PortalWebChatKinds.Match])
		];

		public static readonly IReadOnlyList<(string Key, string Title)> MemberGroups = [("friends", "Friends"), ("staff", "Staff"), ("moderators", "Moderators"), ("casters", "Casters"), ("players", "Players")];

		// The name, the detail and the people in a lobby or match
		public static bool Matches(PortalWebChatRoom room, string? search)
		{
			string term = search?.Trim() ?? "";
			return term.Length == 0 || room.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || room.Detail?.Contains(term, StringComparison.OrdinalIgnoreCase) == true || PlayerIn(room, term) != null;
		}

		public static PortalWebChatPlayer? PlayerIn(PortalWebChatRoom room, string? search) =>
			String.IsNullOrWhiteSpace(search) ? null : room.Players.FirstOrDefault(p => p.FullName.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

		public static string Icon(string kind) => kind switch
		{
			PortalWebChatKinds.Staff => "shield",
			PortalWebChatKinds.Channel => "hash",
			PortalWebChatKinds.Direct => "user",
			PortalWebChatKinds.Lobby => "door-open",
			PortalWebChatKinds.Match => "swords",
			_ => "users"
		};

		public static string KindOf(string conversation) => conversation.Split(':')[0] switch
		{
			"channel" => PortalWebChatKinds.Channel,
			"dm" => PortalWebChatKinds.Direct,
			"lobby" => PortalWebChatKinds.Lobby,
			"match" => PortalWebChatKinds.Match,
			_ => PortalWebChatKinds.Group
		};

		public static bool IsPrivate(string conversation) => KindOf(conversation) is PortalWebChatKinds.Direct or PortalWebChatKinds.Group;

		// The system keeps notifications and can show them on a locked screen, so a private message is not in them
		public static string NoticeOf(PortalWebChatAlert alert) => IsPrivate(alert.Conversation) ? "A private message was flagged." : alert.Text ?? "";

		public static string Status(string status) => status switch
		{
			"match" => "in a match",
			"lobby" => "in a lobby",
			"idle" => "idle",
			"do_not_disturb" => "do not disturb",
			_ => "online"
		};

		private static readonly HashSet<string> s_staffBadges = new(["owner", "admin", "staff", "developer", "head_admin", "headadmin", "support"], StringComparer.OrdinalIgnoreCase);

		// The one rule for the role a set of badges stands for: the page colours names by it and the host groups the online list by it
		public static string Role(IReadOnlyCollection<string> badges) =>
			badges.Any(s_staffBadges.Contains) ? "staff"
			: badges.Contains("moderator", StringComparer.OrdinalIgnoreCase) ? "moderator"
			: badges.Contains("caster", StringComparer.OrdinalIgnoreCase) ? "caster"
			: "player";

		// The text cut at its marks, for a page to wrap each marked part
		public static IEnumerable<(string Text, PortalWebChatHit? Hit)> Parts(string text, IReadOnlyList<PortalWebChatHit> hits)
		{
			int at = 0;
			foreach (PortalWebChatHit hit in hits.OrderBy(h => h.Start))
			{
				if (hit.Start < at || hit.End > text.Length)
				{
					continue;
				}
				if (hit.Start > at)
				{
					yield return (text[at..hit.Start], null);
				}
				yield return (text[hit.Start..hit.End], hit);
				at = hit.End;
			}
			if (at < text.Length)
			{
				yield return (text[at..], null);
			}
		}
	}
}
