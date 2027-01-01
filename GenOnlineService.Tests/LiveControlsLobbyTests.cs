using GenOnlineService.Failover;
using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests
{
	// The lobby seam does the work, the staff controls only check the caller and map the status
	public class LiveControlsLobbyTests
	{
		private const long Host = 1;
		private const long Guest = 2;
		private const long Staff = 99;

		private static Lobby NewLobby(ELobbyState state = ELobbyState.GAME_SETUP)
		{
			LobbyLive live = new LobbyLive
			{
				Id = 10,
				Owner = Host,
				State = (int)state,
				Type = (int)ELobbyType.CustomGame,
				Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
				{
					SlotIndex = index,
					SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
					UserId = index == 0 ? Host : index == 1 ? Guest : -1
				}).ToList()
			};
			return ProbeServices.LobbyOf(live);
		}

		private static KickLobbyMemberCommand StaffKick(Lobby lobby, long target) => new(lobby.LobbyID, Staff, target, Staff: true);

		[Fact]
		public async Task StaffKickFromOutsideTheLobbyWithoutBeingHost()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.Success, await lobby.KickMemberAsync(StaffKick(lobby, Guest)));
			Assert.Null(lobby.GetMemberFromUserID(Guest));
			Assert.Empty(lobby.BannedUserIDs);
		}

		[Fact]
		public async Task StaffKickTheHostAndTheLobbyMovesToTheNextMember()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.Success, await lobby.KickMemberAsync(StaffKick(lobby, Host)));
			Assert.Null(lobby.GetMemberFromUserID(Host));
			Assert.Equal(Guest, lobby.Owner);
		}

		[Fact]
		public async Task StaffKickRefusesALobbyInGame()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.Equal(LobbyMembershipStatus.NotInSetup, await lobby.KickMemberAsync(StaffKick(lobby, Guest)));
			Assert.NotNull(lobby.GetMemberFromUserID(Guest));
		}

		[Fact]
		public async Task AMemberWhoIsNotHostStillCannotKick()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.ActorNotHost, await lobby.KickMemberAsync(new KickLobbyMemberCommand(lobby.LobbyID, Guest, Host)));
		}

		[Fact]
		public async Task CloseMarksALobbyInSetupCompleteAndNamesItsMembers()
		{
			Lobby lobby = NewLobby();
			(LobbyMembershipStatus status, long[] members) = await lobby.TryCloseInSetupAsync(_ => true);
			Assert.Equal(LobbyMembershipStatus.Success, status);
			Assert.Equal(new[] { Host, Guest }, members);
			Assert.Equal(ELobbyState.COMPLETE, lobby.State);
			Assert.Equal(LobbyMembershipStatus.NotInSetup, (await lobby.TryCloseInSetupAsync(_ => true)).Status);
		}

		[Fact]
		public async Task CloseRefusesALobbyInGame()
		{
			Lobby lobby = NewLobby(ELobbyState.INGAME);
			Assert.Equal(LobbyMembershipStatus.NotInSetup, (await lobby.TryCloseInSetupAsync(_ => true)).Status);
			Assert.Equal(ELobbyState.INGAME, lobby.State);
		}

		[Fact]
		public async Task CloseRefusesALobbyWithAMemberTheCallerMayNotRemove()
		{
			Lobby lobby = NewLobby();
			Assert.Equal(LobbyMembershipStatus.Outranked, (await lobby.TryCloseInSetupAsync(member => member != Guest)).Status);
			Assert.Equal(ELobbyState.GAME_SETUP, lobby.State);
		}

		private static readonly Database.ModerationActor s_staff = SanctionActions.ApiActorOf(Staff);

		[Fact]
		public async Task TheControlsNeedAReasonATargetAndALobbyOnThisCopy()
		{
			Assert.Equal(ErrorCodes.InvalidArgument, (await StaffLobbyControls.KickAsync(ProbeServices.StaffRoleMap, null!, null!, null, s_staff, 10, new StaffLobbyKickRequest { UserId = Guest })).Code);
			Assert.Equal(ErrorCodes.ModerationReasonTooLong, (await StaffLobbyControls.KickAsync(ProbeServices.StaffRoleMap, null!, null!, null, s_staff, 10, new StaffLobbyKickRequest { UserId = Guest, Reason = new string('x', ModerationManager.MaximumReasonLength + 1) })).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await StaffLobbyControls.KickAsync(ProbeServices.StaffRoleMap, null!, null!, null, s_staff, 10, new StaffLobbyKickRequest { UserId = Staff, Reason = "spam" })).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await StaffLobbyControls.CloseAsync(ProbeServices.StaffRoleMap, null!, null!, null, s_staff, 10, new StaffLobbyCloseRequest { Reason = " " })).Code);
			Assert.Equal(ErrorCodes.NotFound, (await StaffLobbyControls.CloseAsync(ProbeServices.StaffRoleMap, null!, null!, null, s_staff, 10, new StaffLobbyCloseRequest { Reason = "spam" })).Code);
		}

		[Fact]
		public void TheLobbyActionsAreAuditedWithLabels()
		{
			Assert.Equal("lobby_kick", ModerationActions.LobbyKick);
			Assert.Equal("lobby_close", ModerationActions.LobbyClose);
			Assert.Equal("Removed from a lobby", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.LobbyKick));
			Assert.Equal("Lobby closed", Portal.Client.PortalAuditActions.LabelOf(ModerationActions.LobbyClose));
		}
	}
}
