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
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;

namespace GenOnlineService
{
	public readonly record struct RankedPlayer(int Rank, Database.RankedRating Rating, Database.PublicPlayer Player);

	public sealed class LeaderboardService(IDbContextFactory<AppDbContext> dbFactory, LeaderboardRepository standings, RatingRepository ratings, PublicPlayerRepository players, IMemoryCache cache)
	{
		private static readonly TimeSpan s_orderCacheTime = TimeSpan.FromMinutes(1);
		private readonly ConcurrentDictionary<string, SemaphoreSlim> m_orderGates = new(StringComparer.Ordinal);

		public async Task<(int Total, List<Database.PeriodRankedPlayer> Page)> PeriodAsync(string game, string period, DateOnly start, int skip, int take, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await standings.GetRankedPeriod(db, game, period, start, skip, take);
		}

		// The players of the page who are still visible, with their rank on the whole board
		public async Task<(int Total, List<RankedPlayer> Page)> AllTimeAsync(string game, int skip, int take, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			// Sites read this board page by page all day, and ranking every player for each page kept the database busy
			var orderKey = (typeof(Database.RankedRating), game);
			if (!cache.TryGetValue(orderKey, out Database.RankedRating[]? ranked))
			{
				// the cache does not hold back requests that miss together, so one reads the order and the others wait for it
				SemaphoreSlim gate = m_orderGates.GetOrAdd(game, _ => new SemaphoreSlim(1, 1));
				await gate.WaitAsync(cancellationToken);
				try
				{
					ranked = await cache.GetOrCreateAsync(orderKey, entry =>
					{
						entry.AbsoluteExpirationRelativeToNow = s_orderCacheTime;
						return ratings.GetRanked(db, game);
					});
				}
				finally
				{
					gate.Release();
				}
			}
			var entries = ranked!.Skip(skip).Take(take).Select((rating, index) => (Rank: skip + index + 1, Rating: rating)).ToList();
			// Names are read now, so a player who was blocked or renamed since the order was read is not shown as before
			Dictionary<long, Database.PublicPlayer> visible = await players.GetBulk(db, entries.Select(e => e.Rating.UserID).ToList());
			return (ranked!.Length, entries.Where(e => visible.ContainsKey(e.Rating.UserID)).Select(e => new RankedPlayer(e.Rank, e.Rating, visible[e.Rating.UserID])).ToList());
		}
	}
}
