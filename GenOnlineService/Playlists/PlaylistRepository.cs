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

using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Playlists
{
	// The playlist column's rows; every method works in the caller's unit of work and holds no rules
	public sealed class PlaylistRepository
	{
		public static PlaylistDraft ToDraft(PlaylistRow row, IEnumerable<PlaylistMapRow> maps) => new(row.Id, row.Name, row.Enabled, row.MinPlayers, row.DesiredPlayers, row.MinSelectedMaps,
			row.AllowTeams, row.TeamSize, row.AllowArmySelection, row.GracePeriodMs,
			maps.OrderBy(m => m.Position).ThenBy(m => m.Id).Select(m => new MapDraft(m.Name, m.Path, m.Custom, m.MaxPlayers, m.Enabled, m.Id)).ToList(),
			row.Version, row.UpdatedBy, row.UpdatedAt, row.BotOpponent, row.RequireEasyAnticheat);

		public async Task<List<PlaylistDraft>> LoadAll(AppDbContext db)
		{
			List<PlaylistRow> rows = await db.Playlists.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
			ILookup<int, PlaylistMapRow> maps = (await db.PlaylistMaps.AsNoTracking().ToListAsync()).ToLookup(m => m.PlaylistId);
			return rows.Select(row => ToDraft(row, maps[row.Id])).ToList();
		}

		public async Task<PlaylistDraft?> Load(AppDbContext db, int id)
		{
			PlaylistRow? row = await db.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
			return row == null ? null : ToDraft(row, await db.PlaylistMaps.AsNoTracking().Where(m => m.PlaylistId == id).ToListAsync());
		}

		public async Task EnsureSeedAsync(AppDbContext db)
		{
			if (await db.Playlists.AnyAsync())
			{
				return;
			}

			DateTime now = DateTime.UtcNow;
			foreach (PlaylistDraft draft in PlaylistSeed.Playlists)
			{
				AddRows(db, draft, PlaylistSeed.Actor, now);
			}
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another copy seeded at the same moment
				db.ChangeTracker.Clear();
			}
		}

		public void AddRows(AppDbContext db, PlaylistDraft draft, string updatedBy, DateTime now)
		{
			db.Playlists.Add(new PlaylistRow
			{
				Id = draft.Id,
				Name = draft.Name,
				Enabled = draft.Enabled,
				MinPlayers = draft.MinPlayers,
				DesiredPlayers = draft.DesiredPlayers,
				MinSelectedMaps = draft.MinSelectedMaps,
				AllowTeams = draft.AllowTeams,
				TeamSize = draft.TeamSize,
				AllowArmySelection = draft.AllowArmySelection,
				GracePeriodMs = draft.GracePeriodMs,
				BotOpponent = draft.BotOpponent,
				RequireEasyAnticheat = draft.RequireEasyAnticheat,
				Version = 1,
				UpdatedBy = updatedBy,
				UpdatedAt = now
			});
			for (int i = 0; i < draft.Maps.Count; i++)
			{
				db.PlaylistMaps.Add(MapRowOf(draft.Id, i, draft.Maps[i]));
			}
		}

		public static PlaylistMapRow MapRowOf(int playlistId, int position, MapDraft map) => new()
		{
			PlaylistId = playlistId,
			Position = position,
			Name = map.Name,
			Path = map.Path,
			Custom = map.Custom,
			MaxPlayers = map.MaxPlayers,
			Enabled = map.Enabled
		};

		public async Task<int?> MaxId(AppDbContext db) => await db.Playlists.AsNoTracking().MaxAsync(p => (int?)p.Id);

		public Task<PlaylistRow?> GetTracked(AppDbContext db, int id) => db.Playlists.AsTracking().FirstOrDefaultAsync(p => p.Id == id);

		public Task<List<PlaylistMapRow>> TrackedMapsOf(AppDbContext db, int id) => db.PlaylistMaps.AsTracking().Where(m => m.PlaylistId == id).ToListAsync();

		public Task<bool> AnyOtherEnabled(AppDbContext db, int id) => db.Playlists.AnyAsync(p => p.Id != id && p.Enabled);

		public void AddMap(AppDbContext db, PlaylistMapRow map) => db.PlaylistMaps.Add(map);

		public void RemoveMaps(AppDbContext db, IEnumerable<PlaylistMapRow> maps) => db.PlaylistMaps.RemoveRange(maps);

		public void Remove(AppDbContext db, PlaylistRow row) => db.Playlists.Remove(row);
	}
}
