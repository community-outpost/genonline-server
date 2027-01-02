using GenOnlineService.Contracts;
using System.Text;
using System.Text.Json;
using GenOnlineService.Failover;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using GenOnlineService.Rooms;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GenOnlineService.Tests;

public class PortalWebChatFeedTests
{
	private static readonly DateTime s_now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

	private static PortalWebChatLine Line(long id, string conversation = "channel:0", long sender = 5, string severity = "", string kind = PortalWebChatHit.Filter, int seconds = 0) => new()
	{
		Line = new PortalChatLogLine { Id = id, Conversation = conversation, Text = "text " + id, CreatedAt = s_now.AddSeconds(seconds), Sender = new PortalChatLogSender { Id = sender, Name = "P" + sender } },
		Hits = severity.Length == 0 ? [] : [new PortalWebChatHit { Start = 0, End = 4, Kind = kind, Severity = severity }]
	};

	[Fact]
	public void LinesStayInOrderAndALineSentAgainReplacesTheOneShown()
	{
		var feed = new PortalWebChatFeed();
		Assert.False(feed.IsLoaded("channel:0"));
		(PortalWebChatLine line, bool isNew)? live = feed.Read("data: " + JsonSerializer.Serialize(Line(9), PortalJson.Options), s_now);
		Assert.True(live!.Value.isNew);
		feed.Seed("channel:0", [Line(9), Line(8), Line(3)]);
		Assert.Equal([3, 8, 9], feed.Lines("channel:0").Select(l => l.Id));

		PortalWebChatLine deleted = Line(8) with { Line = Line(8).Line with { Deleted = true } };
		Assert.False(feed.Read("data: " + JsonSerializer.Serialize(deleted, PortalJson.Options), s_now)!.Value.New);
		Assert.True(feed.Lines("channel:0")[1].Line.Deleted);
		Assert.Empty(feed.Lines("channel:1"));

		// a removed line that was never loaded stays away
		Assert.False(feed.Read("data: " + JsonSerializer.Serialize(deleted with { Line = deleted.Line with { Id = 2 } }, PortalJson.Options), s_now)!.Value.New);
		Assert.Equal([3, 8, 9], feed.Lines("channel:0").Select(l => l.Id));
	}

	[Fact]
	public void TheResumePointOnlyMovesForward()
	{
		var feed = new PortalWebChatFeed();
		Assert.Null(feed.ResumeAfter(s_now));
		feed.Seed("channel:0", [Line(30)]);
		Assert.Equal(30, feed.ResumeAfter(s_now));
		void Event(string id, int seconds)
		{
			Assert.Null(feed.Read("id: " + id, s_now.AddSeconds(seconds)));
			Assert.Null(feed.Read("", s_now.AddSeconds(seconds)));
		}
		Event("40", 0);
		Event("12", 1);
		Assert.Null(feed.Read(": ping", s_now));
		// cut off before its end, so it has to come again
		Assert.Null(feed.Read("id: 41", s_now));
		Assert.Equal(40, feed.LastId);
		Event("50", 20);
		Event("60", 40);
		Assert.Equal(40, feed.ResumeAfter(s_now.AddSeconds(41)));
		Assert.Equal(50, feed.ResumeAfter(s_now.AddSeconds(50)));
		Assert.Equal(60, feed.ResumeAfter(s_now.AddSeconds(90)));
	}

	[Fact]
	public void EndedMatchesAreForgottenAndLongRoomsAreCut()
	{
		var feed = new PortalWebChatFeed();
		foreach (string conversation in new[] { "match:1", "match:2", "match:3", "channel:0", "dm:4" })
		{
			feed.Seed(conversation, [Line(1, conversation, severity: "low")]);
		}
		feed.Put("match:3", Line(2, "match:3", seconds: 280));
		Assert.Equal(["match:1"], feed.Forget(new HashSet<string> { "match:2" }, null, s_now.AddSeconds(300)));
		Assert.False(feed.IsLoaded("match:1"));
		Assert.Equal((0, 1), (feed.Flagged("match:1"), feed.Flagged("match:2")));

		feed.Seed("channel:0", Enumerable.Range(2, PortalWebChatFeed.Cap).Select(i => Line(i)));
		Assert.True(feed.Trim("channel:0"));
		Assert.False(feed.Trim("channel:0"));
		Assert.Equal((PortalWebChatFeed.Cap, 0), (feed.Lines("channel:0").Count, feed.Flagged("channel:0")));
	}

	[Fact]
	public void MildAlertsNeverPushOutASeriousOneAndAWorseTranslationAlertsAgain()
	{
		var alerts = new PortalWebChatAlerts();
		alerts.Add(Line(1, severity: "high"), 1);
		for (int i = 2; i < PortalWebChatAlerts.Cap + 50; i++)
		{
			alerts.Add(Line(i, sender: i + 100, severity: "low", seconds: i), 1);
		}
		Assert.Equal(PortalWebChatAlerts.Cap, alerts.Items.Count);
		Assert.Contains(alerts.Items, a => a.LineId == 1);

		alerts.Clear();
		alerts.Add(Line(900, severity: "low"), 1);
		alerts.MarkRead();
		PortalWebChatAlert worse = alerts.Add(Line(900, severity: "high"), 1)!;
		Assert.Equal((1, "high", false), (worse.Times, worse.Severity, worse.Read));
		Assert.Null(alerts.Add(Line(900, severity: "high"), 1));
		Assert.Single(alerts.Items);
	}

	[Fact]
	public void RepeatsOfOnePlayerCountUpAndKeepTheWorstSeverity()
	{
		var alerts = new PortalWebChatAlerts();
		Assert.Null(alerts.Add(Line(1), 1));
		Assert.Null(alerts.Add(Line(2, sender: 1, severity: "high"), 1));
		Assert.NotNull(alerts.Add(Line(3, severity: "high"), 1));
		Assert.Null(alerts.Add(Line(3, severity: "high"), 1));
		alerts.MarkRead();
		PortalWebChatAlert again = alerts.Add(Line(4, severity: "low", seconds: 60), 1)!;
		Assert.Equal((2, "high", true), (again.Times, again.Severity, again.Read));
		Assert.Single(alerts.Items);

		alerts.Add(Line(5, severity: "low", seconds: 400), 1);
		alerts.Add(Line(6, "channel:1", severity: "low", seconds: 400), 1);
		alerts.Add(Line(7, severity: "low", kind: PortalWebChatHit.Suspected, seconds: 400), 1);
		Assert.Equal(4, alerts.Items.Count);

		// the worse translation of a line that was counted does not count it again
		var upgraded = new PortalWebChatAlerts();
		upgraded.Add(Line(1, severity: "low"), 1);
		upgraded.Add(Line(2, severity: "low", seconds: 10), 1);
		PortalWebChatAlert worse = upgraded.Add(Line(1, severity: "high"), 1)!;
		Assert.Equal((2, "high"), (worse.Times, worse.Severity));
	}

	[Fact]
	public void AlertsOfConversationsTheUserMayNotReadAnyMoreGoAway()
	{
		var alerts = new PortalWebChatAlerts();
		string[] rooms = ["channel:0", "dm:4", "dm:5", "group:7", "group:8", "lobby:3", "match:9"];
		for (int i = 0; i < rooms.Length; i++)
		{
			alerts.Add(Line(i + 1, rooms[i], severity: "high"), 1);
		}
		alerts.Restrict(new HashSet<string> { "group:7", "group:8" }, true);
		Assert.Equal(rooms.Length, alerts.Items.Count);
		alerts.Restrict(new HashSet<string> { "group:7" }, false);
		// the page asks the server about the private chats that the list leaves out
		Assert.Equal(["dm:5"], alerts.UnlistedDirect(new HashSet<string> { "group:7", "dm:4" }));
		alerts.Forget("dm:5");
		Assert.Equal(["channel:0", "dm:4", "group:7"], alerts.Items.Select(a => a.Conversation).Order());
	}

	[Fact]
	public void AHeldLineThatTheHistoryLeavesOutMakesWayForTheOlderOnes()
	{
		var feed = new PortalWebChatFeed();
		feed.Seed("group:7", [Line(5, "group:7") with { Held = true }, Line(300, "group:7") with { Held = true }, Line(301, "group:7") with { Held = true }]);
		// a line that came after the read was asked for stays
		var newest = new PortalWebChatPage { Messages = [Line(299, "group:7"), Line(200, "group:7")], HasMore = true };
		Assert.Empty(feed.Reveal("group:7", 300, newest));
		Assert.Equal([5, 301], feed.Lines("group:7").Select(l => l.Id));
		Assert.Equal(5, Assert.Single(feed.Reveal("group:7", 5, new PortalWebChatPage { Messages = [Line(5, "group:7")] })).Id);
	}

