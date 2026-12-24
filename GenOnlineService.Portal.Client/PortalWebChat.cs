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

using System.Text.Json.Serialization;

namespace GenOnlineService.Portal.Client
{
	public static class PortalWebChatKinds
	{
		public const string Staff = "staff";
		public const string Channel = "channel";
		public const string Direct = "direct";
		public const string Group = "group";
		public const string Clan = "clan";
		public const string Lobby = "lobby";
		public const string Match = "match";
	}

	// The languages staff can translate an own line into, by their ISO 639-1 code
	public static class PortalWebChatLanguages
	{
		public static readonly IReadOnlyList<(string Code, string Name)> All =
		[
			("ar", "Arabic"), ("zh", "Chinese"), ("nl", "Dutch"), ("fr", "French"), ("de", "German"), ("it", "Italian"), ("pl", "Polish"),
			("pt", "Portuguese"), ("ru", "Russian"), ("es", "Spanish"), ("tr", "Turkish"), ("uk", "Ukrainian")
		];
	}

	// A marked stretch of a line: a word of the chat filter, or a phrase of the built-in list of suspected abuse, which is a hint and never a verdict
	public sealed record PortalWebChatHit
	{
		public const string Filter = "filter";
		public const string Suspected = "suspected";

		public int Start { get; init; }
		public int End { get; init; }
		public string Kind { get; init; } = Filter;

		// low, medium or high
		public string Severity { get; init; } = "low";
		public string Word { get; init; } = "";
		public string Category { get; init; } = "";
	}

	public sealed record PortalWebChatLine
	{
		public PortalChatLogLine Line { get; init; } = new PortalChatLogLine();

		// Without its text, as the reader is in a running match with the writer
		public bool Held { get; init; }
		public IReadOnlyList<string> Badges { get; init; } = [];
		public IReadOnlyList<PortalWebChatHit> Hits { get; init; } = [];
		public IReadOnlyList<PortalWebChatHit> TranslationHits { get; init; } = [];

		[JsonIgnore]
		public long Id => Line.Id;

		[JsonIgnore]
		public bool Flagged => Hits.Count > 0 || TranslationHits.Count > 0;
	}

	public sealed record PortalWebChatPage
	{
		// Newest first
		public IReadOnlyList<PortalWebChatLine> Messages { get; init; } = [];
		public bool HasMore { get; init; }
	}

	public sealed record PortalWebChatPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalWebChatRoom
	{
		public string Conversation { get; init; } = "";
		public string Kind { get; init; } = "";
		public string Name { get; init; } = "";
		public string? Detail { get; init; }
		public int Unread { get; init; }
		public DateTime? LastAt { get; init; }
		public bool CanPost { get; init; }

		// The people in a live lobby or match, whom staff can write to one by one
		public IReadOnlyList<PortalWebChatPlayer> Players { get; init; } = [];
	}

	public sealed record PortalWebChatRooms
	{
		public IReadOnlyList<PortalWebChatRoom> Rooms { get; init; } = [];

		// The number of the sidebar: staff groups and direct messages, those the list leaves out too
		public int Unread { get; init; }

		// Asked again with every list, as the role can change while the page is open
		public bool ReadsLogs { get; init; }
		public bool CanTranslate { get; init; }

		// Private messages and unsent drafts, which the service translates only when it is set up to
		public bool CanTranslatePrivate { get; init; }
		public bool Muted { get; init; }

		// Null while muted means the mute has no end
		public DateTime? MutedUntil { get; init; }
		public int MaxLength { get; init; }
	}

	public sealed record PortalWebChatMember
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string? Clan { get; init; }
		public IReadOnlyList<string> Badges { get; init; } = [];

		// friends, staff, moderators, casters or players
		public string Group { get; init; } = "players";

		// online, idle, do_not_disturb, lobby or match
		public string Status { get; init; } = "online";
		public long? LobbyId { get; init; }
		public long? MatchId { get; init; }

		[JsonIgnore]
		public string FullName => Tag == null ? Name : Name + "#" + Tag;
	}

	public sealed record PortalWebChatOnline
	{
		public IReadOnlyList<PortalWebChatMember> Members { get; init; } = [];
	}

	public sealed record PortalWebChatSend
	{
		public string? Conversation { get; init; }
		public string? Content { get; init; }
	}

	public sealed record PortalWebChatSent
	{
		public string MessageId { get; init; } = "";
	}

	public sealed record PortalWebChatRead
	{
		public string? Conversation { get; init; }

		// The newest line the page has, as a later one was not seen yet
		[JsonPropertyName("message_id")]
		public long MessageId { get; init; }
	}

	public sealed record PortalWebChatTranslate
	{
		public string? Text { get; init; }
		public string? Target { get; init; }
	}

	public sealed record PortalWebChatTranslation
	{
		public string Text { get; init; } = "";
	}
}
