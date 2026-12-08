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


using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService
{
	public sealed record StaffAlert(int Count, IReadOnlyList<string> Names);

	// New players in the review queue, posted to the staff alerts Discord channel. The watermark is a database row and the copy
	// whose update moves it posts, so several service copies post each alert once.
	public static class StaffAlerts
	{
		public const string WatermarkKey = "staff_alerts.watermark";
		public const int Named = 5;
		public static readonly TimeSpan Period = TimeSpan.FromSeconds(60);
		// A watermark older than this is from before a stop, so it is moved without an alert and old cases are not posted late
		public static readonly TimeSpan Stale = TimeSpan.FromMinutes(5);

		private static readonly string[] s_kinds = [CaseSignalKinds.Report, .. CaseSignalKinds.AntiCheat, CaseSignalKinds.RuleMatch];

		// Null when nothing is new, when the watermark was set or reset, or when another copy moved it first
		public static async Task<StaffAlert?> CheckAsync(AppDbContext db, DateTime now, CancellationToken cancellationToken = default)
		{
			// the value column holds JSON
			string stamp = JsonSerializer.Serialize(now.ToString("O", CultureInfo.InvariantCulture));
			ApplicationSetting? mark = await db.ApplicationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == WatermarkKey, cancellationToken);
			if (mark == null)
			{
				db.ApplicationSettings.Add(new ApplicationSetting { Key = WatermarkKey, Value = stamp, UpdatedBy = "staff_alerts", UpdatedAt = now });
				try
				{
					await db.SaveChangesAsync(cancellationToken);
				}
				catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
				{
				}
				db.ChangeTracker.Clear();
				return null;
			}

			int moved = await db.ApplicationSettings.Where(s => s.Key == WatermarkKey && s.Value == mark.Value)
				.ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, stamp).SetProperty(s => s.UpdatedAt, now), cancellationToken);
			if (moved == 0 || !DateTime.TryParse(JsonSerializer.Deserialize<string>(mark.Value), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime since) || now - since > Stale)
			{
				return null;
			}

			List<Database.CaseQueueEntry> fresh = (await Database.Cases.Queue(db, s_kinds, cancellationToken)).Values
				.Where(e => e.FirstAt is DateTime first && first > since && first <= now)
				.OrderByDescending(e => e.FirstAt).ToList();
			if (fresh.Count == 0)
			{
				return null;
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, fresh.Take(Named).Select(e => e.UserID).ToHashSet());
			return new StaffAlert(fresh.Count, fresh.Take(Named).Select(e => RealtimeMembers.Of(e.UserID, names)).Select(m => m.Tag == null ? m.Name : m.Name + "#" + m.Tag).ToArray());
		}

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
