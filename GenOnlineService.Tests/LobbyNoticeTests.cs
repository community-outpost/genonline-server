using GenOnlineService.Contracts;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.SignalR;
using Xunit;

namespace GenOnlineService.Tests;

// Who hears of a player joining and leaving a lobby, and which connections are in its group
[Collection(AdminAreaCollection.Name)]
public class LobbyNoticeTests
{
	private const long Host = 9_730_001;
	private const long Guest = 9_730_002;
	private const long Friend = 9_730_003;
	private const long LobbyID = 97_300;
	private const short RoomID = 1;

	[Fact]
	public async Task JoiningLeavingAndClosingReachTheRightPlayersInOrder()
	{
		List<(string To, string Method, object? Event)> sent = new();
		using IDisposable host = ChatDeliveryProbeTests.Joined(Host, "Host", -1);
		using IDisposable guest = ChatDeliveryProbeTests.Joined(Guest, "Guest", RoomID);
		ProbeServices.SocialSets.Update(Guest, c => c.Friends.Add(Friend));
		UserSession Session(long user) => ProbeServices.Sessions.GetUserDataCache()[EUserSessionType.GameClient][user];
		string Game(long user) => RealtimeGroups.UserSession(user, EUserSessionType.GameClient);
		string lobbyGroup = RealtimeGroups.Lobby(LobbyID);
		string[] Told()
		{
			string[] told = sent.Select(s => $"{s.Method} {s.To}").ToArray();
			sent.Clear();
			return told;
		}
		RealtimeOut.Initialize(new GroupRecordingHub(new LiveControlsRoomProbeTests.RecordingHub(sent), sent));
		try
		{
			Lobby lobby = ProbeServices.LobbyOf(new LobbyLive
			{
				Id = LobbyID,
				Owner = Host,
				State = (int)ELobbyState.GAME_SETUP,
				Type = (int)ELobbyType.CustomGame,
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN, UserId = -1, Side = -1 }).ToList()
			});
			Task<LobbyMembershipStatus> Join(long user) => Lobby.TransferMemberAsync(lobby, [], new JoinLobbyCommand(LobbyID, user, EUserSessionType.GameClient, 0, true, null, lobby.Build), Session(user), "Guest", 1, new UserLobbyPreferences());

			Assert.Equal(LobbyMembershipStatus.Success, await lobby.AddCreatorAsync(Session(Host), "Host", 1, 0, new UserLobbyPreferences()));
			Assert.Equal([$"add {Host} {lobbyGroup}"], Told());

			// a player who is already in tells nobody
			Assert.Equal(LobbyMembershipStatus.AlreadyMember, await Join(Host));
			Assert.Empty(Told());

			Session(Guest).networkRoomID = RoomID;
			Assert.Equal(LobbyMembershipStatus.Success, await Join(Guest));
			string[] joined = Told();
			Assert.Equal($"remove {Guest} {RealtimeGroups.Channel(RoomID)}", joined[0]);
			Assert.Contains($"FriendPresence {RealtimeGroups.User(Friend)}", joined);
			Assert.Equal([$"StartSignalling {Game(Guest)}", $"StartSignalling {Game(Host)}", $"add {Guest} {lobbyGroup}"], joined[^3..]);

			Assert.Null(await lobby.RemoveMemberAsync(Friend));
			Assert.Empty(Told());
			string[] left = [$"DisconnectPeer {Game(Host)}", $"remove {Guest} {lobbyGroup}", $"LobbyLeft {Game(Guest)}"];
			Assert.NotNull(await lobby.RemoveMemberAsync(Guest));
			Assert.Equal(LobbyLeftReason.Left, ((LobbyLeftEvent)sent[^1].Event!).Reason);
			Assert.Equal(left, Told());

			Assert.Equal(LobbyMembershipStatus.Success, await Join(Guest));
			sent.Clear();
			Assert.Equal(LobbyMembershipStatus.ActorNotHost, await lobby.KickMemberAsync(new KickLobbyMemberCommand(LobbyID, Guest, Host)));
			Assert.Empty(Told());
			Assert.Equal(LobbyMembershipStatus.Success, await lobby.KickMemberAsync(new KickLobbyMemberCommand(LobbyID, Host, Guest)));
			Assert.Equal(LobbyLeftReason.Kicked, ((LobbyLeftEvent)sent[^1].Event!).Reason);
			Assert.Equal(left, Told());

			Assert.Equal(LobbyMembershipStatus.Success, await Join(Guest));
			sent.Clear();
			lobby.PublishClosed();
			Assert.Equal([$"remove {Host} {lobbyGroup}", $"LobbyLeft {Game(Host)}", $"remove {Guest} {lobbyGroup}", $"LobbyLeft {Game(Guest)}", $"FriendPresence {RealtimeGroups.User(Friend)}"], Told());
			Assert.Equal((-1L, -1L), (Session(Host).currentLobbyID, Session(Guest).currentLobbyID));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	// Lists the connections that join and leave a group between the events
	private sealed class GroupRecordingHub(IHubContext<RealtimeHub, IRealtimeClient> hub, List<(string, string, object?)> sent) : IHubContext<RealtimeHub, IRealtimeClient>, IGroupManager
	{
		public IHubClients<IRealtimeClient> Clients => hub.Clients;
		public IGroupManager Groups => this;

		public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Record("add", connectionId, groupName);
		public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Record("remove", connectionId, groupName);

		private Task Record(string change, string connectionId, string groupName)
		{
			sent.Add(($"{connectionId} {groupName}", change, null));
			return Task.CompletedTask;
		}
	}
}
