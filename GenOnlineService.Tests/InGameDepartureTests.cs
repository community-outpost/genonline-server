using System.Reflection;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	// A player whose realtime connection ran out its grace may still be playing: the others keep it as an anti-cheat peer
	public class InGameDepartureTests : IDisposable
	{
		// Ids no other test uses: the EOS ids are kept for the whole process
		private const long Host = 9101;
		private const long Guest = 9102;

		// Only a peer with an EOS id is registered with anti-cheat, so only such a peer is deregistered
		public InGameDepartureTests()
		{
			SessionRegistry.Shared.ApplyMiddlewareIDForUser(Host, "eos-host", false);
			SessionRegistry.Shared.ApplyMiddlewareIDForUser(Guest, "eos-guest", false);
		}

		public void Dispose()
		{
			SessionRegistry.Shared.ClearMiddlewareIDForUser(Host);
			SessionRegistry.Shared.ClearMiddlewareIDForUser(Guest);
		}

		public class Recorder : DispatchProxy
		{
			public long UserID;
			public List<(long UserID, string Method)> Log = null!;

			protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
			{
				Log.Add((UserID, targetMethod!.Name));
				return Task.CompletedTask;
			}

			public static IRealtimeClient For(long userID, List<(long UserID, string Method)> log)
			{
				IRealtimeClient client = Create<IRealtimeClient, Recorder>();
				Recorder recorder = (Recorder)(object)client;
				recorder.UserID = userID;
				recorder.Log = log;
				return client;
			}
		}

		private readonly List<(long UserID, string Method)> m_events = new();

		private Lobby NewLobby(ELobbyState state)
		{
			LobbyLive live = new LobbyLive
			{
				Id = 10,
				Owner = Host,
				State = (int)state,
				Type = (int)ELobbyType.CustomGame,
				StartPhase = "none",
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
				{
					SlotIndex = index,
					SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
					UserId = index == 0 ? Host : index == 1 ? Guest : -1,
					Side = 10 + index,
					Color = index,
					Team = index,
					StartPosition = index,
					JoinSequence = index < 2 ? index + 1 : 0
				}).ToList()
			};
			Lobby lobby = ProbeServices.LobbyOf(live);
			lobby.GameClientOf = member => Recorder.For(member.UserID, m_events);
			return lobby;
		}

		private bool HostDeregistered() => m_events.Contains((Host, nameof(IRealtimeClient.AnticheatDeregister)));

		[Fact]
		public async Task AnEndedGraceInAMatchKeepsTheAnticheatPeer()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.True(await lobby.DropRestoredMemberAsync(Guest));
			Assert.False(HostDeregistered());
		}

		[Fact]
		public async Task AnEndedGraceInSetupDeregistersTheAnticheatPeer()
		{
			Lobby lobby = NewLobby(ELobbyState.GAME_SETUP);
			Assert.True(await lobby.DropRestoredMemberAsync(Guest));
			Assert.True(HostDeregistered());
		}

		[Fact]
		public async Task LeavingAMatchDeregistersTheAnticheatPeer()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.NotNull(await lobby.RemoveMemberAsync(Guest));
			Assert.True(HostDeregistered());
		}

		[Fact]
		public async Task AnEndedGraceRemovalInAMatchKeepsTheAnticheatPeer()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.NotNull(await lobby.RemoveMemberAsync(Guest, graceEnded: true));
			Assert.False(HostDeregistered());
		}
	}
}
