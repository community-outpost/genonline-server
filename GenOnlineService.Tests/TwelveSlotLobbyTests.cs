using GenOnlineService.Failover;
using GenOnlineService.Playlists;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests
{
	public class TwelveSlotLobbyTests
	{
		private const long Host = 1;
		private const long Guest = 2;

		private static Lobby Created(int maxPlayers) => new(SessionRegistry.Shared, new GenOnlineService.Realtime.RealtimeLobbyClients(SessionRegistry.Shared), null!, 10, new UserSession(Host, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0), "Lobby", ELobbyState.GAME_SETUP,
			"Map", "maps/Map.map", false, 10000, false, true, false, "", false, 1, 0, true, 300, new GameBuild("zh", 1, 2, EKnownAnticheatID.NONE), maxPlayers, ELobbyType.CustomGame);

		private static LobbyLive LiveOf(int slotCount, EPlayerType rest = EPlayerType.SLOT_OPEN) => new()
		{
			Id = 10,
			Owner = Host,
			State = (int)ELobbyState.GAME_SETUP,
			Type = (int)ELobbyType.CustomGame,
			Slots = Enumerable.Range(0, slotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index == 0 ? EPlayerType.SLOT_PLAYER : rest),
				UserId = index == 0 ? Host : -1
			}).ToList()
		};

		[Fact]
		public void EveryLobbyHasTwelveSlotsWithTheRestClosed()
		{
			Lobby lobby = Created(5);
			Assert.Equal(12, lobby.Members.Length);
			Assert.Equal(12, lobby.Members.Select(RealtimeLobbies.SlotOf).Count());
			Assert.Equal(5, lobby.Members.Count(m => m.SlotState == EPlayerType.SLOT_OPEN));
			Assert.All(lobby.Members.Skip(5), m => Assert.Equal(EPlayerType.SLOT_CLOSED, m.SlotState));
		}

		[Theory]
		[InlineData(SlotState.Open)]
		[InlineData(SlotState.AiEasy)]
		public void OpeningASlotAboveEightNeedsThePermission(SlotState state)
		{
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.ExtraSlotFailure(8, state, s_player)?.Code);
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.ExtraSlotFailure(11, state, s_player)?.Code);
			Assert.Null(RealtimeHub.ExtraSlotFailure(11, state, s_holder));
			Assert.Null(RealtimeHub.ExtraSlotFailure(7, state, s_player));
			Assert.Null(RealtimeHub.ExtraSlotFailure(11, SlotState.Closed, s_player));
		}

		[Fact]
		public void MoreThanEightPlayersCreatesTwelveSlotsWithTheRestClosed()
		{
			Lobby lobby = Created(10);
			Assert.Equal(12, lobby.Members.Length);
			Assert.Equal(10, lobby.Members.Count(m => m.SlotState == EPlayerType.SLOT_OPEN));
			Assert.All(lobby.Members.Skip(10), m => Assert.Equal(EPlayerType.SLOT_CLOSED, m.SlotState));
		}

		// a player role granted only the twelve slot permission, as staff would set it up in the role editor
		private static readonly RoleCatalog s_catalog = RoleCatalog.From(RoleCatalog.BuiltInDefinitions.Append(
			new RoleDefinition("host", "Host", null, null, 1500, false, new HashSet<string>([Permissions.LobbyTwelveSlots], StringComparer.Ordinal))));

		private static readonly IReadOnlyCollection<string> s_holder = s_catalog.PermissionsFor(["host"]);
		private static readonly IReadOnlyCollection<string> s_player = s_catalog.EveryoneRole.Permissions;

		[Theory]
		[InlineData(12, 8, 12)]
		[InlineData(9, 8, 9)]
		[InlineData(8, 8, 8)]
		[InlineData(2, 2, 2)]
		public void AnyMapIsAllowedButOnlyThePermissionOpensSlotsAboveEight(int mapPlayers, int playerOpens, int holderOpens)
		{
			Assert.Equal(playerOpens, RealtimeHub.OpenSlotsFor(mapPlayers, s_player));
			Assert.Equal(holderOpens, RealtimeHub.OpenSlotsFor(mapPlayers, s_holder));
		}

		[Fact]
		public void TheTwelveSlotPermissionIsGrantableToPlayersWithoutASecondFactor()
		{
			Assert.Contains(Permissions.LobbyTwelveSlots, Permissions.Human);
			Assert.Contains(PermissionCatalog.Entries, e => e.Name == Permissions.LobbyTwelveSlots);
			Assert.False(s_catalog.NeedsTwoFactor("host"));
			Assert.True(Permissions.AnyNeedsTwoFactor([Permissions.LobbyTwelveSlots, Permissions.ModerationKick]));
		}

		[Fact]
		public void AnyoneCanJoinATwelveSlotLobby()
		{
			Lobby lobby = Lobby.FromLive(LiveOf(12));
			Assert.Equal(LobbyMembershipStatus.Success, lobby.ValidateJoin(new JoinLobbyCommand(10, Guest, EUserSessionType.GameClient, 0, true, null, lobby.Build)));
		}

		[Fact]
		public async Task FullTwelveSlotLobbyRefusesTheJoin()
		{
			Lobby lobby = Lobby.FromLive(LiveOf(12, EPlayerType.SLOT_CLOSED));
			UserSession guest = new(Guest, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);
			Assert.Equal(LobbyMembershipStatus.NoOpenSlot, await lobby.AddCreatorAsync(guest, "Guest", 0, 0, new UserLobbyPreferences()));
		}

		[Fact]
		public void PlaylistsStayAtEightPlayers()
		{
			PlaylistDraft playlist = new(5, "Duel", true, 2, 2, 1, false, -1, false, 0, [new MapDraft("Map", "Map", false, 2)]);
			Assert.Equal("desired_players", PlaylistRules.Check(playlist with { DesiredPlayers = 12 }));
			Assert.Equal("maps[0].max_players", PlaylistRules.Check(playlist with { Maps = [new MapDraft("Map", "Map", false, 12)] }));
			Assert.Null(PlaylistRules.Check(playlist with { Maps = [new MapDraft("Map", "Map", false, 2), new MapDraft("Big", "Big", false, 12) { Enabled = false }] }));
		}

		[Theory]
		[InlineData(8)]
		[InlineData(12)]
		public void LiveRecordWithEightOrTwelveSlotsLoads(int count)
		{
			Assert.Equal(count, Lobby.FromLive(LiveOf(count)).SlotCount);
		}

		[Fact]
		public void LiveRecordWithOtherSlotCountsIsRejected()
		{
			Assert.Throws<FormatException>(() => Lobby.FromLive(LiveOf(9)));
		}

		[Fact]
		public void TheTwelveGenOnlineColorsAreAccepted()
		{
			Assert.Null(RealtimeHub.SlotFieldFailure(null, 11, default, null, "", 12));
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.SlotFieldFailure(null, 12, default, null, "", 12)?.Code);
		}

		[Fact]
		public void SlotFieldsFollowTheLobbySlotCount()
		{
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.SlotFieldFailure(null, null, default, 8, "", 8)?.Code);
			Assert.Null(RealtimeHub.SlotFieldFailure(null, null, default, 11, "", 12));
			Assert.Equal(ErrorCodes.InvalidArgument, RealtimeHub.SlotFieldFailure(null, null, new Optional<int?>(4), null, "", 8)?.Code);
			Assert.Null(RealtimeHub.SlotFieldFailure(null, null, new Optional<int?>(5), null, "", 12));
		}
	}
}
