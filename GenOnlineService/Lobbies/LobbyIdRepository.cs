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

public sealed class LobbyIdRepository : ILobbyIdSource
{
	private readonly IDbContextFactory<AppDbContext> m_dbFactory;

	public LobbyIdRepository(IDbContextFactory<AppDbContext> dbFactory)
	{
		m_dbFactory = dbFactory;
	}

	// An UPDATE inside a transaction row locks the counter, so the following read sees only this caller's bump
	public async Task<long> ReserveBlockAsync(int size, CancellationToken cancellationToken)
	{
		if (size < 1)
		{
			throw new ArgumentOutOfRangeException(nameof(size));
		}

		await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

		int updated = await db.LobbyIdCounters
			.Where(c => c.ID == Database.LobbyIds.CounterRowID)
			.ExecuteUpdateAsync(s => s.SetProperty(c => c.NextID, c => c.NextID + size), cancellationToken);
		if (updated != 1)
		{
			throw new InvalidOperationException("lobby_ids has no counter row");
		}

		long next = await db.LobbyIdCounters
			.Where(c => c.ID == Database.LobbyIds.CounterRowID)
			.Select(c => c.NextID)
			.SingleAsync(cancellationToken);

		await transaction.CommitAsync(cancellationToken);

		return next - size;
	}
}