	[Fact]
	public void LateHistoryNeverTakesATranslationOrARemovalAway()
	{
		var feed = new PortalWebChatFeed();
		PortalWebChatLine Changed(long id, string? translation = null, bool deleted = false) => Line(id) with { Line = Line(id).Line with { Translation = translation, Deleted = deleted } };
		feed.Put("channel:0", Changed(5, "hello"));
		feed.Put("channel:0", Changed(6, deleted: true));
		feed.Put("channel:0", Changed(7, "kept"));
		feed.Put("channel:0", Line(8));
		feed.Seed("channel:0", [Changed(8, "later"), Changed(7, deleted: true), Line(6), Line(5), Line(4)]);
		Assert.Equal([(4, null, false), (5, "hello", false), (6, null, true), (7, null, true), (8, "later", false)], feed.Lines("channel:0").Select(l => (l.Id, l.Line.Translation, l.Line.Deleted)));
	}

	[Fact]
	public void ALineSentAgainKeepsItsTranslationAndARemovalIsFinal()
	{
		var feed = new PortalWebChatFeed();
		PortalWebChatLine translated = Line(5) with { Line = Line(5).Line with { Translation = "i will find you" }, TranslationHits = Line(5, severity: "high").Hits };
		feed.Put("channel:0", translated);
		// a reconnect replays the line without the translation, which the host does not store for a private line
		Assert.False(feed.Put("channel:0", Line(5)));
		PortalWebChatLine kept = Assert.Single(feed.Lines("channel:0"));
		Assert.Equal("i will find you", kept.Line.Translation);
		Assert.NotEmpty(kept.TranslationHits);

		feed.Put("channel:0", Line(5) with { Line = Line(5).Line with { Deleted = true, Text = "" } });
		// the answer of a translation that was asked for before the removal
		feed.Put("channel:0", translated);
		PortalWebChatLine removed = Assert.Single(feed.Lines("channel:0"));
		Assert.Equal((true, "", null), (removed.Line.Deleted, removed.Line.Text, removed.Line.Translation));
		Assert.Empty(removed.TranslationHits);
	}

	[Fact]
	public void ARemovalHeardBeforeItsHistoryArrivesIsKept()
	{
		var feed = new PortalWebChatFeed();
		PortalWebChatLine gone = Line(5) with { Line = Line(5).Line with { Deleted = true, Text = "" } };
		(PortalWebChatLine Line, bool New)? read = feed.Read("data: " + JsonSerializer.Serialize(gone, PortalJson.Options), s_now);
		Assert.False(read!.Value.New);
		Assert.Empty(feed.Lines("channel:0"));
		// this answer was read from the database before the removal
		feed.Seed("channel:0", [Line(4), Line(5)]);
		Assert.Equal([false, true], feed.Lines("channel:0").Select(l => l.Line.Deleted));
		Assert.Equal("", feed.Lines("channel:0")[1].Line.Text);
	}

	[Fact]
	public void ALineThatAFullRoomDroppedIsNotNewWhenItComesAgain()
	{
		var feed = new PortalWebChatFeed();
		bool New(long id) => feed.Read("data: " + JsonSerializer.Serialize(Line(id), PortalJson.Options), s_now)!.Value.New;
		Assert.All(Enumerable.Range(1, PortalWebChatFeed.Cap + 1), i => Assert.True(New(i)));
		Assert.True(feed.Trim("channel:0"));
		Assert.False(New(1));
		Assert.True(New(PortalWebChatFeed.Cap + 2));
	}

	[Fact]
	public void AConversationWaitsForTheNewestLineOfTheHostBeforeItIsRead()
	{
		var feed = new PortalWebChatFeed();
		Assert.True(feed.IsCurrent("dm:4", null));
		Assert.False(feed.IsCurrent("dm:4", s_now));
		feed.Seed("dm:4", [Line(1, "dm:4")]);
		DateTime at = feed.Lines("dm:4")[0].Line.CreatedAt;
		Assert.True(feed.IsCurrent("dm:4", at));
		Assert.False(feed.IsCurrent("dm:4", at.AddSeconds(1)));
		// a line that was removed before it came is not shown and holds nothing up
		PortalWebChatLine gone = Line(2, "dm:4", seconds: 5) with { Line = Line(2, "dm:4", seconds: 5).Line with { Deleted = true, Text = "" } };
		feed.Read("data: " + JsonSerializer.Serialize(gone, PortalJson.Options), s_now);
		Assert.True(feed.IsCurrent("dm:4", gone.Line.CreatedAt));
		Assert.Equal((2, null), (feed.Newest("dm:4"), feed.Newest("dm:5")));
	}

	[Fact]
	public void AWorseHitOfTheOtherKindReplacesTheAlertOfItsLine()
	{
		var alerts = new PortalWebChatAlerts();
		alerts.Add(Line(1, severity: "low", kind: PortalWebChatHit.Suspected), 1);
		alerts.MarkRead();
		alerts.Add(Line(1, severity: "high"), 1);
		PortalWebChatAlert one = Assert.Single(alerts.Items);
		Assert.Equal((PortalWebChatHit.Filter, "high", 1, false), (one.Kind, one.Severity, one.Times, one.Read));
	}

	[Fact]
	public void AnAlertLosesTheTextOfADeletedLine()
	{
		var alerts = new PortalWebChatAlerts();
		alerts.Add(Line(1, severity: "high"), 1);
		Assert.False(alerts.Removed(Line(1)));
		PortalWebChatLine gone = Line(1) with { Line = Line(1).Line with { Deleted = true, Text = "" } };
		Assert.True(alerts.Removed(gone));
		Assert.Equal("", Assert.Single(alerts.Items).Text);
		// nor does it keep one that nobody can take back
		alerts.Add(Line(9, severity: "high", seconds: 600), 1);
		alerts.DropTexts();
		Assert.Equal([null, ""], alerts.Items.Select(a => a.Text));
		Assert.False(alerts.Removed(gone with { Line = gone.Line with { Id = 2 } }));
	}

	[Fact]
	public void ANotificationNeverHoldsAPrivateMessage()
	{
		var alert = new PortalWebChatAlert { Conversation = "channel:1", Text = "the line" };
		Assert.Equal("the line", PortalWebChatText.NoticeOf(alert));
		foreach (string conversation in new[] { "dm:4", "group:7" })
		{
			Assert.DoesNotContain("the line", PortalWebChatText.NoticeOf(alert with { Conversation = conversation }));
		}
	}

	[Fact]
	public void TheTimeAwayCountsFromTheLastNewsOfTheStream()
	{
		var feed = new PortalWebChatFeed();
		Assert.Equal(0, feed.AwaySeconds(s_now));
		Assert.Equal(30, feed.AwaySeconds(s_now.AddSeconds(30)));
		feed.Read(": ping", s_now.AddSeconds(40));
		// a stream that broke right after it opened has not caught up
		feed.Read("id: 7", s_now.AddSeconds(50));
		feed.Read("", s_now.AddSeconds(50));
		Assert.Equal(20, feed.AwaySeconds(s_now.AddSeconds(60)));
		void Event(PortalWebChatLine line, int seconds)
		{
			feed.Read("id: " + line.Id, s_now.AddSeconds(seconds));
			feed.Read("data: " + JsonSerializer.Serialize(line, PortalJson.Options), s_now.AddSeconds(seconds));
			feed.Read("", s_now.AddSeconds(seconds));
		}
		// nor has one that broke among the removals it missed, only a new line comes after all of them
		Event(Line(5) with { Line = Line(5).Line with { Deleted = true, Text = "" } }, 55);
		Assert.Equal(20, feed.AwaySeconds(s_now.AddSeconds(60)));
		Event(Line(8), 58);
		Assert.Equal(2, feed.AwaySeconds(s_now.AddSeconds(60)));
		Assert.Equal(0, feed.AwaySeconds(s_now));
	}

	[Fact]
	public void TheBellCountsOnlyWhatTheUserSelected()
	{
		var alerts = new PortalWebChatAlerts();
		alerts.Add(Line(1, severity: "low"), 1);
		alerts.Add(Line(2, severity: "medium", seconds: 400), 1);
		var high = new PortalWebChatSettings { Severity = "low", AlertSeverity = "high" };
		Assert.Equal(0, alerts.Unread(high));
		Assert.Equal(0, alerts.Unread(new PortalWebChatSettings { Severity = "high" }));
		Assert.Equal(1, alerts.Unread(new PortalWebChatSettings { Severity = "medium" }));
		Assert.Equal(2, alerts.Unread(new PortalWebChatSettings { Severity = "low" }));

		alerts.Add(Line(3, severity: "high", seconds: 800), 1);
		Assert.Equal(1, alerts.Unread(high));
		Assert.Equal(0, alerts.Unread(high with { AlertKind = PortalWebChatHit.Suspected }));
		alerts.MarkRead();
		alerts.Add(Line(4, severity: "low", seconds: 830), 1);
		Assert.Equal(0, alerts.Unread(high));
	}

