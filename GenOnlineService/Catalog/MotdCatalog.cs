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

using GenOnlineService.Rest;
using System.Text.Json;
using GenOnlineService.Contracts;

namespace GenOnlineService.Catalog
{
	public static class MotdSeed
	{
		public const string Actor = "system";

		public static string StoredValue(string fileText) => JsonSerializer.Serialize(fileText);

		// data/motd.txt is only the import source of the first start, nothing reads it afterwards
		public static async Task EnsureAsync(AppDbContext db, Settings.ApplicationSettingRepository settings)
		{
			if (await settings.GetAsync(db, SettingKeys.Motd) != null)
			{
				return;
			}

			string path = Path.Combine(CatalogStartup.DataDirectory, "motd.txt");
			if (!File.Exists(path))
			{
				return;
			}

			// another copy may import at the same moment, its row then stays
			await settings.TryAddAsync(db, SettingKeys.Motd, StoredValue(await File.ReadAllTextAsync(path)), Actor);
		}
	}

	// The message of the day this copy last read, so only a changed one is sent
	public sealed class MotdUpdates
	{
		private readonly IBroadcastNotices m_notices;
		private readonly Settings.ApplicationSettingRepository m_settings;
		private readonly object m_lock = new();
		private bool m_loaded;
		private string? m_template;

		public MotdUpdates(IBroadcastNotices notices, Settings.ApplicationSettingRepository settings)
		{
			m_settings = settings;
			m_notices = notices;
		}

		public static MotdUpdateEvent Build(string? template, int playersOnline) =>
			new() { Motd = template == null ? null : ConfigSources.FormatMotd(template, playersOnline) };

		// Every copy reloads on the catalog signal and sends only to its own connections
		public async Task ReloadAsync(AppDbContext db)
		{
			ConfigSources.TryReadMotdSetting(await m_settings.GetAsync(db, SettingKeys.Motd), out string? template);

			bool changed;
			lock (m_lock)
			{
				changed = m_loaded && m_template != template;
				m_loaded = true;
				m_template = template;
			}

			if (changed)
			{
				m_notices.MotdChanged(template);
			}
		}
	}
}
