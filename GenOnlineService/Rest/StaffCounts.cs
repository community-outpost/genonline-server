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

using GenOnlineService.Api;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	public sealed record StaffLiveCounts
	{
		public int PlayersToReview { get; init; }
		// zero without appeals.review
		public int OpenAppeals { get; init; }
		// zero without moderation.escalations
		public int Escalated { get; init; }
		public int UnseenNotices { get; init; }
		// Unread lines in the direct messages and staff groups of the caller
		public int UnreadChat { get; init; }
	}

	public sealed record StaffCountsScope(long Me, IReadOnlyCollection<string> Kinds, bool Appeals, bool Senior);

	// The sidebar counts of one staff member as server-sent events, read from the database so that every service copy sees the same numbers
	public static class StaffCounts
	{
		public static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);
		public static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);

		public static string EventOf(StaffLiveCounts counts) => "event: counts\ndata: " + JsonSerializer.Serialize(counts, ApiResults.Json) + "\n\n";
	}
}
