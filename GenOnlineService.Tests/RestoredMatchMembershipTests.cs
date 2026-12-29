using GenOnlineService.Failover;
using GenOnlineService.Playlists;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit;

namespace GenOnlineService.Tests
{
	// Presence and realtime sends go through the service locator and the hub context, which the whole process shares
	[CollectionDefinition(Name, DisableParallelization = true)]
	public class RestoredMatchMembershipCollection
	{
		public const string Name = "RestoredMatchMembership";
	}

	// A match restored on the copy that took over keeps the seats of its players, so a dead link between two of them can be signalled again
	[Collection(RestoredMatchMembershipCollection.Name)]
	public class RestoredMatchMembershipTests : IDisposable
	{
		// Ids no other test uses: the session and connection caches are shared by the whole process
		private const long LobbyID = 97000;
		private const long Host = 97001;
		private const long Guest = 97002;

		private static readonly FieldInfo s_Sockets = typeof(SessionRegistry).GetField("m_dictWebsockets", BindingFlags.NonPublic | BindingFlags.Instance)!;
		private static readonly FieldInfo s_Hub = typeof(RealtimeOut).GetField("s_hub", BindingFlags.NonPublic | BindingFlags.Static)!;

		private readonly ConcurrentDictionary<long, UserSession> m_sessions = SessionRegistry.Shared.GetUserDataCache().GetOrAdd(EUserSessionType.GameClient, _ => new ConcurrentDictionary<long, UserSession>());
		private readonly ConcurrentDictionary<long, RealtimeConnection> m_sockets = ((ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)s_Sockets.GetValue(SessionRegistry.Shared)!)[EUserSessionType.GameClient];
		private readonly LobbyManager m_lobbies = new LobbyManager(null!, null!, new LobbyMembershipConnections(SessionRegistry.Shared), null!, NullLogger<LobbyManager>.Instance, SessionRegistry.Shared, MatchmakingQueue.Shared, null!, ProbeServices.Ratings, new GenOnlineService.Realtime.RealtimeLobbyClients(SessionRegistry.Shared));
		private readonly IServiceProvider m_previousServices = ServiceLocator.Services;
		private readonly object? m_previousHub = s_Hub.GetValue(null);
		private readonly RecordingHub m_hub = new();
		private readonly PlaylistSnapshot m_previousPlaylists = PlaylistCatalog.Current;
		private readonly Action<long> m_previousPresence = MatchmakingQueue.Shared.PublishPresence;
		private readonly List<IDisposable> m_shared = new();

		public RestoredMatchMembershipTests()
		{
			ServiceLocator.Services = new ServiceCollection().AddSingleton(m_lobbies).BuildServiceProvider();
			SessionRegistry.Shared.Lobbies = m_lobbies;
			MatchmakingQueue.Shared.Lobbies = m_lobbies;
			s_Hub.SetValue(null, m_hub);
			PlaylistCatalog.Install(PlaylistSnapshot.From([PlaylistSeed.Playlists[0]]));
			MatchmakingQueue.Shared.PublishPresence = _ => { };
		}

		public void Dispose()
		{
			MatchmakingQueue.Shared.RestoreQueue(new QueueLive(), 0);
			MatchmakingQueue.Shared.DropAllLocal();
			MatchmakingQueue.Shared.HoldFormation = false;
			MatchmakingQueue.Shared.PublishPresence = m_previousPresence;
			PlaylistCatalog.Install(m_previousPlaylists);
			m_shared.ForEach(shared => shared.Dispose());
			ServiceLocator.Services = m_previousServices;
			s_Hub.SetValue(null, m_previousHub);
			foreach (long userID in new[] { Host, Guest })
			{
				m_sessions.TryRemove(userID, out _);
				m_sockets.TryRemove(userID, out _);
			}
		}

