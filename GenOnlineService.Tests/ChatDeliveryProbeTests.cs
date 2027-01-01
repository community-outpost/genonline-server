using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// Who receives a room line, and who outside the room hears that it names them
[Collection(AdminAreaCollection.Name)]
public class ChatDeliveryProbeTests
{
	private const long Author = 9_720_001;
	private const long Blocked = 9_720_002;
	private const long Outside = 9_720_003;
	private const long BlockedOutside = 9_720_004;
	private const short RoomID = 1;
	private static readonly Database.ModerationActor s_console = new() { Kind = AuditActorKinds.Cli, Name = "console" };

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARoomLineSkipsBlockedMembersAndTellsTheMentionedOutsideTheRoom(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		db.Users.AddRange(User(Author, "Writer"), User(Blocked, "Rival"), User(Outside, "Visitor"), User(BlockedOutside, "Nuisance"));
		await db.SaveChangesAsync();
		db.Blocks.AddRange(new UserBlock { UserId = Author, BlockedUserId = Blocked }, new UserBlock { UserId = BlockedOutside, BlockedUserId = Author });
		await db.SaveChangesAsync();

		List<(string Group, string Method, object? Event)> sent = new();
		using IDisposable author = Joined(Author, "Writer", RoomID);
		using IDisposable blocked = Joined(Blocked, "Rival", RoomID);
		using IDisposable outside = Joined(Outside, "Visitor", 2);
		using IDisposable blockedOutside = Joined(BlockedOutside, "Nuisance", 2);
		RealtimeOut.Initialize(new Excluding(new LiveControlsRoomProbeTests.RecordingHub(sent)));
		try
		{
			var rooms = new GenOnlineService.Rooms.RoomService(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new GenOnlineService.Rooms.RoomRepository(), new ChatRepository(), new RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);
			await rooms.ReloadAsync(db);
			ChatSending sending = ProbeServices.Sending(new ProbeFactory(probe), rooms);
			sent.Clear();
			async Task<Result<SendMessageData>> Send(string content) =>
				await sending.SendAsync(await sending.ChannelAsync(RoomID, Author, ChatMessageTypes.Chat, content), Author, "Writer", 1, MessageType.Chat, content, new object());

			// the block list in the database counts for staff, who have none in memory; a connected player's is read from memory
			ProbeServices.SocialSets.Update(Author, c => c.Blocked.Add(Blocked));
			Result<SendMessageData> line = await Send("hello @Visitor#0001 and @Nuisance#0001 and @Rival");
			Assert.True(line.Ok, line.Code);
			Assert.Equal([($"{RealtimeGroups.Channel(RoomID)} but {Blocked}", "MessageCreate"), (RealtimeGroups.User(Outside), "MentionCreate")], sent.Select(s => (s.Group, s.Method)));
			Message told = (Message)sent[0].Event!;
			ChatMessage stored = await db.ChatMessages.AsNoTracking().SingleAsync();
			Assert.Equal((line.Data!.MessageId, stored.ID.ToString(), $"channel:{RoomID}", Author), (told.Id, told.Id, told.ChannelId, told.Author!.Id));
			Assert.Equal([Outside, BlockedOutside, Blocked], told.Mentions!);
			Assert.Same(told, ((MentionCreateEvent)sent[1].Event!).Message);

			// the second mention within the window stays silent, the line itself does not
			sent.Clear();
			Assert.True((await Send("again @Visitor#0001")).Ok);
			Assert.Equal(["MessageCreate"], sent.Select(s => s.Method));

			// a muted author leaves nothing behind
			sent.Clear();
			await ProbeServices.SanctionRows.AddSanction(db, Author, SanctionTypes.Mute, "spam", null, s_console);
			Assert.Equal(ErrorCodes.ChatMuted, (await Send("still here")).Code);
			Assert.Empty(sent);
			Assert.Equal(2, await db.ChatMessages.AsNoTracking().CountAsync());
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	private static User User(long id, string name) => new() { ID = id, Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };

	// A player with an open connection, named by their id, in a room
	internal static IDisposable Joined(long userID, string name, short room)
	{
		IDisposable connected = AgreementGateTests.Connected(userID, name);
		UserSession session = ProbeServices.Sessions.GetUserDataCache()[EUserSessionType.GameClient][userID];
		session.networkRoomID = room;
		var sockets = ((ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)typeof(SessionRegistry).GetField("m_dictWebsockets", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ProbeServices.Sessions)!)[EUserSessionType.GameClient];
		var context = new HubConnectionContext(new DefaultConnectionContext(userID.ToString()), new HubConnectionContextOptions { KeepAliveInterval = TimeSpan.FromMinutes(1) }, NullLoggerFactory.Instance);
		sockets[userID] = new RealtimeConnection(context, EUserSessionType.GameClient, userID, session);
		return new Undo(() =>
		{
			sockets.TryRemove(userID, out _);
			connected.Dispose();
		});
	}

	private sealed class Undo(Action action) : IDisposable
	{
		public void Dispose() => action();
	}

	// Names the connections a group send leaves out, which the recorder drops
	private sealed class Excluding(IHubContext<RealtimeHub, IRealtimeClient> hub) : IHubContext<RealtimeHub, IRealtimeClient>, IHubClients<IRealtimeClient>
	{
		IHubClients<IRealtimeClient> IHubContext<RealtimeHub, IRealtimeClient>.Clients => this;
		IGroupManager IHubContext<RealtimeHub, IRealtimeClient>.Groups => hub.Groups;

		public IRealtimeClient All => hub.Clients.All;
		public IRealtimeClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => hub.Clients.AllExcept(excludedConnectionIds);
		public IRealtimeClient Client(string connectionId) => hub.Clients.Client(connectionId);
		public IRealtimeClient Clients(IReadOnlyList<string> connectionIds) => hub.Clients.Clients(connectionIds);
		public IRealtimeClient Group(string groupName) => hub.Clients.Group(groupName);
		public IRealtimeClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => hub.Clients.Group($"{groupName} but {String.Join(",", excludedConnectionIds)}");
		public IRealtimeClient Groups(IReadOnlyList<string> groupNames) => hub.Clients.Groups(groupNames);
		public IRealtimeClient User(string userId) => hub.Clients.User(userId);
		public IRealtimeClient Users(IReadOnlyList<string> userIds) => hub.Clients.Users(userIds);
	}
}
