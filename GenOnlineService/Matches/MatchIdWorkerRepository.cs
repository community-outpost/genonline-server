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

namespace GenOnlineService;

// Each change is one UPDATE conditioned on the generation the caller read, so the statements need no database clock
public sealed class MatchIdWorkerRepository : IMatchIdWorkerStore
{
	private readonly IDbContextFactory<AppDbContext> m_dbFactory;

	public MatchIdWorkerRepository(IDbContextFactory<AppDbContext> dbFactory)
	{
		m_dbFactory = dbFactory;
	}

	// Takes a slot whose reservation ended before nowSecond, null when every slot is still reserved.
	// The ids of the slot start after the previous holder's last second, whatever the clocks of the two copies say.
	public async Task<MatchIdSlot?> AcquireAsync(string holder, long nowSecond, int windowSeconds, CancellationToken cancellationToken)
	{
		if (windowSeconds < 1)
		{
			throw new ArgumentOutOfRangeException(nameof(windowSeconds));
		}

		await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
		List<MatchIdWorker> free = await db.MatchIdWorkers.AsNoTracking()
			.Where(w => w.ReservedUntil < nowSecond)
			.OrderBy(w => w.ReservedUntil)
			.ThenBy(w => w.WorkerID)
			.ToListAsync(cancellationToken);

		foreach (MatchIdWorker candidate in free)
		{
			MatchIdSlot? slot = await TryTake(db, candidate, holder, nowSecond, windowSeconds, cancellationToken);
			if (slot != null)
			{
				return slot;
			}
			// another copy took this slot, or its holder extended it, between the read and the update: try the next one
		}

		return null;
	}

	// Takes the slot read as candidate, null when the row changed since that read. The holder's Extend keeps the generation and
	// moves reserved_until, so both are compared: a take read before an extension must not win against it
	private static async Task<MatchIdSlot?> TryTake(AppDbContext db, MatchIdWorker candidate, string holder, long nowSecond, int windowSeconds, CancellationToken cancellationToken)
	{
		if (candidate.ReservedUntil >= nowSecond)
		{
			return null;
		}

		string name = holder.Length > Database.MatchIdWorkers.HolderMaxLength ? holder[..Database.MatchIdWorkers.HolderMaxLength] : holder;
		long first = Math.Max(nowSecond, candidate.ReservedUntil + 1);
		long until = first + windowSeconds;
		long generation = candidate.Generation + 1;
		long readUntil = candidate.ReservedUntil;

		int updated = await db.MatchIdWorkers
			.Where(w => w.WorkerID == candidate.WorkerID && w.Generation == candidate.Generation && w.ReservedUntil == readUntil)
			.ExecuteUpdateAsync(s => s
				.SetProperty(w => w.Holder, name)
				.SetProperty(w => w.Generation, generation)
				.SetProperty(w => w.ReservedUntil, until), cancellationToken);
		return updated == 1 ? new MatchIdSlot(candidate.WorkerID, generation, first, until) : null;
	}

	public async Task<bool> ExtendAsync(MatchIdSlot slot, long reservedUntil, CancellationToken cancellationToken)
	{
		await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
		int updated = await db.MatchIdWorkers
			.Where(w => w.WorkerID == slot.WorkerID && w.Generation == slot.Generation && w.ReservedUntil <= reservedUntil)
			.ExecuteUpdateAsync(s => s.SetProperty(w => w.ReservedUntil, reservedUntil), cancellationToken);
		return updated == 1;
	}
}
