using Database;
using GenOnlineService.Catalog;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using GenOnlineService.Rooms;
using GenOnlineService.TextRules;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// What every connected player hears when staff send an announcement or change the message of the day, the word filter or the rooms
[Collection(AdminAreaCollection.Name)]
public class BroadcastNoticeProbeTests
{
	private const long Player = 9_700_001;
	private static readonly Database.ModerationActor s_staff = SanctionActions.ApiActorOf(42);

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnAnnouncementIsAuditedAndToldToEveryoneAndARefusedOneIsNot(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			foreach (string? refused in new[] { null, "  ", new string('a', 513) })
			{
				Assert.Equal(ErrorCodes.InvalidArgument, (await Announce(probe, refused)).Code);
			}
			Assert.Empty(sent);
			await using AppDbContext db = probe.Open();
			Assert.False(await db.AuditLog.AnyAsync());

			(int reached, string? code) = await Announce(probe, " Restart at noon ");
			Assert.Null(code);
			Assert.Equal(ProbeServices.Sessions.GetNumberOfUsersOnline(), reached);
			AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync();
			Assert.Equal((ModerationActions.Announcement, (long?)42, "Restart at noon"), (entry.Action, entry.ActorID, JsonDocument.Parse(entry.Details!).RootElement.GetProperty("message").GetString()));
			(string group, string method, object? told) = Assert.Single(sent);
			Assert.Equal(("all", nameof(IRealtimeClient.Notice), ErrorCodes.ServerAnnouncement), (group, method, ((NoticeEvent)told!).Code));
			Assert.Equal("{\"message\":\"Restart at noon\"}", JsonSerializer.Serialize(((NoticeEvent)told).Params, RealtimeJson.Create()));
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AChangedMessageOfTheDayReachesTheConnectedPlayersOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			await using AppDbContext db = probe.Open();
			Func<AppDbContext, Task> reload = Motd();
			db.ApplicationSettings.Add(new ApplicationSetting { Key = SettingKeys.Motd, Value = "\"Old\"", UpdatedBy = "probe", UpdatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
			await reload(db);
			sent.Clear();
			await reload(db);
			Assert.Empty(sent);

			await db.ApplicationSettings.Where(s => s.Key == SettingKeys.Motd).ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, "\"New\""));
			await reload(db);
			await reload(db);
			Assert.Equal("New", ((MotdUpdateEvent)Mine(sent, nameof(IRealtimeClient.MotdUpdate))!).Motd);
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AChangedWordFilterReachesTheConnectedPlayersOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			TextRuleService rules = Rules(probe);
			await rules.SeedAsync();
			await rules.ReloadAsync();
			sent.Clear();
			await rules.ReloadAsync();
			Assert.False((await rules.AddTermAsync(s_staff, new TextTermRequest { Term = " " })).Ok);
			Assert.Empty(sent);

			Assert.True((await rules.AddTermAsync(s_staff, new TextTermRequest { Term = "zorblax", Language = TextLanguages.English, Category = TextCategories.Insult, Severity = TextSeverities.Block, Match = TextMatchModes.Word })).Ok);
			await rules.ReloadAsync();
			Assert.Equal(rules.Current.ChatFilter.Revision, ((ChatFilterUpdateEvent)Mine(sent, nameof(IRealtimeClient.ChatFilterUpdate))!).Revision);
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AChangedRoomListReachesThePlayersAndMovesThoseInAHiddenRoom(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			await using AppDbContext db = probe.Open();
			db.ChatRooms.AddRange(new ChatRoomRow { ID = 0, Name = "All Games", Position = 0 }, new ChatRoomRow { ID = 1, Name = "General", ParentID = 0, Position = 1, IsDefault = true }, new ChatRoomRow { ID = 2, Name = "Cups", ParentID = 0, Position = 2 });
			await db.SaveChangesAsync();
			RoomService rooms = Rooms(probe);
			await rooms.ReloadAsync(db);
			await rooms.ReloadAsync(db);
			Assert.Empty(sent);

			UserSession session = ProbeServices.Sessions.GetUserDataCache()[EUserSessionType.GameClient][Player];
			session.networkRoomID = 2;
			await db.ChatRooms.Where(r => r.ID == 2).ExecuteUpdateAsync(u => u.SetProperty(r => r.Enabled, false));
			await rooms.ReloadAsync(db);

			ChannelsUpdateEvent update = (ChannelsUpdateEvent)Mine(sent, nameof(IRealtimeClient.ChannelsUpdate))!;
			Assert.Equal(rooms.Current.Channels(), update.Channels);
			Assert.Equal(1, session.networkRoomID);
		});
	}

	// The callers, apart from the checks above
	private static async Task<(int Reached, string? Code)> Announce(ProbeDatabase probe, string? message)
	{
		Result<AnnouncementResponse> sent = await new AnnouncementService(new ProbeFactory(probe), ProbeServices.Audit, ProbeServices.Broadcasts).SendAsync(s_staff, message);
		return (sent.Data?.DeliveredTo ?? 0, sent.Code);
	}

	private static Func<AppDbContext, Task> Motd() => new MotdUpdates(ProbeServices.Broadcasts, ProbeServices.SettingRows).ReloadAsync;

	private static TextRuleService Rules(ProbeDatabase probe) => new(new ProbeFactory(probe), new TextRuleRepository(ProbeServices.Audit), ProbeServices.Broadcasts, new GenOnlineService.Rules.RuleTextEvents(ProbeServices.RuleEvents));

	private static RoomService Rooms(ProbeDatabase probe) => new(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);

	private static object? Mine(List<(string Group, string Method, object? Event)> sent, string method) =>
		Assert.Single(sent, s => s.Group == RealtimeGroups.UserGame(Player) && s.Method == method).Event;

	internal static async Task Told(Func<List<(string Group, string Method, object? Event)>, Task> test, long player = Player)
	{
		List<(string Group, string Method, object? Event)> sent = new();
		using IDisposable connected = AgreementGateTests.Connected(player, "Listener");
		UserSession session = ProbeServices.Sessions.GetUserDataCache()[EUserSessionType.GameClient][player];
		var sockets = ((ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, RealtimeConnection>>)typeof(SessionRegistry).GetField("m_dictWebsockets", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ProbeServices.Sessions)!)[EUserSessionType.GameClient];
		var context = new HubConnectionContext(new DefaultConnectionContext("listener"), new HubConnectionContextOptions { KeepAliveInterval = TimeSpan.FromMinutes(1) }, NullLoggerFactory.Instance);
		sockets[player] = new RealtimeConnection(context, EUserSessionType.GameClient, player, session);
		RealtimeOut.Initialize(new QuietGroups(new LiveControlsRoomProbeTests.RecordingHub(sent)));
		try
		{
			await test(sent);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
			sockets.TryRemove(player, out _);
		}
	}

	// Moving a player between rooms changes groups, which the recorder has none of
	private sealed class QuietGroups(IHubContext<RealtimeHub, IRealtimeClient> hub) : IHubContext<RealtimeHub, IRealtimeClient>, IGroupManager
	{
		public IHubClients<IRealtimeClient> Clients => hub.Clients;
		public IGroupManager Groups => this;
		public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
	}
}
