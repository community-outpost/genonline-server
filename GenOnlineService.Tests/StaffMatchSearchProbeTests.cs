using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// The match search of the staff pages: its filters, flags and paging against stored rows
public class StaffMatchSearchProbeTests
{
	private static async Task<(long[] Ids, Database.StaffMatchList List)> Search(ProbeDatabase probe, StaffMatchListArgs args, bool antiCheat = false, int skip = 0, int take = 20)
	{
		(Database.StaffMatchList list, StaffMatchListResponse response) = await ProbeServices.MatchReads(new ProbeFactory(probe)).SearchAsync(args, antiCheat, skip, take);
		return (response.Matches.Select(m => m.Id).ToArray(), list);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheSearchFiltersFlagsAndPages(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long first = await AddUser(db, "Hunter");
		long second = await AddUser(db, "Friend");
		DateTime start = MatchSeed.Origin;
		MatchSeed.Add(db, 1, start.AddHours(1), players: [new SeedPlayer(first), new SeedPlayer(second, Result: MatchResults.Loss)]);
		MatchSeed.Add(db, 2, start.AddHours(2), map: "Golden Oasis", type: ELobbyType.QuickMatch, players: [new SeedPlayer(second)]);
		MatchSeed.Add(db, 3, start.AddHours(3), players: [new SeedPlayer(first, Result: MatchResults.Loss), new SeedPlayer(second, Result: MatchResults.Loss)]);
		MatchSeed.Add(db, 4, start.AddHours(4), players: [new SeedPlayer(second)]);
		db.AnticheatModuleReports.Add(new AnticheatModuleReport { UserId = second, MatchId = 4, ModuleName = "d3d8.dll", ModulePath = "/d3d8.dll", ModuleSize = 1 });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();

		(long[] ids, Database.StaffMatchList all) = await Search(probe, new StaffMatchListArgs());
		Assert.Equal([4, 3, 2, 1], ids);
		Assert.Equal((4, false), (all.Total, all.HasNext));
		Assert.Equal(["Hunter", "Friend"], all.Matches[3].Players.Select(p => p.Name));

		(ids, Database.StaffMatchList page) = await Search(probe, new StaffMatchListArgs(), skip: 1, take: 2);
		Assert.Equal([3, 2], ids);
		Assert.True(page.HasNext);

		Assert.Equal(new long[] { 2 }, (await Search(probe, new StaffMatchListArgs { Type = ELobbyType.QuickMatch })).Ids);
		Assert.Equal(new long[] { 2 }, (await Search(probe, new StaffMatchListArgs { Map = "OASIS" })).Ids);
		Assert.Equal(new long[] { 3, 1 }, (await Search(probe, new StaffMatchListArgs { Player = "hunter" })).Ids);
		Assert.Equal(new long[] { 3, 1 }, (await Search(probe, new StaffMatchListArgs { Player = "Hunter#0001" })).Ids);
		Assert.Equal(new long[] { 3, 1 }, (await Search(probe, new StaffMatchListArgs { Player = first.ToString() })).Ids);
		Assert.Empty((await Search(probe, new StaffMatchListArgs { Player = "nobody" })).Ids);
		Assert.Equal(new long[] { 3, 2 }, (await Search(probe, new StaffMatchListArgs { From = start.AddMinutes(90), To = start.AddMinutes(210) })).Ids);

		// the lookup of the staff top bar finds a match by its id
		var lookup = new StaffLookupService(new ProbeFactory(probe), new StaffPlayerRepository(), new StaffMatchRepository(new GenOnlineService.Names.DisplayNameRepository()), SessionRegistry.Shared);
		Assert.Equal(3, (await lookup.LookupAsync("3", antiCheat: false, DateTime.UtcNow)).Match?.Id);
		Assert.Null((await lookup.LookupAsync("999", antiCheat: false, DateTime.UtcNow)).Match);

		// an unreviewed anti-cheat report is a flag only for who may review it
		(ids, Database.StaffMatchList flagged) = await Search(probe, new StaffMatchListArgs { Flagged = true });
		Assert.Equal([3], ids);
		Assert.Equal([Database.StaffMatchFlags.NoResult], flagged.Matches[0].Flags);
		(ids, flagged) = await Search(probe, new StaffMatchListArgs { Flagged = true }, antiCheat: true);
		Assert.Equal([4, 3], ids);
		Assert.Equal([Database.StaffMatchFlags.AntiCheat], flagged.Matches[0].Flags);
	}
}
