using Database;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GenOnlineService.Tests;

// The friends and blocks kept for a lobby host who is not connected to this copy, as after a restore or a move
[Collection(RestoredMatchMembershipCollection.Name)]
public class SocialSetsProbeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALobbyOfAnAbsentHostIsListedByTheStoredBlocksAndFollowsLaterChanges(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		User host = new() { Username = "Host", UsernameNormalized = "host", NameTag = 1 }, blocked = new() { Username = "Blocked", UsernameNormalized = "blocked", NameTag = 2 }, other = new() { Username = "Other", UsernameNormalized = "other", NameTag = 3 };
		db.Users.AddRange(host, blocked, other);
		await db.SaveChangesAsync();
		await ProbeServices.SocialRows.AddBlock(db, host.ID, blocked.ID);

		// no player of this registry has a session, so only the stored lists can answer
		var sessions = new SessionRegistry();
		var sets = new SocialSets(sessions, ProbeServices.SocialRows, new ProbeFactory(probe));
		var presence = new RealtimePresence(sessions, sets);
		var records = new LobbyRecords(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Cards, new MatchRepository(), new AntiCheatRepository(ProbeServices.RuleEvents), ProbeServices.UserRows, ProbeServices.NameRows, ProbeServices.SocialRows, sets, null!, null!, ProbeServices.Access, () => [], ProbeServices.Clients);
		var lobbies = new LobbyManager(records, new ProbeFactory(probe), new LobbyMembershipConnections(sessions), null!, NullLogger<LobbyManager>.Instance, sessions, ProbeServices.NewQueue(), null!, ProbeServices.Ratings, new RealtimeLobbyClients(sessions, new RoomMembers(ProbeServices.Cards, sessions, presence), presence), null!);
		Lobby lobby = lobbies.LobbyFromLive(new LobbyLive
		{
			Id = 97_500,
			Owner = host.ID,
			Name = "absent host",
			State = (int)ELobbyState.GAME_SETUP,
			Type = (int)ELobbyType.CustomGame,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index == 0 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index == 0 ? host.ID : -1
			}).ToList()
		});
		bool Sees(User viewer) => RealtimeLobbies.IsListedFor(lobby, new UserSession(viewer.ID, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0), lobbies);

		Assert.True(lobbies.AdoptRestoredLobby(lobby, 60_000));
		for (int i = 0; i < 100 && !Sees(other); i++) await Task.Delay(50);

		Assert.True(Sees(other));
		Assert.False(Sees(blocked));

		await sets.ChangedAsync(host.ID, blocked.ID, false);
		await sets.ChangedAsync(host.ID, other.ID, true);
		Assert.True(Sees(blocked));
		Assert.False(Sees(other));

		// the stored lists win over the kept ones when they are read again
		await sets.ReloadAsync(host.ID);
		Assert.False(Sees(blocked));
		Assert.True(Sees(other));
	}
}
