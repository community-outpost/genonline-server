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

namespace Database
{
	// Events counts the account's sessions on the addresses, null for devices
	public sealed record IdentifierAccount(long UserID, string Name, int NameTag, string State, DateTime FirstSeenAt, DateTime LastSeenAt, int? Events);

	public sealed record IdentifierMatch(long MatchID, DateTime StartedAt, long UserID, string Name, int NameTag);

	// most recently seen first; a page reads Take plus one to tell whether another follows
	public static class IdentifierAccounts
	{
		public const int MaximumRangeRows = 50000;
		public const int MaximumMatches = 50;
	}
}
