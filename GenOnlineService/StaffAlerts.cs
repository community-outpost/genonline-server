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

namespace GenOnlineService
{
	public sealed record StaffAlert(int Count, IReadOnlyList<string> Names);

	// New players in the inbox, posted to the staff alerts Discord channel. The watermark is a database row and the copy
	// whose update moves it posts, so several service copies post each alert once.
	public static class StaffAlerts
	{
		public const string WatermarkKey = "staff_alerts.watermark";
		public const int Named = 5;
		public static readonly TimeSpan Period = TimeSpan.FromSeconds(60);
		// A watermark older than this is from before a stop, so it is moved without an alert and old cases are not posted late
		public static readonly TimeSpan Stale = TimeSpan.FromMinutes(5);

		// Names only: no evidence, no report text and no reporter, because the channel may be read by more people than the portal
		public static string MessageOf(StaffAlert alert, string? portalOrigin)
		{
			string players = alert.Count == 1 ? "1 new player to review" : alert.Count.ToString(CultureInfo.InvariantCulture) + " new players to review";
			string named = String.Join(", ", alert.Names.Select(Discord.Format.Sanitize));
			int rest = alert.Count - alert.Names.Count;
			string more = rest > 0 ? " and " + rest.ToString(CultureInfo.InvariantCulture) + " more" : "";
			string link = portalOrigin == null ? "" : "\n" + portalOrigin + "/admin/cases";
			return players + ": " + named + more + link;
		}
	}
}
