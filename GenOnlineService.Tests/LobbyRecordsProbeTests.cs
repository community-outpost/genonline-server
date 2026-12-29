using Database;
using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What a lobby stores by itself: the match it starts, players who fail the checks and the favourites of its players
public class LobbyRecordsProbeTests
{
	private sealed class StubWorkerStore : IMatchIdWorkerStore
	{
		public Task<MatchIdSlot?> AcquireAsync(string holder, long nowSecond, int windowSeconds, CancellationToken cancellationToken) =>
			Task.FromResult<MatchIdSlot?>(new MatchIdSlot(1, 1, nowSecond, nowSecond + windowSeconds));

		public Task<bool> ExtendAsync(MatchIdSlot slot, long reservedUntil, CancellationToken cancellationToken) => Task.FromResult(true);
	}

	private static Lobby LobbyOf(long host, long guest, LobbyRecords records) => ProbeServices.LobbyOf(new LobbyLive
	{
		Id = 97_400,
		Owner = host,
		Name = "records",
		State = (int)ELobbyState.GAME_SETUP,
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
		{
			SlotIndex = index,
			SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
			UserId = index == 0 ? host : index == 1 ? guest : -1,
			DisplayName = index < 2 ? "user" + index : null,
			Side = 3
		}).ToList()
	}, records: records);

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALobbyStoresItsMatchItsSuspectsAndTheFavouritesOfItsPlayers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		User host = new() { Username = "Host", UsernameNormalized = "host", NameTag = 1 }, guest = new() { Username = "Guest", UsernameNormalized = "guest", NameTag = 2 };
		db.Users.AddRange(host, guest);
		await db.SaveChangesAsync();
		var matchIds = new MatchIdGenerator(new StubWorkerStore(), TimeProvider.System, "test");
		var records = new LobbyRecords(new ProbeFactory(probe), new MatchRepository(), new AntiCheatRepository(), ProbeServices.UserRows, new Names.DisplayNameRepository(), ProbeServices.SocialRows, ProbeServices.SocialSets, matchIds,
			new Service.MatchFileService(new ProbeFactory(probe), new MatchRepository(), new MatchFileRepository()));
		Lobby lobby = LobbyOf(host.ID, guest.ID, records);

		await lobby.UpdateState(ELobbyState.INGAME);
		Match match = await db.Matches.AsNoTracking().Include(m => m.Players).SingleAsync();
		Assert.Equal((ulong)match.Id, lobby.MatchID);
		Assert.Equal([host.ID, guest.ID], match.Players.OrderBy(p => p.Slot).Select(p => p.UserId!.Value));

		// an answered probe is no finding, a missing or a malformed one is
		lobby.RegisterProbeSent_Type1(host.ID);
		lobby.RegisterProbeResponse_Type1(host.ID);
		lobby.RegisterProbeSent_Type1(guest.ID);
		await lobby.FinalizeACChecks();
		await lobby.RegisterProbeResponse_Malformed_Type2(guest.ID);
		Assert.Equal([(guest.ID, match.Id, "Missing probe response (Type 1): Sent 1, Got 0 responses"), (guest.ID, match.Id, "Malformed probe response (Type 2)")],
			(await db.AnticheatProbeReports.AsNoTracking().OrderBy(r => r.ReportId).ToListAsync()).Select(r => (r.UserId, r.MatchId, r.Reason)));

		// a map the player brought is no favourite, it may be missing on their next machine
		await lobby.UpdateMap(db, "Own", "own.map", false, 2);
		await lobby.UpdateStartingCash(db, 20000);
		await lobby.UpdateLimitSuperweapons(db, true);
		LobbyMember member = lobby.GetMemberFromUserID(guest.ID)!;
		await member.UpdateSide(db, 5);
		await member.UpdateColor(db, 4);
		await member.UpdateSide(db, ClientFeatures.ObserverSide);
		await member.UpdateColor(db, 6);
		PlayerPreference stored = await db.PlayerPreferences.AsNoTracking().SingleAsync(p => p.UserID == host.ID);
		Assert.Equal((null, 20000, true), (stored.Map, stored.StartingMoney, stored.LimitSuperweapons));
		await lobby.UpdateMap(db, "Official", "official.map", true, 2);
		Assert.Equal("official.map", (await db.PlayerPreferences.AsNoTracking().SingleAsync(p => p.UserID == host.ID)).Map);
		PlayerPreference seat = await db.PlayerPreferences.AsNoTracking().SingleAsync(p => p.UserID == guest.ID);
		Assert.Equal((5, 4), (seat.Side, seat.Color));
	}
}
