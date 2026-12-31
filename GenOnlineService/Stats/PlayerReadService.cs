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

using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// What anyone may read about the players: blocked and deactivated accounts are left out
	public sealed class PlayerReadService(IDbContextFactory<AppDbContext> dbFactory, PublicPlayerRepository players, RatingRepository ratings, PlayerStatsRepository stats)
	{
		// The player with the stored rating of every game, null when there is no such visible player
		public async Task<(Database.PublicPlayer Player, Dictionary<string, EloData> Ratings)?> ProfileAsync(long userID, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await players.Get(db, userID) is Database.PublicPlayer player ? (player, await ratings.GetGames(db, userID)) : null;
		}

		// The stored rating: asking the external leaderboard also saves it, and parallel reads of one player then queue on that row
		public async Task<Dictionary<long, PlayerStats>> StatsAsync(List<long> userIDs, string game, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await stats.GetPlayerStatsBulk(db, userIDs, game);
		}

		// Every player whose name starts with the text, or with a tag the one player of that name and tag
		public async Task<(int Total, List<Database.PublicPlayer> Page)> SearchAsync(string search, int? tag, int skip, int take, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return tag == null ? await players.Search(db, search, skip, take) : await players.ByNameAndTag(db, search, tag.Value, skip, take);
		}
	}
}