	[Fact]
	public void ATextIsCutAtItsMarksWithoutLosingACharacter()
	{
		PortalWebChatHit[] hits = [new() { Start = 4, End = 7 }, new() { Start = 6, End = 9 }, new() { Start = 20, End = 90 }];
		List<(string Text, PortalWebChatHit? Hit)> parts = PortalWebChatText.Parts("you bad person", hits).ToList();
		Assert.Equal(["you ", "bad", " person"], parts.Select(p => p.Text));
		Assert.Equal([false, true, false], parts.Select(p => p.Hit != null));
	}

	[Fact]
	public void ASearchFindsALobbyByItsNameItsMapAndItsPlayers()
	{
		var room = new PortalWebChatRoom { Name = "Pros only", Detail = "Tournament Desert", Players = [new PortalWebChatPlayer { Id = 4, Name = "Rex", Tag = "0012" }] };
		foreach (string found in new[] { "", " pros ", "desert", "rex#00" })
		{
			Assert.True(PortalWebChatText.Matches(room, found), found);
		}
		Assert.False(PortalWebChatText.Matches(room, "noobs"));
		Assert.Equal(4, PortalWebChatText.PlayerIn(room, "REX")!.Id);
		Assert.Null(PortalWebChatText.PlayerIn(room, " "));
	}

	[Fact]
	public async Task TheRoomListFoldsAGroupAndKeepsItsCountsAndTheOnlineListGroupsByRole()
	{
		PortalWebChatRoom[] rooms =
		[
			new() { Conversation = "channel:1", Kind = PortalWebChatKinds.Channel, Name = "General" },
			new() { Conversation = "lobby:7", Kind = PortalWebChatKinds.Lobby, Name = "Pros only", Detail = "Tournament Desert" },
			new() { Conversation = "lobby:8", Kind = PortalWebChatKinds.Lobby, Name = "Noobs" }
		];
		using var services = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
		await using var renderer = new Microsoft.AspNetCore.Components.Web.HtmlRenderer(services, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
		Task<string> Render<T>(Dictionary<string, object?> parameters) where T : Microsoft.AspNetCore.Components.IComponent =>
			renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(Microsoft.AspNetCore.Components.ParameterView.FromDictionary(parameters))).ToHtmlString());

		Dictionary<string, object?> list = new()
		{
			["Rooms"] = rooms, ["Current"] = "lobby:8", ["Folded"] = new[] { "Lobbies" },
			["Flagged"] = (Func<string, int>)(conversation => conversation == "lobby:7" ? 3 : 0), ["Unread"] = (Func<PortalWebChatRoom, int>)(room => room.Conversation == "channel:1" ? 2 : 0)
		};
		string folded = await Render<GenOnlineService.Portal.Client.Layout.StaffChatRoomList>(list);
		// a folded group shows its open conversation only, and the flagged lines of the hidden ones on its title
		Assert.Contains("data-room=\"channel:1\"", folded);
		Assert.Contains("data-room=\"lobby:8\"", folded);
		Assert.DoesNotContain("data-room=\"lobby:7\"", folded);
		Assert.Contains("aria-expanded=\"false\"", folded);
		Assert.Contains("go-chat-count-hits\" title=\"Flagged lines\">3<", folded);
		Assert.Contains("go-chat-count-quiet\" title=\"Unread lines\">2<", folded);
		Assert.DoesNotContain("Players", folded);

		// a search opens the folded groups and lists the players it found
		list["Search"] = "desert";
		list["Found"] = new[] { new PortalPlayerRow { Id = 5, Name = "Desertfox", Online = true } };
		string searched = await Render<GenOnlineService.Portal.Client.Layout.StaffChatRoomList>(list);
		Assert.Contains("data-room=\"lobby:7\"", searched);
		Assert.DoesNotContain("data-room=\"channel:1\"", searched);
		Assert.Contains("data-testid=\"chat-found\"", searched);

		var online = new PortalWebChatOnline { Members = [new() { Id = 1, Name = "Ann", Group = "staff", Badges = ["admin"] }, new() { Id = 2, Name = "Bob", Group = "players" }] };
		string members = await Render<GenOnlineService.Portal.Client.Layout.StaffChatOnlineList>(new() { ["Online"] = online });
		Assert.True(members.IndexOf("Staff (1)", StringComparison.Ordinal) is int staff and >= 0 && members.IndexOf("Players (1)", StringComparison.Ordinal) > staff, members);
		Assert.Contains("data-role=\"staff\"", members);
		Assert.Contains("No connected player has that name.", await Render<GenOnlineService.Portal.Client.Layout.StaffChatOnlineList>(new() { ["Online"] = online, ["Search"] = "zed" }));
	}

	[Fact]
	public void SuspectedPhrasesAreWholeWordsAndTheirMarksFitTheText()
	{
		string text = "I  will   kill you, idiot";
		IReadOnlyList<PortalWebChatHit> hits = StaffChatHits.Of(text, GenOnlineService.TextRules.TextRuleService.Defaults);
		Assert.Contains(hits, h => h.Kind == PortalWebChatHit.Suspected && h.Category == "threat" && text[h.Start..h.End] == "I  will   kill you");
		Assert.Contains(hits, h => text[h.Start..h.End] == "idiot");
		Assert.DoesNotContain(StaffChatHits.Of("a spicy flag, skys above", GenOnlineService.TextRules.TextRuleService.Defaults), h => h.Kind == PortalWebChatHit.Suspected);
		Assert.Empty(StaffChatHits.Of(null, GenOnlineService.TextRules.TextRuleService.Defaults));
	}
}

[Collection(AdminAreaCollection.Name)]
public class StaffWebChatTests
{
	private const string Base = "/api/v1/admin/webchat";

	private static readonly ChatRepository s_messages = new();

	private static JsonElement Json(PageResponse response) => JsonDocument.Parse(response.Body).RootElement;

