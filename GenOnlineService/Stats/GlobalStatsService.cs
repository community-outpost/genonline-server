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
using Microsoft.Extensions.Caching.Memory;

namespace GenOnlineService
{
	// The army counts of today, kept in memory, and the stored history of the counts
	public sealed class GlobalStatsService(IDbContextFactory<AppDbContext> dbFactory, FactionStatsRepository factions, StatsHistoryRepository history, ActivityRecorder recorder, IMemoryCache cache, ILogger<GlobalStatsService> logger)
	{
		private static readonly TimeSpan s_historyCacheTime = TimeSpan.FromMinutes(5);

		private IReadOnlyDictionary<string, FactionStatsStructure> m_current = new Dictionary<string, FactionStatsStructure>();

		public FactionStatsStructure Current(string game) => Volatile.Read(ref m_current).GetValueOrDefault(game) ?? new FactionStatsStructure();

		private IReadOnlyDictionary<string, int> m_matchesToday = new Dictionary<string, int>();

		// As of the last refresh, so a request never counts
		public int MatchesToday(string game) => Volatile.Read(ref m_matchesToday).GetValueOrDefault(game);

		public async Task RefreshAsync(DateTime utcNow, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			try
			{
				Dictionary<string, FactionStatsStructure> byGame = new();
				Dictionary<string, int> matchesToday = new();
				foreach (string game in ClientGames.Rated)
				{
					byGame[game] = await factions.Compute(db, utcNow, game, cancellationToken);
					matchesToday[game] = await factions.CountToday(db, utcNow, game, cancellationToken);
				}
				Volatile.Write(ref m_current, byGame);
				Volatile.Write(ref m_matchesToday, matchesToday);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "The army counts could not be refreshed");
				throw;
			}
		}

		public void Record(DateTime utcNow, IEnumerable<ActivityReading> readings) => recorder.Add(utcNow, readings);

		// Not cancelled: the readings taken so far are written even while the service stops
		public async Task WriteReadingsAsync(CancellationToken stopping = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(stopping);
			await recorder.Write(db);
		}

		// Stores the finished days and drops the finest readings past their retention
		public async Task KeepHistoryAsync(DateTime utcNow, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			await history.FillFactionDays(db, utcNow, cancellationToken);
			await history.Purge(db, utcNow, cancellationToken);
		}

		public Task<List<ActivityPoint>> ActivityAsync(string game, string range, DateTime since, TimeSpan interval) =>
			Cached(game, range, db => history.ReadActivity(db, game, since, interval));

		public Task<List<FactionDay>> FactionDaysAsync(string game, string range, DateTime since) =>
			Cached(game, range, db => history.ReadFactionDays(db, game, DateOnly.FromDateTime(since)));

		private async Task<List<T>> Cached<T>(string game, string range, Func<AppDbContext, Task<List<T>>> read)
		{
			return (await cache.GetOrCreateAsync((typeof(T), game, range), async entry =>
			{
				entry.AbsoluteExpirationRelativeToNow = s_historyCacheTime;
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				return await read(db);
			}))!;
		}
	}
}
