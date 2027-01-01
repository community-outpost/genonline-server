using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// No two copies may hand out the same lobby id or match id
public class IdReservationProbeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task BlocksOfLobbyIdsNeverOverlap(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		ILobbyIdSource ids = new LobbyIdRepository(new ProbeFactory(probe));

		Assert.Equal(1, await ids.ReserveBlockAsync(100, default));
		long[] firsts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ids.ReserveBlockAsync(100, default))));
		Assert.Equal(Enumerable.Range(1, 8).Select(block => block * 100L + 1), firsts.Order());

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ids.ReserveBlockAsync(0, default));
		Assert.Equal(901, await ids.ReserveBlockAsync(1, default));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AMatchIdSlotHasOneHolderAndStartsAfterTheLastSecondOfTheOneBefore(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		IMatchIdWorkerStore store = new MatchIdWorkerRepository(new ProbeFactory(probe));

		MatchIdSlot?[] taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(copy => Task.Run(() => store.AcquireAsync("copy" + copy, 1000, 60, default))));
		Assert.Equal(8, taken.Select(slot => slot!.WorkerID).Distinct().Count());
		Assert.All(taken, slot => Assert.Equal((1000L, 1060L), (slot!.FirstSecond, slot.ReservedUntil)));

		// only the slot just taken is free later, as every other one is still reserved
		MatchIdSlot held = taken[0]!;
		await using (AppDbContext db = probe.Open())
			await db.MatchIdWorkers.Where(w => w.WorkerID != held.WorkerID).ExecuteUpdateAsync(s => s.SetProperty(w => w.ReservedUntil, 9000));
		Assert.True(await store.ExtendAsync(held, 1100, default));
		Assert.False(await store.ExtendAsync(held, 1050, default));
		Assert.Null(await store.AcquireAsync("late", 1100, 60, default));

		MatchIdSlot next = (await store.AcquireAsync(new string('n', 200), 1101, 60, default))!;
		Assert.Equal((held.WorkerID, held.Generation + 1, 1101L, 1161L), (next.WorkerID, next.Generation, next.FirstSecond, next.ReservedUntil));
		Assert.False(await store.ExtendAsync(held, 2000, default));
		await using AppDbContext after = probe.Open();
		MatchIdWorker row = await after.MatchIdWorkers.AsNoTracking().SingleAsync(w => w.WorkerID == held.WorkerID);
		Assert.Equal((128, 1161L), (row.Holder.Length, row.ReservedUntil));
	}
}
