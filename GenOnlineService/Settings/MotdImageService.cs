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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Settings
{
	// The stored images of the message of the day
	public sealed class MotdImageService(IDbContextFactory<AppDbContext> dbFactory, ApplicationSettingRepository settings)
	{
		// Stores the image under its id; the same bytes again answer the same id and write nothing
		public async Task<(MotdImageResponse? Image, string? Error)> StoreAsync(byte[] data, string updatedBy)
		{
			string? error = MotdImages.Check(data, out string type, out int width, out int height);
			if (error != null)
			{
				return (null, error);
			}

			string id = MotdImages.IdOf(data);
			var image = new MotdImageResponse { Id = id, Width = width, Height = height };
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (await settings.GetAsync(db, MotdImages.KeyOf(id)) != null)
			{
				return (image, null);
			}
			if (await settings.CountAsync(db, MotdImages.KeyPrefix) >= MotdImages.MaximumStored)
			{
				return (null, $"{MotdImages.MaximumStored} images are stored already. Save the message without the ones it no longer shows first.");
			}

			string json = JsonSerializer.Serialize(new Dictionary<string, object> { ["type"] = type, ["width"] = width, ["height"] = height, ["data"] = Convert.ToBase64String(data) });
			try
			{
				await settings.SetAsync(db, MotdImages.KeyOf(id), json, updatedBy);
			}
			catch (DbUpdateException)
			{
				// An identical upload that lands first stores the same row, so only a missing row is a failure
				if (await settings.GetAsync(db, MotdImages.KeyOf(id)) == null)
				{
					throw;
				}
			}
			return (image, null);
		}

		// Deletes the image rows the message no longer shows
		// The staged draft keeps its images too
		public async Task PruneAsync(AppDbContext db, string? motd, string? draft = null)
		{
			HashSet<string> keep = MotdImages.ReferencedIds(motd).Concat(MotdImages.ReferencedIds(draft)).Select(MotdImages.KeyOf).ToHashSet(StringComparer.Ordinal);
			foreach (string key in await settings.KeysAsync(db, MotdImages.KeyPrefix))
			{
				if (!keep.Contains(key))
				{
					await settings.DeleteAsync(db, key);
				}
			}
		}

		public async Task<(byte[] Data, string Type)?> LoadAsync(string id)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			string? json = await settings.GetAsync(db, MotdImages.KeyOf(id));
			if (json == null)
			{
				return null;
			}
			using JsonDocument row = JsonDocument.Parse(json);
			return (Convert.FromBase64String(row.RootElement.GetProperty("data").GetString()!), row.RootElement.GetProperty("type").GetString()!);
		}
	}
}