	private static List<string> Texts(PageResponse response) => Json(response).GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("line").GetProperty("text").GetString()!).ToList();

	private static RoomService RoomsOf(ProbeDatabase probe) => new(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.Broadcasts, ProbeServices.Online, ProbeServices.Signals);

	private static async Task<RoomService> LoadedRooms(ProbeDatabase probe)
	{
		RoomService rooms = RoomsOf(probe);
		await using AppDbContext db = probe.Open();
		await rooms.ReloadAsync(db);
		return rooms;
	}

	private static async Task<(AdminBrowser Browser, long ID)> Person(ProbeDatabase probe, string name, string? role = null, RoomService? rooms = null)
	{
		var browser = new AdminBrowser(probe, services =>
		{
			if (rooms != null)
			{
				services.AddSingleton(rooms);
			}
		});
		string email = name.ToLowerInvariant() + "@example.org";
		await browser.SignUp(name, email);
		if (role != null)
		{
			await AdminArea.Grant(probe, email, role);
		}
		return (browser, (await PasswordPagesTests.UserByEmail(probe, email))!.ID);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffReadAndWriteOnlyWhatTheirAccountMay(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = RoomsOf(probe);
		(AdminBrowser moderator, long warden) = await Person(probe, "Warden", StaffRoles.Moderator, rooms);
		(AdminBrowser admin, long chief) = await Person(probe, "Chief", StaffRoles.Admin, rooms);
		(AdminBrowser player, long plain) = await Person(probe, "Plain", rooms: rooms);
		(_, long other) = await Person(probe, "Other", rooms: rooms);
		long staffGroup, foreignGroup, foreignLine, helpLine;
		int room;
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
			db.ChatRooms.Add(new ChatRoomRow { ID = 501, Name = "Probe room", Position = 500 });
			await db.SaveChangesAsync();
			await rooms.ReloadAsync(db);
			room = 501;
			staffGroup = (await ProbeServices.GroupChanges.CreateStaffGroup(db, chief, "Staff room", [StaffRoles.Moderator, StaffRoles.Admin], [])).Group.ID;
			foreignGroup = (await ProbeServices.GroupChanges.CreateGroup(db, plain, "Friends", [other])).Group.ID;
			await s_messages.InsertGroupMessage(db, foreignGroup, plain, ChatMessageTypes.Chat, "between friends");
			foreignLine = (await s_messages.InsertDirectMessage(db, plain, other, ChatMessageTypes.Chat, "between players")).ID;
			helpLine = (await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "help me please")).ID;
			await s_messages.InsertChannelMessage(db, room, plain, ChatMessageTypes.Chat, "i will kill you");
			await s_messages.InsertLobbyMessage(db, 880001, null, plain, ChatMessageTypes.Chat, "lobby talk");
		}
		Dictionary<string, string> csrf = await moderator.Csrf();
		Dictionary<string, string> adminCsrf = await admin.Csrf();

		// players and callers without a session are refused on every route
		foreach (string path in new[] { "/rooms", "/messages?conversation=channel:" + room, "/online", "/live" })
		{
			Assert.Equal(403, (await player.Get(Base + path)).Status);
			Assert.Equal(401, (await new AdminBrowser(probe).Get(Base + path)).Status);
		}
		Assert.Equal(400, (await moderator.SendJson("POST", Base + "/messages", new { conversation = "channel:" + room, content = "hi" })).Status);

		// a moderator has no chat.logs: public rooms and own conversations only
		List<JsonElement> listed = Json(await moderator.Get(Base + "/rooms")).GetProperty("rooms").EnumerateArray().ToList();
		Assert.Equal("staff", listed[0].GetProperty("kind").GetString());
		Assert.Contains(listed, r => r.GetProperty("conversation").GetString() == "group:" + staffGroup);
		Assert.Contains(listed, r => r.GetProperty("conversation").GetString() == "dm:" + plain && r.GetProperty("unread").GetInt32() == 1);
		Assert.DoesNotContain(listed, r => r.GetProperty("kind").GetString() is "lobby" or "match");
		Assert.DoesNotContain(listed, r => r.GetProperty("conversation").GetString() == "group:" + foreignGroup);
		Assert.Equal(403, (await moderator.Get(Base + "/messages?conversation=lobby:880001")).Status);
		Assert.Equal(403, (await moderator.Get(Base + "/messages?user_id=" + plain)).Status);
		PageResponse channel = await moderator.Get(Base + "/messages?conversation=channel:" + room);
		Assert.Equal(["i will kill you"], Texts(channel));
		Assert.Equal("threat", Json(channel).GetProperty("messages")[0].GetProperty("hits")[0].GetProperty("category").GetString());

		// no role opens the private chat of others
		foreach (AdminBrowser staff in new[] { moderator, admin })
		{
			Assert.Equal("group.not_member", AdminArea.ErrorOf(await staff.Get(Base + "/messages?conversation=group:" + foreignGroup)));
			Assert.Empty(Texts(await staff.Get(Base + "/messages?conversation=dm:" + other)));
			Assert.Equal(404, (await staff.SendJson("POST", $"{Base}/messages/{foreignLine}/translate", new { }, staff == admin ? adminCsrf : csrf)).Status);
			Assert.Equal("group.not_member", AdminArea.ErrorOf(await staff.SendJson("POST", Base + "/messages", new { conversation = "group:" + foreignGroup, content = "hi" }, staff == admin ? adminCsrf : csrf)));
		}

		JsonElement closed = Json(await admin.Get(Base + "/rooms")).GetProperty("rooms").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "lobby");
		Assert.Equal(("Lobby 880001", false), (closed.GetProperty("name").GetString(), closed.GetProperty("can_post").GetBoolean()));

		// chat.logs opens the lobby and the read is audited
		Assert.Equal(["lobby talk"], Texts(await admin.Get(Base + "/messages?conversation=lobby:880001")));
		Assert.Equal(["lobby talk", "i will kill you"], Texts(await admin.Get(Base + "/messages?user_id=" + plain)));
		Assert.Equal(400, (await admin.SendJson("POST", Base + "/messages", new { conversation = "lobby:880001", content = "hi" }, adminCsrf)).Status);

		// a direct message is read by both sides, writing to a stranger is audited, and reading clears the unread mark
		Assert.Equal(["help me please"], Texts(await moderator.Get(Base + "/messages?conversation=dm:" + plain)));
		Assert.Equal(200, (await moderator.SendJson("POST", Base + "/messages", new { conversation = "dm:" + plain, content = " what is wrong? " }, csrf)).Status);
		Assert.Equal(204, (await moderator.SendJson("POST", Base + "/read", new { conversation = "dm:" + plain, message_id = helpLine }, csrf)).Status);
		Assert.Equal(["what is wrong?", "help me please"], Texts(await moderator.Get(Base + "/messages?conversation=dm:" + plain)));

		Assert.Equal(200, (await admin.SendJson("POST", Base + "/messages", new { conversation = "group:" + staffGroup, content = "hello team" }, adminCsrf)).Status);
		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.ChatLogView));
			Assert.Equal(1, await db.AuditLog.CountAsync(a => a.Action == ModerationActions.StaffMessage));
			Assert.Equal(1, await ProbeServices.WebChat(probe).UnreadAsync(db, warden));
			Assert.Equal(0, await ProbeServices.WebChat(probe).UnreadAsync(db, chief));
		}

		// the public rooms keep the rate limit of the game for a sender without a connection
		for (int i = 0; i < 3; i++)
		{
			Assert.Equal(200, (await moderator.SendJson("POST", Base + "/messages", new { conversation = "channel:" + room, content = "line " + i }, csrf)).Status);
		}
		PageResponse limited = await moderator.SendJson("POST", Base + "/messages", new { conversation = "channel:" + room, content = "line 4" }, csrf);
		Assert.Equal("chat.rate_limited", AdminArea.ErrorOf(limited));
		Assert.Equal("chat.too_long", AdminArea.ErrorOf(await moderator.SendJson("POST", Base + "/messages", new { conversation = "group:" + staffGroup, content = new string('a', 141) }, csrf)));

		await using (AppDbContext db = probe.Open())
		{
			db.Sanctions.Add(new Sanction { UserID = warden, Type = SanctionTypes.Mute, Reason = "probe", CreatedAt = DateTime.UtcNow.AddMinutes(-1) });
			await db.SaveChangesAsync();
		}
		Assert.Equal("chat.muted", AdminArea.ErrorOf(await moderator.SendJson("POST", Base + "/messages", new { conversation = "group:" + staffGroup, content = "hi" }, csrf)));
		Assert.True(Json(await moderator.Get(Base + "/rooms")).GetProperty("muted").GetBoolean());

		// a session outlives the role, the access does not
		await using (AppDbContext db = probe.Open())
		{
			await db.UserRoles.Where(r => r.UserID == chief).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
		}
		Assert.Equal(403, (await admin.Get(Base + "/rooms")).Status);
		Assert.Equal(403, (await admin.SendJson("POST", Base + "/messages", new { conversation = "group:" + staffGroup, content = "still here" }, adminCsrf)).Status);
	}

	[Fact]
	public void AReconnectOfTheLiveStreamIsNotAuditedAgain()
	{
		const long reader = 990_000_033;
		DateTime now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
		StaffWebChatService webChat = ProbeServices.WebChat(factory: null!);
		Assert.Null(webChat.ViewingFrom(reader, 500, now));
		webChat.Viewing(reader, 500, now);

		Assert.Equal(500, webChat.ViewingFrom(reader, 500, now.AddSeconds(30)));
		Assert.Equal(500, webChat.ViewingFrom(reader, 620, now.AddSeconds(30)));
		// further back than the audit entry says, or after the page was away, it is a new viewing
		Assert.Null(webChat.ViewingFrom(reader, 499, now.AddSeconds(30)));
		Assert.Null(webChat.ViewingFrom(reader, 620, now + StaffWebChatService.ViewingGap));
		Assert.Null(webChat.ViewingFrom(reader + 1, 620, now.AddSeconds(30)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task GroupsCountTheirUnreadLinesAndNameTheirLastOne(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long me) = await Person(probe, "Reader");
		(_, long friend) = await Person(probe, "Friend");
		(_, long blocked) = await Person(probe, "Blocked");
		await using AppDbContext db = probe.Open();
		long busy = (await ProbeServices.GroupChanges.CreateGroup(db, me, "Busy", [friend, blocked])).Group.ID;
		long unreadOnly = (await ProbeServices.GroupChanges.CreateGroup(db, me, "Unread", [friend])).Group.ID;
		long quiet = (await ProbeServices.GroupChanges.CreateGroup(db, me, "Quiet", [friend])).Group.ID;
		ChatMessage read = await s_messages.InsertGroupMessage(db, busy, friend, ChatMessageTypes.Chat, "read");
		await s_messages.SetReadMarker(db, me, Database.Chat.GroupConversationKey(busy), read.ID);
		await s_messages.InsertGroupMessage(db, busy, me, ChatMessageTypes.Chat, "mine");
		ChatMessage removed = await s_messages.InsertGroupMessage(db, busy, friend, ChatMessageTypes.Chat, "removed");
		await db.ChatMessages.Where(m => m.ID == removed.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, DateTime.UtcNow));
		ChatMessage last = await s_messages.InsertGroupMessage(db, busy, friend, ChatMessageTypes.Chat, "unread");
		await s_messages.InsertGroupMessage(db, busy, blocked, ChatMessageTypes.Chat, "hidden");
		await s_messages.InsertGroupMessage(db, unreadOnly, friend, ChatMessageTypes.Chat, "one");
		ChatMessage two = await s_messages.InsertGroupMessage(db, unreadOnly, friend, ChatMessageTypes.Chat, "two");

		List<Database.GroupConversation> found = await s_messages.GetGroupConversations(db, me, [busy, unreadOnly, quiet], [blocked]);
		Assert.Equal([(busy, 1, (long?)last.ID), (unreadOnly, 2, two.ID), (quiet, 0, null)], found.Select(c => (c.GroupID, c.Unread, c.Last?.ID)));
		Assert.Equal(2, (await s_messages.GetGroupConversations(db, me, [busy], null)).Single().Unread);
		Assert.Empty(await s_messages.GetGroupConversations(db, me, [], [blocked]));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRoomsCarryTheWholeUnreadNumberOfTheSidebar(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = RoomsOf(probe);
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Admin, rooms);
		(_, long plain) = await Person(probe, "Plain", rooms: rooms);
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		await rooms.ReloadAsync(db);
		await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "the oldest one");
		async Task<PortalWebChatRooms> Rooms() => await ProbeServices.WebChat(probe, rooms: rooms).RoomsAsync(warden, DateTime.UtcNow, CancellationToken.None);
		Assert.Equal(1, (await Rooms()).Unread);

		// newer conversations push it off the list, and it still waits for an answer
		for (int i = 0; i < RealtimeHub.DirectConversationsMax; i++)
		{
			await s_messages.InsertDirectMessage(db, 770000 + i, warden, ChatMessageTypes.Chat, "newer");
		}
		PortalWebChatRooms full = await Rooms();
		Assert.DoesNotContain(full.Rooms, r => r.Conversation == Database.Chat.DirectConversationKey(plain));
		Assert.Equal(RealtimeHub.DirectConversationsMax + 1, full.Unread);
		Assert.Equal(await ProbeServices.WebChat(probe).UnreadAsync(db, warden), full.Unread);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLiveStreamSendsOwnConversationsOnlyAndALineAgainOnceItChanges(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		(_, long other) = await Person(probe, "Other");
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Roles.RunAsync(db);
		}

		long group;
		ChatMessage old, hidden;
		await using (AppDbContext db = probe.Open())
		{
			group = (await ProbeServices.GroupChanges.CreateGroup(db, plain, "Friends", [warden, other])).Group.ID;
			hidden = await s_messages.InsertGroupMessage(db, group, other, ChatMessageTypes.Chat, "from a blocked member");
			db.Blocks.Add(new UserBlock { UserId = warden, BlockedUserId = other, CreatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
			// the page read this line as history before its translation was there
			old = await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "buenas noches");
		}
		// the history hides the group line of a blocked member, so nobody translates it either
		var refused = await ProbeServices.WebChat(probe).TranslateAsync(new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = warden, Name = "user:" + warden, Source = ModerationSources.Api }, warden, hidden.ID);
		Assert.Equal((null, "not_found"), (refused.Line, refused.Failure?.Code));

		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var context = new DefaultHttpContext();
		var body = new MemoryStream();
		context.Response.Body = body;
		Task stream = ProbeServices.WebChat(probe).StreamAsync(new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = warden, Name = "user:" + warden, Source = ModerationSources.Api }, warden, old.ID, TimeSpan.Zero, context.Response, TimeProvider.System, stop.Token);
		string Written() => Encoding.UTF8.GetString(body.ToArray());
		async Task Until(Func<string, bool> done)
		{
			while (!done(Written()) && !stop.IsCancellationRequested)
			{
				await Task.Delay(50);
			}
			Assert.True(done(Written()), Written());
		}

		ChatMessage line;
		await using (AppDbContext db = probe.Open())
		{
			await s_messages.InsertDirectMessage(db, plain, other, ChatMessageTypes.Chat, "between players");
			await s_messages.InsertLobbyMessage(db, 880001, null, plain, ChatMessageTypes.Chat, "lobby talk");
			await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "for the warden");
			line = await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "hola amigos");
			await s_messages.InsertGroupMessage(db, group, plain, ChatMessageTypes.Chat, "to the group");
			await s_messages.InsertGroupMessage(db, group, other, ChatMessageTypes.Chat, "blocked again");
		}
		await Until(w => w.Contains("for the warden") && w.Contains("hola amigos") && w.Contains("to the group"));
		await using (AppDbContext db = probe.Open())
		{
			await db.ChatMessages.Where(m => m.ID == line.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.Translation, "hello friends"));
			await db.ChatMessages.Where(m => m.ID == old.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.Translation, "good night"));
			// a member who left gets nothing written after that, also before the stream loads the groups again
			await ProbeServices.GroupChanges.LeaveGroup(db, group, warden);
			await s_messages.InsertGroupMessage(db, group, plain, ChatMessageTypes.Chat, "after the warden left");
		}
		await Until(w => w.Contains("hello friends") && w.Contains("good night"));
		// a line of ten minutes ago that is removed now still reaches the open pages
		await using (AppDbContext db = probe.Open())
		{
			await db.ChatMessages.Where(m => m.ID == line.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddMinutes(-10)).SetProperty(m => m.DeletedAt, DateTime.UtcNow));
		}
		await Until(w => w.Contains("\"deleted\":true"));
		// however many lines were written since: this one is far behind the newest
		await using (AppDbContext db = probe.Open())
		{
			await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('chat_messages', 'id'), (SELECT max(id) + 20000 FROM chat_messages))");
			await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "much later");
		}
		await Until(w => w.Contains("much later"));
		await using (AppDbContext db = probe.Open())
		{
			await db.ChatMessages.Where(m => m.ID == old.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddDays(-1)).SetProperty(m => m.DeletedAt, DateTime.UtcNow));
		}
		await Until(w => w.Split("\"deleted\":true").Length == 3);
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);

		string written = Written();
		Assert.DoesNotContain("between players", written);
		Assert.DoesNotContain("lobby talk", written);
		Assert.DoesNotContain("blocked again", written);
		Assert.DoesNotContain("after the warden left", written);
		Assert.Equal(1, written.Split("buenas noches").Length - 1);
		Assert.Equal(1, written.Split("for the warden").Length - 1);
		Assert.Equal(2, written.Split("hola amigos").Length - 1);
	}

	// An empty live state without news
	private sealed class QuietStore : ILiveStateStore
	{
		public Task<LiveSnapshot> LoadAsync() => Task.FromResult(new LiveSnapshot(new Dictionary<string, string>(), new Dictionary<string, long>(), "0-0"));
		public Task<IReadOnlyList<LiveStreamEntry>> ReadAfterAsync(string position, int count) => Task.FromResult<IReadOnlyList<LiveStreamEntry>>([]);
		public Task<IReadOnlyList<LiveWriteResult>> WriteAsync(string copy, IReadOnlyList<LiveWrite> writes) => throw new NotSupportedException();
		public Task<IReadOnlyDictionary<string, long>> ClaimAsync(string copy, LiveClaim mode, string? owner, IReadOnlyList<string> ensure) => throw new NotSupportedException();
		public Task<string?> ReadAsync(string key) => throw new NotSupportedException();
		public Task PruneAsync(long olderThanMs) => throw new NotSupportedException();
	}

	// The time jumps at the first wait, so a stream ends after its first poll
	private sealed class JumpingClock(TimeSpan jump) : TimeProvider
	{
		private bool m_jumped;

		public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + (m_jumped ? jump : TimeSpan.Zero);

		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		{
			m_jumped = true;
			return base.CreateTimer(callback, state, dueTime, period);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task PrivateTextIsTranslatedOnlyWhenAllowedAndALateTranslationReachesTheOthers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Admin);
		(_, long second) = await Person(probe, "Second", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		ChatMessage secret = await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "Bien joue a vous");
		ChatMessage old = await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "Bien joue tout le monde");
		await db.ChatMessages.Where(m => m.ID == old.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddDays(-1)));
		static Database.ModerationActor Actor(long id) => new() { Kind = AuditActorKinds.User, UserID = id, Name = "user:" + id, Source = ModerationSources.Api };

		var handler = new ChatTranslationTests.FakeLibreTranslate(ChatTranslationTests.French);
		StaffWebChatService webChat = ProbeServices.WebChat(probe, translator: ChatTranslationTests.Translator(handler));
		var refused = await webChat.TranslateAsync(Actor(warden), warden, secret.ID);
		Assert.Equal((null, RestCodes.ServiceUnavailable), (refused.Line, refused.Failure?.Code));
		Assert.Equal(RestCodes.ServiceUnavailable, (await webChat.DraftAsync(warden, "Bien joue", "en", default)).Failure?.Code);
		Assert.Empty(handler.Requests);

		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var context = new DefaultHttpContext();
		var body = new MemoryStream();
		context.Response.Body = body;
		Task stream = webChat.StreamAsync(Actor(second), second, old.ID, TimeSpan.Zero, context.Response, TimeProvider.System, stop.Token);
		Assert.NotNull((await webChat.TranslateAsync(Actor(warden), warden, old.ID)).Line?.Line.Translation);
		while (!Encoding.UTF8.GetString(body.ToArray()).Contains("Good game everyone") && !stop.IsCancellationRequested)
		{
			await Task.Delay(50);
		}
		Assert.Contains("Good game everyone", Encoding.UTF8.GetString(body.ToArray()));
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);

		StaffWebChatService allowed = ProbeServices.WebChat(probe, translator: ChatTranslationTests.Translator(handler, forPrivate: true));
		Assert.NotNull((await allowed.TranslateAsync(Actor(warden), warden, secret.ID)).Line?.Line.Translation);
		Assert.Null((await allowed.DraftAsync(warden, "Bien joue", "en", default)).Failure);
	}

	// Runs a step once a text was written
	internal sealed class HookedBody(string text, Func<Task> step) : MemoryStream
	{
		private bool m_done;

		public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			await base.WriteAsync(buffer, cancellationToken);
			if (!m_done && Encoding.UTF8.GetString(ToArray()).Contains(text))
			{
				m_done = true;
				await step();
			}
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheStreamStopsInsideABatchOnceTheLogPermissionIsGone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long chief) = await Person(probe, "Chief", StaffRoles.Admin);
		(_, long plain) = await Person(probe, "Plain");
		await using AppDbContext db = probe.Open();
		// a moderator still opens the portal, so only the lost chat logs end the stream
		db.UserRoles.Add(new UserRole { UserID = chief, Role = StaffRoles.Moderator, Source = AuthoritySources.Local, GrantedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		await s_messages.InsertLobbyMessage(db, 880003, null, plain, ChatMessageTypes.Chat, "first lobby line");
		await s_messages.InsertLobbyMessage(db, 880003, null, plain, ChatMessageTypes.Chat, "second lobby line");

		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
		var context = new DefaultHttpContext();
		var body = new HookedBody("first lobby line", async () =>
		{
			await using AppDbContext other = probe.Open();
			await other.UserRoles.Where(r => r.UserID == chief && r.Role == StaffRoles.Admin).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(other);
			Assert.True(Permissions.OpensPortalArea(ProbeServices.StaffRoleMap.PermissionsOf(chief)));
		});
		context.Response.Body = body;
		await ProbeServices.WebChat(probe).StreamAsync(new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = chief, Name = "user:" + chief, Source = ModerationSources.Api }, chief, 0, TimeSpan.Zero, context.Response, TimeProvider.System, stop.Token);
		string written = Encoding.UTF8.GetString(body.ToArray());
		Assert.Contains("first lobby line", written);
		Assert.DoesNotContain("second lobby line", written);
	}

	private sealed class ShiftedClock : TimeProvider
	{
		public TimeSpan Shift { get; set; }

		public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALongLookBackChecksTheTimeTheRoleAndTheGroupAgain(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		long group = (await ProbeServices.GroupChanges.CreateGroup(db, plain, "Friends", [warden])).Group.ID;
		// more translated lines than one batch
		db.ChatMessages.AddRange(Enumerable.Range(0, StaffChatLogs.LiveBatch + 20).Select(i => new ChatMessage { Kind = ChatMessageKinds.Group, GroupID = group, SenderID = plain, Type = ChatMessageTypes.Chat, Content = "Salut", Translation = "[FR] Hi", CreatedAt = DateTime.UtcNow }));
		await db.SaveChangesAsync();
		long last = await new ChatLogRepository().LastMessageId(db);

		// the step runs right after the first line was written
		async Task<(int Lines, bool Ping)> Run(TimeProvider clock, Func<AppDbContext, Task> step)
		{
			using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
			var context = new DefaultHttpContext();
			var body = new HookedBody("[FR] Hi", async () =>
			{
				await using AppDbContext other = probe.Open();
				await step(other);
			});
			context.Response.Body = body;
			await ProbeServices.WebChat(probe).StreamAsync(new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = warden, Name = "user:" + warden, Source = ModerationSources.Api }, warden, last, TimeSpan.Zero, context.Response, clock, stop.Token);
			string written = Encoding.UTF8.GetString(body.ToArray());
			return (written.Split("[FR] Hi").Length - 1, written.Contains(": ping"));
		}

		var late = new ShiftedClock();
		Assert.Equal((1, false), await Run(late, _ =>
		{
			late.Shift = StaffWebChatService.LiveDuration;
			return Task.CompletedTask;
		}));
		Assert.Equal((StaffChatLogs.LiveBatch, false), await Run(new JumpingClock(StaffWebChatService.LiveDuration * 2), other => other.ChatGroupMembers.Where(m => m.GroupID == group && m.UserID == warden).ExecuteDeleteAsync()));
		db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = group, UserID = warden, JoinedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		Assert.Equal((1, false), await Run(TimeProvider.System, async other =>
		{
			await other.UserRoles.Where(r => r.UserID == warden).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(other);
		}));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AChatIsReadOnlyUpToTheLineThePageHas(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		(_, long other) = await Person(probe, "Other");
		await using AppDbContext db = probe.Open();
		ChatMessage seen = await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "seen");
		ChatMessage newest = await s_messages.InsertDirectMessage(db, plain, warden, ChatMessageTypes.Chat, "not seen yet");
		ChatMessage foreign = await s_messages.InsertDirectMessage(db, other, warden, ChatMessageTypes.Chat, "another chat");
		string key = Database.Chat.DirectConversationKey(plain);

		async Task<int> Unread() => (await s_messages.GetUnreadDirect(db, warden, [plain])).GetValueOrDefault(plain);
		Assert.NotNull(await ProbeServices.WebChat(probe).ReadAsync(warden, key, 0));
		// a line of another chat moves nothing
		Assert.Null(await ProbeServices.WebChat(probe).ReadAsync(warden, key, foreign.ID));
		Assert.Equal(2, await Unread());
		// the other devices clear their whole unread mark at the event, so it waits for the newest line
		List<(string Target, string Method, object? Event)> sent = [];
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			Assert.Null(await ProbeServices.WebChat(probe).ReadAsync(warden, key, seen.ID));
			Assert.Equal(1, await Unread());
			Assert.Empty(sent);
			Assert.Null(await ProbeServices.WebChat(probe).ReadAsync(warden, key, newest.ID));
			Assert.Equal(0, await Unread());
			Assert.Equal(nameof(IRealtimeClient.ReadMarker), Assert.Single(sent).Method);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ABlockHoldsForTheNextPrivateLineOfAnOpenStream(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		// a role that opens the portal without the permission that lifts blocks
		await using AppDbContext db = probe.Open();
		db.StoredRoles.Add(new StoredRole { Name = "clearer", DisplayName = "Clearer", Position = 1500 });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "clearer", Permission = Permissions.ChatDeleteAny });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		(_, long clearer) = await Person(probe, "Clearer", "clearer");
		(_, long plain) = await Person(probe, "Plain");
		await ProbeServices.Roles.RunAsync(db);
		Assert.True(Permissions.OpensPortalArea(ProbeServices.StaffRoleMap.PermissionsOf(clearer)));

		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var context = new DefaultHttpContext();
		var body = new MemoryStream();
		context.Response.Body = body;
		Task stream = ProbeServices.WebChat(probe).StreamAsync(new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = clearer, Name = "user:" + clearer, Source = ModerationSources.Api }, clearer, 0, TimeSpan.Zero, context.Response, TimeProvider.System, stop.Token);
		string Written() => Encoding.UTF8.GetString(body.ToArray());
		async Task Until(string text)
		{
			while (!Written().Contains(text) && !stop.IsCancellationRequested)
			{
				await Task.Delay(50);
			}
			Assert.Contains(text, Written());
		}
		await s_messages.InsertDirectMessage(db, plain, clearer, ChatMessageTypes.Chat, "before the block");
		await Until("before the block");
		db.Blocks.Add(new UserBlock { UserId = clearer, BlockedUserId = plain, CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		await s_messages.InsertDirectMessage(db, plain, clearer, ChatMessageTypes.Chat, "after the block");
		await s_messages.InsertChannelMessage(db, 0, clearer, ChatMessageTypes.Chat, "the end");
		await Until("the end");
		Assert.DoesNotContain("after the block", Written());
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyReadersOfTheLobbyListSeeWhereAPlayerIs(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = await LoadedRooms(probe);
		await using AppDbContext db = probe.Open();
		// a role that opens the portal without the permissions of the live lobby list
		db.StoredRoles.Add(new StoredRole { Name = "clearer", DisplayName = "Clearer", Position = 1500 });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "clearer", Permission = Permissions.ChatDeleteAny });
		db.StoredRoles.Add(new StoredRole { Name = "archivist", DisplayName = "Archivist", Position = 1501 });
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = "archivist", Permission = Permissions.ChatLogs });
		await db.SaveChangesAsync();
		await ProbeServices.Roles.RunAsync(db);
		(_, long clearer) = await Person(probe, "Clearer", "clearer");
		(_, long archivist) = await Person(probe, "Archivist", "archivist");
		(_, long chief) = await Person(probe, "Chief", StaffRoles.Admin);
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		await ProbeServices.Roles.RunAsync(db);

		var lobbies = new LobbyManager(ProbeServices.NoRecords, null!, new LobbyMembershipConnections(ProbeServices.Sessions), null!, NullLogger<LobbyManager>.Instance, ProbeServices.Sessions, ProbeServices.Queue, null!, ProbeServices.Ratings, ProbeServices.LobbyClients, null!);
		Assert.True(lobbies.AdoptRestoredLobby(ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 97120,
			Owner = plain,
			State = (int)ELobbyState.INGAME,
			Type = (int)ELobbyType.CustomGame,
			MatchId = 97121,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index == 0 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index == 0 ? plain : -1,
				Side = -1
			}).ToList()
		}), 60_000));
		using IDisposable connected = AgreementGateTests.Connected(plain, "Plain");
		StaffWebChatService webChat = ProbeServices.WebChat(probe, lobbies, rooms);

		async Task<(string, long?, long?)> Seen(long reader)
		{
			PortalWebChatMember member = (await webChat.OnlineAsync(reader)).Members.Single(m => m.Id == plain);
			return (member.Status, member.LobbyId, member.MatchId);
		}
		Assert.Equal(("match", 97120, 97121), await Seen(warden));
		Assert.Equal(("online", null, null), await Seen(clearer));

		// the room list names the match to a reader of the chat logs, and the players in it only to a reader of the lobby list
		async Task<int> Listed(long reader) =>
			(await webChat.RoomsAsync(reader, DateTime.UtcNow)).Rooms.Single(r => r.Conversation == Database.Chat.MatchConversationKey(97121)).Players.Count;
		Assert.Equal(1, await Listed(chief));
		Assert.Equal(0, await Listed(archivist));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AGroupLineWaitsUntilTheMatchWithItsWriterIsOver(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = await LoadedRooms(probe);
		await using AppDbContext db = probe.Open();
		(_, long warden) = await Person(probe, "Warden", "moderator");
		(_, long rival) = await Person(probe, "Rival");
		(_, long outsider) = await Person(probe, "Outsider");
		await ProbeServices.Roles.RunAsync(db);
		long group = (await ProbeServices.GroupChanges.CreateGroup(db, warden, "Friends", [rival, outsider])).Group.ID;
		ChatMessage before = await s_messages.InsertGroupMessage(db, group, rival, ChatMessageTypes.Chat, "before the match");
		await db.ChatMessages.Where(m => m.ID == before.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddHours(-1)));
		// written while both were in the lobby, before its match started
		await s_messages.InsertGroupMessage(db, group, rival, ChatMessageTypes.Chat, "in the lobby");
		DateTime started = DateTime.UtcNow;

		var lobbies = new LobbyManager(ProbeServices.NoRecords, null!, new LobbyMembershipConnections(ProbeServices.Sessions), null!, NullLogger<LobbyManager>.Instance, ProbeServices.Sessions, ProbeServices.Queue, null!, ProbeServices.Ratings, ProbeServices.LobbyClients, null!);
		LobbyLive Live(ELobbyState state) => new LobbyLive
		{
			Id = 97110,
			Owner = warden,
			State = (int)state,
			Type = (int)ELobbyType.CustomGame,
			CreatedAt = DateTime.UtcNow.AddMinutes(-5),
			StartedAt = started,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
			{
				SlotIndex = index,
				SlotState = (int)(index < 2 ? EPlayerType.SLOT_PLAYER : EPlayerType.SLOT_OPEN),
				UserId = index == 0 ? warden : index == 1 ? rival : -1,
				Side = -1
			}).ToList()
		};
		void Match(ELobbyState state) => Assert.True(lobbies.AdoptRestoredLobby(ProbeServices.LobbyOf(Live(state)), 60_000));
		Match(ELobbyState.INGAME);

		StaffWebChatService webChat = ProbeServices.WebChat(probe, lobbies, rooms);
		var actor = new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = warden, Name = "user:" + warden, Source = ModerationSources.Api };
		string conversation = Database.Chat.GroupConversationKey(group);
		async Task<PortalWebChatPage> Page(string? beforeID = null, string? limit = null) =>
			(await webChat.HistoryAsync(actor, warden, conversation, null, beforeID, limit)).Page!;
		async Task<IEnumerable<string>> History() => (await Page()).Messages.Select(m => m.Held ? "(held)" + m.Line.Text : m.Line.Text);
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var context = new DefaultHttpContext();
		var body = new MemoryStream();
		context.Response.Body = body;
		Task stream = webChat.StreamAsync(actor, warden, before.ID, TimeSpan.Zero, context.Response, TimeProvider.System, stop.Token);
		string Written() => Encoding.UTF8.GetString(body.ToArray());
		async Task Until(string text)
		{
			while (!Written().Contains(text) && !stop.IsCancellationRequested)
			{
				await Task.Delay(50);
			}
			Assert.Contains(text, Written());
		}
		ChatMessage held = await s_messages.InsertGroupMessage(db, group, rival, ChatMessageTypes.Chat, "their base is left");
		await s_messages.InsertGroupMessage(db, group, outsider, ChatMessageTypes.Chat, "from outside");
		await Until("from outside");
		Assert.DoesNotContain("their base", Written());
		Assert.Equal(["from outside", "(held)", "in the lobby", "before the match"], await History());
		// a page of nothing but held lines still leads to the older ones
		PortalWebChatPage onlyHeld = await Page($"{held.ID + 1}", "1");
		Assert.Equal((held.ID, true, true), (Assert.Single(onlyHeld.Messages).Id, onlyHeld.Messages[0].Held, onlyHeld.HasMore));
		var feed = new PortalWebChatFeed();
		feed.Seed(conversation, (await Page()).Messages);
		Assert.Equal([(conversation, held.ID)], feed.Held());
		Assert.Empty(feed.Reveal(conversation, held.ID, onlyHeld));
		var refused = await webChat.TranslateAsync(actor, warden, held.ID);
		Assert.Equal((null, "not_found"), (refused.Line, refused.Failure?.Code));

		Match(ELobbyState.COMPLETE);
		Assert.Equal(["from outside", "their base is left", "in the lobby", "before the match"], await History());
		// the page fills the text in, however long the match took, and an older copy does not take it away
		Assert.Equal("their base is left", Assert.Single(feed.Reveal(conversation, held.ID, await Page($"{held.ID + 1}", "100"))).Line.Text);
		Assert.Empty(feed.Held());
		feed.Put(conversation, onlyHeld.Messages[0]);
		Assert.Equal(["before the match", "in the lobby", "their base is left", "from outside"], feed.Lines(conversation).Select(l => l.Line.Text));
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);

		// the game of the staff member is not connected, and a line from the portal still does not reach the others in the match
		List<(string Group, string Method, object? Event)> sent = [];
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			async Task<(string? Refused, string To)> Send(string to)
			{
				sent.Clear();
				Result<SendMessageData> result = await webChat.SendAsync(warden, new PortalWebChatSend { Conversation = to, Content = "hello" });
				return (result.Code, String.Join(";", sent.Where(e => e.Method == nameof(IRealtimeClient.MessageCreate)).Select(e => e.Group)));
			}
			string To(params long[] users) => String.Join(",", users.Select(RealtimeGroups.User));
			string direct = Database.Chat.DirectConversationKey(rival);
			Match(ELobbyState.INGAME);
			Assert.Equal((ErrorCodes.ChatSameMatch, ""), await Send(direct));
			Assert.Equal((null, To(warden, outsider)), await Send(conversation));
			Match(ELobbyState.COMPLETE);
			Assert.Equal((null, To(warden) + ";" + To(rival)), await Send(direct));
			Assert.Equal((null, To(warden, rival, outsider)), await Send(conversation));

			// during a handover the match still runs on the other copy, and this one knows it from the stored state only
			long clock = 0;
			var follower = new LiveStateFollower(new QuietStore(), "new", () => true, 1000, 1000, () => clock);
			await follower.StepAsync();
			void Stored(ELobbyState state) => follower.Mirror.Load(new LiveSnapshot(new Dictionary<string, string>
			{
				[LiveKeys.Lobby(97111)] = LiveJson.Envelope(LiveKeys.Lobby(97111), "old", 1, 1, LiveJson.Data(Live(state) with { Id = 97111 })),
				[LiveKeys.Lobby(97112)] = "unreadable"
			}, new Dictionary<string, long>(), "0-0"));
			RealtimeLiveState.Install(null, follower, RealtimeLiveState.RefreshMs, RealtimeLiveState.RewriteMs);
			try
			{
				Stored(ELobbyState.INGAME);
				Assert.Equal((ErrorCodes.ChatSameMatch, ""), await Send(direct));
				Assert.Equal((null, To(warden, outsider)), await Send(conversation));
				Assert.Contains("(held)", await History());
				// a mirror that is out of date holds nobody back, as the match can be over
				clock = 5000;
				Assert.Equal((null, To(warden) + ";" + To(rival)), await Send(direct));
				clock = 0;
				Stored(ELobbyState.COMPLETE);
				Assert.Equal((null, To(warden) + ";" + To(rival)), await Send(direct));
				Assert.DoesNotContain("(held)", await History());
				// once this copy took the lobby over, an older state of the mirror does not count
				Stored(ELobbyState.INGAME);
				Assert.True(lobbies.AdoptRestoredLobby(ProbeServices.LobbyOf(Live(ELobbyState.COMPLETE) with { Id = 97111 }), 60_000));
				Assert.Equal((null, To(warden) + ";" + To(rival)), await Send(direct));
				Assert.DoesNotContain("(held)", await History());
			}
			finally
			{
				RealtimeLiveState.Install(null, null, RealtimeLiveState.RefreshMs, RealtimeLiveState.RewriteMs);
			}
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffWriteOnlyInRoomsThatHoldPlayers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		RoomService rooms = RoomsOf(probe);
		(AdminBrowser moderator, long warden) = await Person(probe, "Warden", StaffRoles.Moderator, rooms);
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		// a player who picks the parent sits in its default child
		db.ChatRooms.Add(new ChatRoomRow { ID = 511, Name = "Probe parent", Position = 510 });
		db.ChatRooms.Add(new ChatRoomRow { ID = 512, Name = "Probe child", ParentID = 511, IsDefault = true, Position = 511 });
		await db.SaveChangesAsync();
		await rooms.ReloadAsync(db);

		List<string> listed = (await ProbeServices.WebChat(probe, rooms: rooms).RoomsAsync(warden, DateTime.UtcNow)).Rooms.Select(r => r.Conversation).ToList();
		Assert.Contains("channel:512", listed);
		Assert.DoesNotContain("channel:511", listed);
		Dictionary<string, string> csrf = await moderator.Csrf();
		Assert.Equal(404, (await moderator.SendJson("POST", Base + "/messages", new { conversation = "channel:511", content = "hi" }, csrf)).Status);
		Assert.Equal(200, (await moderator.SendJson("POST", Base + "/messages", new { conversation = "channel:512", content = "hi" }, csrf)).Status);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ALongAbsenceIsAuditedAsAViewingOfItsOwn(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long chief) = await Person(probe, "Chief", StaffRoles.Admin);
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		var actor = new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = chief, Name = "user:" + chief, Source = ModerationSources.Api };
		StaffWebChatService webChat = ProbeServices.WebChat(probe);
		async Task<List<string?>> ViewsAfter(TimeSpan away)
		{
			int before = await db.AuditLog.CountAsync(a => a.Action == ModerationActions.ChatLogView);
			using var stop = new CancellationTokenSource();
			var context = new DefaultHttpContext();
			var body = new MemoryStream();
			context.Response.Body = body;
			Task stream = webChat.StreamAsync(actor, chief, 600, away, context.Response, TimeProvider.System, stop.Token);
			// the entry is written before the first byte
			for (int i = 0; i < 200 && body.ToArray().Length == 0; i++)
			{
				await Task.Delay(50);
			}
			await stop.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);
			return await db.AuditLog.AsNoTracking().Where(a => a.Action == ModerationActions.ChatLogView).OrderBy(a => a.ID).Skip(before).Select(a => a.Details).ToListAsync();
		}
		Assert.Contains("86400", Assert.Single(await ViewsAfter(TimeSpan.FromDays(1))));
		Assert.Empty(await ViewsAfter(TimeSpan.FromSeconds(20)));
		Assert.Contains("604800", Assert.Single(await ViewsAfter(TimeSpan.FromDays(7))));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AReconnectBringsEveryRemovalAndAGrantIsAuditedBeforeItsLines(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long warden) = await Person(probe, "Warden", StaffRoles.Moderator);
		(_, long plain) = await Person(probe, "Plain");
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		RoomService rooms = await LoadedRooms(probe);
		Assert.False(ProbeServices.StaffRoleMap.HasPermission(warden, Permissions.ChatLogs));

		// a cleared room of more lines than one batch, a minute before the page is back
		int cleared = StaffChatLogs.LiveBatch + 20;
		DateTime now = DateTime.UtcNow;
		db.ChatMessages.AddRange(Enumerable.Range(0, cleared).Select(i => new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 0, SenderID = plain, Type = ChatMessageTypes.Chat, Content = "spam", CreatedAt = now.AddHours(-1), DeletedAt = now.AddMinutes(-1) }));
		await db.SaveChangesAsync();
		long last = (await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "still here")).ID;

		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var actor = new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = warden, Name = "user:" + warden, Source = ModerationSources.Api };
		ChatLogService logs = ProbeServices.ChatLogs(probe);
		StaffWebChatService webChat = ProbeServices.WebChat(probe, rooms: rooms, logs: logs);
		(Task Stream, Func<string> Written) Open(TimeProvider clock)
		{
			var context = new DefaultHttpContext();
			var body = new MemoryStream();
			context.Response.Body = body;
			return (webChat.StreamAsync(actor, warden, last, TimeSpan.FromSeconds(90), context.Response, clock, stop.Token), () => Encoding.UTF8.GetString(body.ToArray()));
		}
		async Task Until(Func<bool> done)
		{
			while (!done() && !stop.IsCancellationRequested)
			{
				await Task.Delay(50);
			}
			Assert.True(done());
		}
		// one poll brings every removal, the late translation of an old line, and only then the new lines
		await db.ChatMessages.Where(m => m.ID == last).ExecuteUpdateAsync(s => s.SetProperty(m => m.Translation, "[FR] still here").SetProperty(m => m.CreatedAt, now.AddHours(-1)));
		logs.Translated(last, now);
		await s_messages.InsertChannelMessage(db, 0, plain, ChatMessageTypes.Chat, "fresh news");
		(Task ending, Func<string> before) = Open(new JumpingClock(StaffWebChatService.LiveDuration * 2));
		await ending;
		Assert.Equal(cleared, before().Split("\"deleted\":true").Length - 1);
		Assert.True(before().IndexOf("still here") > before().LastIndexOf("\"deleted\":true"));
		Assert.True(before().IndexOf("fresh news") > before().LastIndexOf("still here"));

		(Task stream, Func<string> written) = Open(TimeProvider.System);
		await Until(() => written().Split("\"deleted\":true").Length - 1 == cleared);
		// what changes later is not passed over
		await db.ChatMessages.Where(m => m.ID == last).ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, DateTime.UtcNow));
		await Until(() => written().Split("\"deleted\":true").Length - 1 == cleared + 1);

		Task<int> Views() => db.AuditLog.CountAsync(a => a.Action == ModerationActions.ChatLogView);
		async Task<bool> ReadsLogs() => (await ProbeServices.WebChat(probe, rooms: rooms).RoomsAsync(warden, DateTime.UtcNow)).ReadsLogs;
		Assert.Equal((0, false), (await Views(), await ReadsLogs()));
		await AdminArea.Grant(probe, "warden@example.org", StaffRoles.Admin);
		await ProbeServices.Roles.RunAsync(db);
		Assert.True(await ReadsLogs());
		Assert.True(ProbeServices.StaffRoleMap.HasPermission(warden, Permissions.ChatLogs));
		await s_messages.InsertLobbyMessage(db, 880002, null, plain, ChatMessageTypes.Chat, "lobby talk");
		await Until(() => written().Contains("lobby talk"));
		Assert.Equal(1, await Views());
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);
	}
}
