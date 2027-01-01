using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

// Who hears that a player changed their status, left a room or left the service
[Collection(AdminAreaCollection.Name)]
public class PresenceProbeTests
{
	private const long Player = 9_720_001;
	private const long Friend = 9_720_002;
	private const short RoomID = 3;
	private static readonly string s_room = RealtimeGroups.Channel(RoomID);

	[Fact]
	public void FriendsAreToldOfThePresenceAndAnInvisiblePlayerLooksOffline()
	{
		List<(string Group, string Method, object? Event)> sent = new();
		using IDisposable player = ChatDeliveryProbeTests.Joined(Player, "Player", RoomID);
		using IDisposable friend = ChatDeliveryProbeTests.Joined(Friend, "Friend", RoomID);
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Publish(Player);
			Assert.Empty(sent);

			ProbeServices.SocialSets.Update(Player, c => c.Friends.Add(Friend));
			Publish(Player);
			Assert.Equal((RealtimeGroups.User(Friend), "FriendPresence"), Assert.Single(sent.Select(s => (s.Group, s.Method))));
			FriendPresenceEvent told = (FriendPresenceEvent)sent[0].Event!;
			Assert.Equal((Player, true, PresenceActivity.Channel, (long?)RoomID), (told.UserId, told.Online, told.Activity, told.ChannelId));

			sent.Clear();
			SessionRegistry.Shared.GetSharedDataForUser(Player)!.PresenceStatus = PresenceStatus.Invisible;
			Publish(Player);
			told = (FriendPresenceEvent)Assert.Single(sent).Event!;
			Assert.Equal((Player, false, (long?)null), (told.UserId, told.Online, told.ChannelId));

			// with no list of their own left, the players here who have them as a friend are told
			player.Dispose();
			ProbeServices.SocialSets.Update(Friend, c => c.Friends.Add(Player));
			sent.Clear();
			Publish(Player);
			Assert.Equal((RealtimeGroups.User(Friend), "FriendPresence"), Assert.Single(sent.Select(s => (s.Group, s.Method))));
			Assert.False(((FriendPresenceEvent)sent[0].Event!).Online);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[Fact]
	public void JoiningALobbyLeavesTheRoomForTheOthersUnlessThePlayerIsInvisible()
	{
		List<(string Group, string Method, object? Event)> sent = new();
		using IDisposable player = ChatDeliveryProbeTests.Joined(Player, "Player", RoomID);
		UserSession session = SessionRegistry.Shared.GetUserDataCache()[EUserSessionType.GameClient][Player];
		ProbeServices.SocialSets.Update(Player, c => c.Friends.Add(Friend));
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			session.networkRoomID = -1;
			LeaveForLobby(session, -1);
			Assert.Empty(sent);

			LeaveForLobby(session, RoomID);
			Assert.Equal([(s_room, "MemberRemove"), (RealtimeGroups.User(Friend), "FriendPresence")], sent.Where(s => s.Event != null).Select(s => (s.Group, s.Method)));

			sent.Clear();
			SessionRegistry.Shared.GetSharedDataForUser(Player)!.PresenceStatus = PresenceStatus.Invisible;
			LeaveForLobby(session, RoomID);
			Assert.Equal([(RealtimeGroups.User(Friend), "FriendPresence")], sent.Where(s => s.Event != null).Select(s => (s.Group, s.Method)));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	private static void Publish(long userID) => ProbeServices.Presence.Publish(userID);
	private static void LeaveForLobby(UserSession session, short oldRoom) => ProbeServices.RoomMembers.LeaveForLobby(session, oldRoom);
}
