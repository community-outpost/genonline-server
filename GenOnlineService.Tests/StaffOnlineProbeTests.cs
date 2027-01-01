using GenOnlineService.Rest;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// Whether staff see a player as online: in the list, its filter, the profile and the lookup of the top bar
public class StaffOnlineProbeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffSeeWhoIsOnline(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long present = await AddUser(db, "Zqpresent");
		long absent = await AddUser(db, "Zqabsent");

		var factory = new ProbeFactory(probe);
		var registry = new SessionRegistry();
		StaffPlayerService players = ProbeServices.StaffPlayers(factory, registry);
		var lookup = ProbeServices.StaffLookup(factory, registry);
		async Task<bool> Profile(long id) => (await players.GetAsync(id)).Data!.Online;
		async Task<bool[]> Online() =>
		[
			await Profile(present), await Profile(absent),
			(await lookup.LookupAsync("zqpresent", false, DateTime.UtcNow)).Players.Single().Online, (await lookup.LookupAsync("zqabsent", false, DateTime.UtcNow)).Players.Single().Online
		];
		async Task<(long, bool)[]> List(params string[] filters) => (await players.ListAsync(new StaffPlayerListArgs { Search = "zq", Filters = filters.ToHashSet() }, false, DateTime.UtcNow, 0, 20)).Response
			.Players.Select(p => (p.Id, p.Online)).OrderBy(p => p.Id).ToArray();

		using (AgreementGateTests.Connected(present, "Zqpresent", registry))
		{
			Assert.Equal(new[] { true, false, true, false }, await Online());
			Assert.Equal(new[] { (present, true), (absent, false) }, await List());
			Assert.Equal(new[] { (present, true) }, await List(StaffPlayerFilters.Online));
		}

		Assert.Equal(new[] { false, false, false, false }, await Online());
		Assert.Equal(new[] { (present, false), (absent, false) }, await List());
		Assert.Empty(await List(StaffPlayerFilters.Online));
	}
}