		private static Lobby Match(ELobbyState state = ELobbyState.INGAME)
		{
			Lobby lobby = Lobby.FromLive(new LobbyLive
			{
				Id = LobbyID,
				Owner = Host,
				State = (int)state,
				Type = (int)ELobbyType.CustomGame,
				MatchId = 1986594543616,
				StartPhase = "none",
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
				{
					SlotIndex = index,
					SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_CLOSED),
					UserId = index == 0 ? Host : index == 1 ? Guest : -1,
					Side = 10 + index,
					Color = index,
					Team = index,
					StartPosition = index,
					JoinSequence = index < 2 ? index + 1 : 0
				}).ToList()
			});
			lobby.GameClientOf = _ => InGameDepartureTests.Recorder.For(0, new List<(long, string)>());
			return lobby;
		}

		private UserSession Connect(long userID, bool withConnection = false)
		{
			UserSession session = new UserSession(userID, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);
			m_sessions[userID] = session;
			if (withConnection)
			{
				HubConnectionContext context = new HubConnectionContext(new DefaultConnectionContext($"restored-{userID}"), new HubConnectionContextOptions(), NullLoggerFactory.Instance);
				m_sockets[userID] = new RealtimeConnection(context, EUserSessionType.GameClient, userID, session);
			}
			return session;
		}

		// What the hub checks before it signals a pair: the caller's lobby holds both users
		private bool MayRequestSignalling(UserSession session, long target)
		{
			Lobby? lobby = session.currentLobbyID == -1 ? null : m_lobbies.GetLobby(session.currentLobbyID);
			return lobby?.GetMemberFromUserID(session.m_UserID) != null && lobby.GetMemberFromUserID(target) != null;
		}

		[Fact]
		public async Task PlayersConnectedBeforeTheirMatchArrivesKeepTheirSeats()
		{
			UserSession host = Connect(Host);
			UserSession guest = Connect(Guest);
			await m_lobbies.AttachRestoredAsync(host);
			await m_lobbies.AttachRestoredAsync(guest);

			Assert.True(m_lobbies.AdoptRestoredLobby(Match(), graceMs: 0));
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.True(MayRequestSignalling(host, Guest));
			Assert.True(MayRequestSignalling(guest, Host));
		}

		[Fact]
		public async Task ConnectedPlayersTakeTheirSeatsAsSoonAsTheirMatchArrives()
		{
			UserSession host = Connect(Host, withConnection: true);
			UserSession guest = Connect(Guest, withConnection: true);
			Lobby lobby = Match();

			Assert.True(m_lobbies.AdoptRestoredLobby(lobby, graceMs: 60000));
			for (int i = 0; i < 100 && !(MayRequestSignalling(host, Guest) && MayRequestSignalling(guest, Host)); i++)
			{
				await Task.Delay(50);
			}

			Assert.True(MayRequestSignalling(host, Guest));
			Assert.True(MayRequestSignalling(guest, Host));
			Assert.Contains(("restored-97001", RealtimeGroups.Lobby(LobbyID)), m_hub.Joined);
			Assert.Contains((RealtimeGroups.UserSession(Host, EUserSessionType.GameClient), nameof(IRealtimeClient.LobbyState)), m_hub.Sent);
		}

		[Fact]
		public async Task PlayersReconnectingAfterTheRestoreTakeTheirSeats()
		{
			Assert.True(m_lobbies.AdoptRestoredLobby(Match(), graceMs: 60000));
			UserSession host = Connect(Host);
			UserSession guest = Connect(Guest);
			await m_lobbies.AttachRestoredAsync(host);
			await m_lobbies.AttachRestoredAsync(guest);

			Assert.True(MayRequestSignalling(host, Guest));
			Assert.True(MayRequestSignalling(guest, Host));
		}

		[Fact]
		public async Task APlayerWhoNeverReconnectsLosesTheSeatWhenTheGraceEnds()
		{
			Lobby lobby = Match();
			Assert.True(m_lobbies.AdoptRestoredLobby(lobby, graceMs: 0));
			UserSession host = Connect(Host);
			await m_lobbies.AttachRestoredAsync(host);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.NotNull(lobby.GetMemberFromUserID(Host));
			Assert.Null(lobby.GetMemberFromUserID(Guest));
		}

		[Fact]
		public async Task APlayerAlreadyInAnotherLobbyLosesTheRestoredSeat()
		{
			UserSession guest = Connect(Guest);
			guest.currentLobbyID = LobbyID + 1;
			Lobby lobby = Match();

			Assert.True(m_lobbies.AdoptRestoredLobby(lobby, graceMs: 0));
			await m_lobbies.SeatConnectedMembersAsync(lobby);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.Null(lobby.GetMemberFromUserID(Guest));
			Assert.Equal(LobbyID + 1, guest.currentLobbyID);
		}

		[Fact]
		public async Task AFinishedMatchIsNotRevived()
		{
			UserSession guest = Connect(Guest);
			Lobby lobby = Match(ELobbyState.COMPLETE);

			Assert.True(m_lobbies.AdoptRestoredLobby(lobby, graceMs: 0));
			await m_lobbies.SeatConnectedMembersAsync(lobby);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.Equal(-1, guest.currentLobbyID);
			Assert.False(lobby.GetMemberFromUserID(Guest)?.HasLiveSession() ?? false);
		}

		// A queued player with stats, as a signed in game client has them, optionally with a connection that has joined its groups
		private UserSession Queued(long userID, bool joined = false)
		{
			m_shared.Add(AgreementGateTests.Connected(userID, "Queued" + userID));
			UserSession session = SessionRegistry.Shared.GetSessionFromUser(userID, EUserSessionType.GameClient)!;
			if (joined)
			{
				HubConnectionContext context = new HubConnectionContext(new DefaultConnectionContext($"restored-{userID}"), new HubConnectionContextOptions(), NullLoggerFactory.Instance);
				RealtimeConnection connection = new RealtimeConnection(context, EUserSessionType.GameClient, userID, session);
				connection.MarkGroupsJoined();
				m_sockets[userID] = connection;
			}
			return session;
		}

		private static void RestoreTicket(long userID, long graceMs)
		{
			Playlist playlist = PlaylistCatalog.Current.Playlists[0];
			MatchmakingQueue.Shared.RestoreQueue(new QueueLive
			{
				Tickets = [new QueueTicketLive { UserId = userID, PlaylistId = playlist.PlaylistID, MapIndexes = Enumerable.Range(0, playlist.Maps.Count).ToList(), QueuedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }]
			}, graceMs);
		}

		[Fact]
		public async Task APlayerConnectedBeforeTheQueueArrivesKeepsTheTicket()
		{
			UserSession host = Queued(Host, joined: true);
			await m_lobbies.AttachRestoredAsync(host);

			RestoreTicket(Host, graceMs: 60000);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.True(host.IsRegisteredForMatchmaking);
			Assert.False(MatchmakingQueue.Shared.HasRestoredTicket(Host));
			Assert.False(await MatchmakingQueue.Shared.ReattachRestoredTicketAsync(host, SessionRegistry.Shared));
		}

		[Fact]
		public async Task APlayerStillConnectingGetsTheTicketFromItsOwnConnectAfterTheGroupJoins()
		{
			UserSession host = Queued(Host);
			HubConnectionContext context = new HubConnectionContext(new DefaultConnectionContext($"restored-{Host}"), new HubConnectionContextOptions(), NullLoggerFactory.Instance);
			m_sockets[Host] = new RealtimeConnection(context, EUserSessionType.GameClient, Host, host);

			RestoreTicket(Host, graceMs: 60000);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.False(host.IsRegisteredForMatchmaking);
			Assert.True(MatchmakingQueue.Shared.HasRestoredTicket(Host));

			await m_lobbies.AttachRestoredAsync(host);
			Assert.True(host.IsRegisteredForMatchmaking);
		}

		[Fact]
		public async Task ATicketWhosePlayerNeverReconnectsIsDropped()
		{
			RestoreTicket(Host, graceMs: 0);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.False(MatchmakingQueue.Shared.HasRestoredTicket(Host));
		}

		[Fact]
		public async Task ATicketOfAPlayerAlreadyInALobbyIsDropped()
		{
			UserSession host = Queued(Host, joined: true);
			host.currentLobbyID = LobbyID;

			RestoreTicket(Host, graceMs: 60000);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.False(host.IsRegisteredForMatchmaking);
			Assert.False(MatchmakingQueue.Shared.HasRestoredTicket(Host));
		}

		[Fact]
		public async Task AQueueBeingHandedOverKeepsItsTicketsWaiting()
		{
			UserSession host = Queued(Host);
			MatchmakingQueue.Shared.HoldFormation = true;

			RestoreTicket(Host, graceMs: 60000);
			await m_lobbies.DropUnclaimedRestoredMembersAsync();

			Assert.False(host.IsRegisteredForMatchmaking);
			Assert.True(MatchmakingQueue.Shared.HasRestoredTicket(Host));
		}

		// Records the group joins and the events sent to each group
		private sealed class RecordingHub : IHubContext<RealtimeHub, IRealtimeClient>, IHubClients<IRealtimeClient>, IGroupManager
		{
			public readonly ConcurrentBag<(string Connection, string Group)> Joined = new();
			public readonly ConcurrentBag<(string Group, string Method)> Sent = new();

			IHubClients<IRealtimeClient> IHubContext<RealtimeHub, IRealtimeClient>.Clients => this;
			IGroupManager IHubContext<RealtimeHub, IRealtimeClient>.Groups => this;

			public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
			{
				Joined.Add((connectionId, groupName));
				return Task.CompletedTask;
			}

			public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;

			private IRealtimeClient To(string group)
			{
				IRealtimeClient client = DispatchProxy.Create<IRealtimeClient, Recorder>();
				((Recorder)(object)client).Target = (group, Sent);
				return client;
			}

			public IRealtimeClient All => To("all");
			public IRealtimeClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => To("all");
			public IRealtimeClient Client(string connectionId) => To(connectionId);
			public IRealtimeClient Clients(IReadOnlyList<string> connectionIds) => To(String.Join(",", connectionIds));
			public IRealtimeClient Group(string groupName) => To(groupName);
			public IRealtimeClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => To(groupName);
			public IRealtimeClient Groups(IReadOnlyList<string> groupNames) => To(String.Join(",", groupNames));
			public IRealtimeClient User(string userId) => To(userId);
			public IRealtimeClient Users(IReadOnlyList<string> userIds) => To(String.Join(",", userIds));
		}

		public class Recorder : DispatchProxy
		{
			public (string Group, ConcurrentBag<(string, string)> Sent) Target;

			protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			{
				Target.Sent.Add((Target.Group, targetMethod!.Name));
				return Task.CompletedTask;
			}
		}
	}
}
