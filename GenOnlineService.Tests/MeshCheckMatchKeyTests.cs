using System.Collections.Concurrent;
using System.Reflection;
using GenOnlineService.Failover;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests
{
	// A match binds every player's key, so the start gate counts a pair only once both hold each other's key
	public class MeshCheckMatchKeyTests
	{
		// A quick match starts the way the matchmaking bucket starts it, a check with no requester whose outcome becomes a countdown or a MeshIncomplete requeue
		[Fact]
		public async Task AQuickMatchWaitsForTheKeysAndThenStarts()
		{
			using MeshLobby mesh = new(974_101, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();
			Assert.NotEqual(0, checkID);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.Lobby.ProcessPendingFullMeshConnectivityChecks();

			Assert.Null(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
			Assert.True(mesh.Lobby.PendingFullMeshConnectivityChecks);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			Assert.Null(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: [mesh.Host]);

			Assert.True(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task KeysThatArriveOnTheRetryStillStartTheQuickMatch()
		{
			using MeshLobby mesh = new(974_111, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttemptAndRetry();
			Assert.Equal(2, mesh.Lobby.FullMeshCheckAttempt);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: [mesh.Host]);

			Assert.True(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task AQuickMatchPairThatNeverExchangesKeysFailsTheCheckSoEveryoneIsRequeued()
		{
			using MeshLobby mesh = new(974_121, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttemptAndRetry();

			// the link itself works, so the retry waits for the keys instead of signalling the pair again
			LobbyLive retried = mesh.Live();
			Assert.Empty(retried.PeerPairs);
			Assert.Contains(retried.ReportedConnections, pair => pair.SequenceEqual(new[] { mesh.Host, mesh.Guest }));
			Assert.Contains(retried.ReportedConnections, pair => pair.SequenceEqual(new[] { mesh.Guest, mesh.Host }));

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttempt();

			Assert.False(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
			Assert.Equal("missing_connections", mesh.Lobby.LastFullMeshCheckFailureReason);
			Assert.Empty(mesh.Live().PeerPairs);
		}

		[Fact]
		public async Task OneSidedKeysAreNotEnough()
		{
			using MeshLobby mesh = new(974_131, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttemptAndRetry();
			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttempt();

			Assert.False(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task AKeyedPeerThatIsNotConnectedDoesNotCount()
		{
			using MeshLobby mesh = new(974_141, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: [mesh.Host]);

			Assert.Null(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task AClientThatSendsNoKeyedListIsTakenAtItsConnectedListAsBefore()
		{
			using MeshLobby mesh = new(974_151, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: null);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: null);

			Assert.True(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task AClientThatSendsNoKeyedListStillFailsOnAMissingLink()
		{
			using MeshLobby mesh = new(974_161, ELobbyType.QuickMatch);
			long checkID = await mesh.Lobby.StartMeshCheckAsync();

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: null);
			await mesh.Report(mesh.Guest, connected: [], keyed: null);

			Assert.Null(await mesh.Lobby.GetValidatedMeshCheckResultAsync(checkID));
		}

		[Fact]
		public async Task ACustomLobbyStartWaitsForTheKeysBeforeItsCountdown()
		{
			using MeshLobby mesh = new(974_171, ELobbyType.CustomGame);
			Assert.Equal(Lobby.EStartResult.Begun, (await mesh.Lobby.BeginStartAsync(mesh.Host)).Result);
			Assert.Equal("mesh_check", mesh.Live().StartPhase);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.Lobby.ProcessPendingFullMeshConnectivityChecks();
			Assert.Equal("mesh_check", mesh.Live().StartPhase);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: [mesh.Host]);

			Assert.Equal("countdown", mesh.Live().StartPhase);
			Assert.Equal(ELobbyState.COUNTDOWN, mesh.Lobby.State);
		}

		[Fact]
		public async Task ACustomLobbyWhosePlayersNeverExchangeKeysDoesNotStart()
		{
			using MeshLobby mesh = new(974_181, ELobbyType.CustomGame);
			await mesh.Lobby.BeginStartAsync(mesh.Host);

			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttemptAndRetry();
			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: []);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);
			await mesh.EndAttempt();

			Assert.Equal("none", mesh.Live().StartPhase);
			Assert.Equal(ELobbyState.GAME_SETUP, mesh.Lobby.State);
			Assert.Equal("mesh_incomplete", mesh.Lobby.LastFullMeshCheckFailureReason);
		}

		[Fact]
		public async Task AKeyLostDuringTheCountdownCancelsItAsAnIncompleteMesh()
		{
			using MeshLobby mesh = new(974_191, ELobbyType.CustomGame);
			await mesh.Lobby.BeginStartAsync(mesh.Host);
			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: [mesh.Guest]);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: [mesh.Host]);
			Assert.Equal("countdown", mesh.Live().StartPhase);

			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: []);

			Assert.Equal("none", mesh.Live().StartPhase);
			Assert.Equal(ELobbyState.GAME_SETUP, mesh.Lobby.State);
			Assert.Equal(nameof(CountdownCancelReason.MeshIncomplete), mesh.Lobby.LastFullMeshCheckFailureReason);
		}

		[Fact]
		public async Task ACountdownOfClientsThatSendNoKeyedListRunsAsBefore()
		{
			using MeshLobby mesh = new(974_201, ELobbyType.CustomGame);
			await mesh.Lobby.BeginStartAsync(mesh.Host);
			await mesh.Report(mesh.Host, connected: [mesh.Guest], keyed: null);
			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: null);
			Assert.Equal("countdown", mesh.Live().StartPhase);

			await mesh.Report(mesh.Guest, connected: [mesh.Host], keyed: null);

			Assert.Equal("countdown", mesh.Live().StartPhase);
		}

		// Two humans, the host in slot 0 and a ready guest in slot 1, each with a session on an open game connection
		private sealed class MeshLobby : IDisposable
		{
			private static readonly FieldInfo s_Sockets = typeof(SessionRegistry).GetField("m_dictWebsockets", BindingFlags.NonPublic | BindingFlags.Instance)!;
			private static readonly PropertyInfo s_TimeStart = typeof(Lobby).GetProperty(nameof(Lobby.TimeStartFullMeshChecks))!;
			private static readonly FieldInfo s_TimeToRetry = typeof(Lobby).GetField("m_TimeToRetryFullMeshChecks", BindingFlags.NonPublic | BindingFlags.Instance)!;

			private readonly Dictionary<long, (UserSession Session, RealtimeConnection Socket)> m_players = new();

			public long Host { get; }
			public long Guest { get; }
			public Lobby Lobby { get; }

			public MeshLobby(long host, ELobbyType type)
			{
				Host = host;
				Guest = host + 1;
				Lobby = ProbeServices.LobbyOf(new LobbyLive
				{
					Id = host,
					Owner = Host,
					State = (int)ELobbyState.GAME_SETUP,
					Type = (int)type,
					StartPhase = "none",
					Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
					{
						SlotIndex = index,
						SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_CLOSED),
						UserId = index < 2 ? host + index : -1,
						Side = 10 + index,
						Color = index,
						Ready = index < 2,
						JoinSequence = index < 2 ? index + 1 : 0
					}).ToList()
				});

				var sockets = (ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)s_Sockets.GetValue(ProbeServices.Sessions)!;
				foreach (long userID in new[] { Host, Guest })
				{
					UserSession session = new UserSession(userID, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);
					HubConnectionContext context = new HubConnectionContext(new DefaultConnectionContext($"mesh-{userID}"), new HubConnectionContextOptions(), NullLoggerFactory.Instance);
					RealtimeConnection socket = new RealtimeConnection(context, EUserSessionType.GameClient, userID, session);
					sockets[EUserSessionType.GameClient][userID] = socket;
					Lobby.GetMemberFromUserID(userID)!.AttachSession(session);
					m_players[userID] = (session, socket);
				}
			}

			public Task Report(long userID, long[] connected, long[]? keyed)
			{
				(UserSession session, RealtimeConnection socket) = m_players[userID];
				return Lobby.StoreMeshResponseAsync(session, socket, new MeshCheckResponseRequest
				{
					MeshCheckId = Lobby.FullMeshCheckID,
					Attempt = Lobby.FullMeshCheckAttempt,
					Connected = connected,
					Keyed = keyed
				});
			}

			// moves the start of the attempt back past its window, as the clock would
			public async Task EndAttempt()
			{
				s_TimeStart.SetValue(Lobby, Environment.TickCount64 - FullMeshCheckSettings.AttemptWindowMs - 1);
				await Lobby.ProcessPendingFullMeshConnectivityChecks();
			}

			public async Task EndAttemptAndRetry()
			{
				int attempt = Lobby.FullMeshCheckAttempt;
				await EndAttempt();
				Assert.Equal(attempt + 1, Lobby.FullMeshCheckAttempt);
				s_TimeToRetry.SetValue(Lobby, Environment.TickCount64 - 1);
				await Lobby.ProcessPendingFullMeshConnectivityChecks();
				Assert.Equal(-1L, (long)s_TimeToRetry.GetValue(Lobby)!);
			}

			public LobbyLive Live() => Lobby.CaptureLiveLocked();

			public void Dispose()
			{
				var sockets = (ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)s_Sockets.GetValue(ProbeServices.Sessions)!;
				foreach ((long userID, (UserSession _, RealtimeConnection socket)) in m_players)
				{
					sockets[EUserSessionType.GameClient].TryRemove(new KeyValuePair<long, RealtimeConnection>(userID, socket));
				}
			}
		}
	}
}
