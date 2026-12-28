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

using GenOnlineService;
using System.Text.RegularExpressions;

namespace Database
{
	public static class StaffPlayerOrders
	{
		public const string LastSignInAt = "last_sign_in_at";
		public const string CreatedAt = "created_at";
		public const string Name = "name";
		public const string Matches = "matches";

		public static readonly string[] All = [LastSignInAt, CreatedAt, Name, Matches];

		public static bool DescendingByDefault(string order) => order != Name;
	}

	public sealed record StaffPlayerQuery
	{
		public string? Term { get; init; }
		public IReadOnlyCollection<long>? OnlyIDs { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public bool Staff { get; init; }
		public bool Flagged { get; init; }
		// Unreviewed anti-cheat rows flag a player too, for a caller who may review them
		public bool AntiCheat { get; init; }
		public DateTime? SignedInSince { get; init; }
		// null: the exact id first and then by name for a term, the most recent sign-in first without one
		public string? OrderBy { get; init; }
		public bool? Descending { get; init; }
	}

	public sealed record StaffPlayerFacts(bool Banned, bool Muted, bool Flagged, int Matches, int? Rating, IReadOnlyList<string> Roles);

	// The account with the typed id (if any), the names that start with the term and then those that hold it further in
	// without it, and whether more names match
	public sealed record StaffPlayerLookup(StaffPlayerRow? ByID, IReadOnlyList<StaffPlayerRow> Named, bool MoreNamed, IReadOnlyDictionary<long, StaffPlayerFacts> Facts, IReadOnlySet<long> Watched);

	// Total is null past the count cap; HasNext says whether another page follows
	public sealed record StaffPlayerList(int? Total, bool HasNext, IReadOnlyList<StaffPlayerRow> Players, IReadOnlyDictionary<long, StaffPlayerFacts> Facts);

	public static class StaffPlayerLists
	{
		public const int MinSearchLength = 2;

		internal static readonly Regex s_tagged = new Regex(@"^(?<name>.+)#(?<tag>[0-9]{1,4})$", RegexOptions.CultureInvariant);

		// Counting stops here, as for the match list, so opening the list never counts every account
		public const int TotalCap = 10_000;

		// The lookup looks inside names from this many characters on; shorter terms only match the start of a name
		public const int MinPartialLength = 3;

		// The name of a Name#tag term, else the whole term: what the length limit of a lookup term counts
		public static string NamePart(string term) => s_tagged.Match(term) is { Success: true } tagged ? tagged.Groups["name"].Value : term;
	}

	public static class StaffMatchFlags
	{
		public const string Desync = "desync";
		public const string NoResult = "no_result";
		public const string AntiCheat = "anticheat";
	}

	public sealed record StaffMatchQuery
	{
		public ELobbyType? Type { get; init; }
		public string? Map { get; init; }
		public IReadOnlyCollection<long>? PlayerIDs { get; init; }
		public DateTime? From { get; init; }
		public DateTime? To { get; init; }
		public bool Flagged { get; init; }
		// Unreviewed anti-cheat rows flag a match too, for a caller who may review them
		public bool AntiCheat { get; init; }
	}

	public sealed record StaffMatchPlayer(long UserId, string Name, int? Tag, int? Team, int? Side, bool Won, bool Desynced);

	public sealed record StaffMatchRow(long Id, string Name, ELobbyType? Type, string Map, string? MapPath, bool OfficialMap, DateTime StartedAt, DateTime? FinishedAt, IReadOnlyList<StaffMatchPlayer> Players, IReadOnlyList<string> Flags);

	public sealed record StaffMatchList(int? Total, bool HasNext, IReadOnlyList<StaffMatchRow> Matches);
}
