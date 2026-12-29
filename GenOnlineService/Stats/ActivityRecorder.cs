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

namespace GenOnlineService
{
	// Collects the readings of this copy between two writes
	public sealed class ActivityRecorder(StatsHistoryRepository history)
	{
		private readonly object m_lock = new();
		private Dictionary<(string Game, DateTime StartedAt), ActivityRollup> m_open = new();

		public void Add(DateTime utcNow, IEnumerable<ActivityReading> readings)
		{
			DateTime startedAt = StatsHistoryRepository.Floor(utcNow, StatsHistoryRepository.Finest);
			foreach (ActivityReading r in readings)
			{
				Merge(new ActivityRollup
				{
					Game = r.Game, StartedAt = startedAt, Readings = 1,
					PlayersSum = r.Players, PlayersPeak = r.Players, LobbiesSum = r.Lobbies, LobbiesPeak = r.Lobbies,
					InMatchSum = r.InMatch, InMatchPeak = r.InMatch, InQueueSum = r.InQueue, InQueuePeak = r.InQueue
				});
			}
		}

		// A failed write puts its readings back, so an outage of the database loses none
		public async Task Write(AppDbContext db, CancellationToken cancellationToken = default)
		{
			Dictionary<(string, DateTime), ActivityRollup> taken;
			lock (m_lock)
			{
				taken = m_open;
				m_open = new();
			}
			if (taken.Count == 0)
			{
				return;
			}
			try
			{
				await history.Store(db, taken.Values, cancellationToken);
			}
			catch
			{
				foreach (ActivityRollup rollup in taken.Values)
				{
					Merge(rollup);
				}
				throw;
			}
		}

		private void Merge(ActivityRollup add)
		{
			lock (m_lock)
			{
				if (!m_open.TryGetValue((add.Game, add.StartedAt), out ActivityRollup? open))
				{
					m_open[(add.Game, add.StartedAt)] = add;
					return;
				}
				open.Readings += add.Readings;
				open.PlayersSum += add.PlayersSum;
				open.PlayersPeak = Math.Max(open.PlayersPeak, add.PlayersPeak);
				open.LobbiesSum += add.LobbiesSum;
				open.LobbiesPeak = Math.Max(open.LobbiesPeak, add.LobbiesPeak);
				open.InMatchSum += add.InMatchSum;
				open.InMatchPeak = Math.Max(open.InMatchPeak, add.InMatchPeak);
				open.InQueueSum += add.InQueueSum;
				open.InQueuePeak = Math.Max(open.InQueuePeak, add.InQueuePeak);
			}
		}
	}
}
