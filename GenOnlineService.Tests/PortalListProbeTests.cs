using GenOnlineService.Portal.Client;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class PortalListProbeTests
{
	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		DateTime now = DateTime.UtcNow;
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, Email = name + "@example.org", EmailNormalized = NameNormalizer.Normalize(name + "@example.org"), CreatedAt = now, UpdatedAt = now };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLogReadsEveryPublicLineAndAnEndDayKeepsALateCommittedLine(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long sender = await AddUser(db, "Sniper", 1234);
		DateTime end = DateTime.UtcNow.AddDays(-3);
		// "late" is stamped before the end but committed after a line from after it, as a slow commit or another service copy writes it
		foreach ((string content, string kind, DateTime at) in new[] { ("before", ChatMessageKinds.Channel, end.AddMinutes(-10)), ("after", ChatMessageKinds.Lobby, end.AddMinutes(5)),
			("late", ChatMessageKinds.Match, end.AddMinutes(-1)), ("direct", ChatMessageKinds.Direct, end.AddMinutes(-2)), ("newest", ChatMessageKinds.Channel, end.AddDays(2)) })
		{
			db.ChatMessages.Add(new ChatMessage { Kind = kind, ChannelID = kind == ChatMessageKinds.Channel ? 1 : null, LobbyID = kind == ChatMessageKinds.Lobby ? 1 : null, MatchID = kind == ChatMessageKinds.Match ? 1 : null,
				RecipientID = kind == ChatMessageKinds.Direct ? sender : null, SenderID = sender, Type = ChatMessageTypes.Chat, Content = content, CreatedAt = at });
			await db.SaveChangesAsync();
		}

		Assert.Equal(["newest", "late", "after", "before"], (await new ChatLogRepository().GetLog(db, null, null, null, null, null, null, 50)).Select(m => m.Content));
		Assert.Equal(["late", "before"], (await new ChatLogRepository().GetLog(db, null, null, null, null, end, null, 50)).Select(m => m.Content));
		Assert.Equal(["late"], (await new ChatLogRepository().GetLog(db, null, null, null, end.AddMinutes(-5), end, null, 50)).Select(m => m.Content));
		Assert.Empty(await new ChatLogRepository().GetLog(db, null, null, null, null, end.AddDays(-1), null, 50));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePickerListsTheRoomsAndTheLobbiesAndMatchesThatChattedLast(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long host;
		await using (AppDbContext db = probe.Open())
		{
			host = await AddUser(db, "Host", 77);
			db.ChatRooms.Add(new ChatRoomRow { ID = 900, Name = "Closed room", Enabled = false });
			db.Matches.Add(new Match { Id = 5, Name = "Rush hour", MapName = "Tournament Desert", RosterType = "1v1", OwnerUserId = host, StartedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
			foreach ((string kind, long id) in new[] { (ChatMessageKinds.Match, 5L), (ChatMessageKinds.Lobby, 8L), (ChatMessageKinds.Channel, 1L), (ChatMessageKinds.Match, 5L), (ChatMessageKinds.Direct, 0L) })
			{
				db.ChatMessages.Add(new ChatMessage { Kind = kind, ChannelID = kind == ChatMessageKinds.Channel ? id : null, LobbyID = kind == ChatMessageKinds.Lobby ? id : null, MatchID = kind == ChatMessageKinds.Match ? id : null,
					RecipientID = kind == ChatMessageKinds.Direct ? host : null, SenderID = host, Type = ChatMessageTypes.Chat, Content = "hi", CreatedAt = DateTime.UtcNow });
				await db.SaveChangesAsync();
			}
		}

		PortalChatConversations found = await ProbeServices.ChatLogs(probe).ConversationsAsync();
		Assert.Contains(new PortalChatConversation { Conversation = "channel:900", Name = "Closed room", Detail = "disabled" }, found.Channels);
		Assert.Equal(["match:5", "lobby:8"], found.Recent.Select(c => c.Conversation));
		Assert.Equal("Rush hour", found.Recent[0].Name);
		Assert.Equal("Tournament Desert · host Host#0077", found.Recent[0].Detail);
		Assert.Equal("", found.Recent[1].Name);
		Assert.Null(found.Recent[1].Detail);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLiveLogReadsPublicLinesAfterTheCursorOldestFirst(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long sender = await AddUser(db, "Sniper", 1234);
		long friend = await AddUser(db, "Friend", 4321);
		DateTime old = DateTime.UtcNow.AddMinutes(-5);
		DateTime now = DateTime.UtcNow;

		var first = new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = sender, Type = ChatMessageTypes.Chat, Content = "first", CreatedAt = old };
		var second = new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = sender, Type = ChatMessageTypes.Chat, Content = "second", CreatedAt = old };
		var other = new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 2, SenderID = friend, Type = ChatMessageTypes.Chat, Content = "elsewhere", CreatedAt = now };
		var direct = new ChatMessage { Kind = ChatMessageKinds.Direct, SenderID = sender, RecipientID = friend, Type = ChatMessageTypes.Chat, Content = "private", CreatedAt = now };
		var third = new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = sender, Type = ChatMessageTypes.Chat, Content = "third", CreatedAt = now };
		foreach (ChatMessage message in new[] { first, second, other, direct, third })
		{
			db.ChatMessages.Add(message);
			await db.SaveChangesAsync();
		}

		Assert.Equal(third.ID, await new ChatLogRepository().LastMessageId(db));
		Assert.Equal(["second", "elsewhere", "third"], (await new ChatLogRepository().GetLogAfter(db, null, null, null, first.ID, null, 50)).Select(m => m.Content));
		Assert.Equal(["second", "third"], (await new ChatLogRepository().GetLogAfter(db, ChatMessageKinds.Channel, 1, null, first.ID, null, 50)).Select(m => m.Content));
		Assert.Equal(["elsewhere"], (await new ChatLogRepository().GetLogAfter(db, null, null, friend, 0, null, 50)).Select(m => m.Content));
		Assert.Equal(["elsewhere", "third"], (await new ChatLogRepository().GetLogAfter(db, null, null, null, 0, now.AddSeconds(-30), 50)).Select(m => m.Content));
		Assert.Equal(["first"], (await new ChatLogRepository().GetLogAfter(db, null, null, null, 0, null, 1)).Select(m => m.Content));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheConnectionReportsOfAPlayerPageNewestFirstWithTheirCount(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
		for (int i = 0; i < 5; i++)
		{
			db.ConnectionReports.Add(new ConnectionReport { ReporterID = i % 2 == 0 ? 10 : 20, TargetUserID = i % 2 == 0 ? 20 : 10, LobbyID = 7, Attempt = i + 1, CreatedAt = start, UpdatedAt = start.AddMinutes(i) });
		}
		db.ConnectionReports.Add(new ConnectionReport { ReporterID = 30, TargetUserID = 40, LobbyID = 7, CreatedAt = start, UpdatedAt = start.AddHours(1) });
		await db.SaveChangesAsync();

		(List<ConnectionReport> page, int total) = await new ConnectionReportRepository(ProbeServices.Audit).PageByPlayer(db, 10, 2, 2);
		Assert.Equal(5, total);
		Assert.Equal([3, 2], page.Select(r => r.Attempt));
		(List<ConnectionReport> last, _) = await new ConnectionReportRepository(ProbeServices.Audit).PageByPlayer(db, 10, 4, 2);
		Assert.Equal([1], last.Select(r => r.Attempt));
	}
}
