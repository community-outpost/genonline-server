using System.Text;
using System.Text.Json;
using GenOnlineService.Portal.Client;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class ChatLogServiceTests
{
	private static Database.ModerationActor Actor(long user) => new() { Kind = AuditActorKinds.User, UserID = user, Name = "user:" + user, Source = ModerationSources.Api };

	private static async Task<(AdminBrowser Browser, long ID)> Person(ProbeDatabase probe, string name, string? role = null)
	{
		var browser = new AdminBrowser(probe);
		string email = name.ToLowerInvariant() + "@example.org";
		await browser.SignUp(name, email);
		if (role != null)
		{
			await AdminArea.Grant(probe, email, role);
		}
		await using AppDbContext db = probe.Open();
		return (browser, await db.Users.Where(u => u.Email == email).Select(u => u.ID).SingleAsync());
	}

	private static ChatMessage Line(string kind, long sender, string content, long? recipient = null) => new()
	{
		Kind = kind,
		ChannelID = kind == ChatMessageKinds.Channel ? 1 : null,
		MatchID = kind == ChatMessageKinds.Match ? 9 : null,
		RecipientID = recipient,
		SenderID = sender,
		Type = ChatMessageTypes.Chat,
		Content = content,
		CreatedAt = DateTime.UtcNow
	};

	private static async Task<long[]> Store(AppDbContext db, params ChatMessage[] lines)
	{
		foreach (ChatMessage line in lines)
		{
			db.ChatMessages.Add(line);
			await db.SaveChangesAsync();
		}
		return lines.Select(l => l.ID).ToArray();
	}

	private static Task<List<AuditLogEntry>> Views(AppDbContext db) => db.AuditLog.AsNoTracking().Where(a => a.Action == ModerationActions.ChatLogView).OrderBy(a => a.ID).ToListAsync();

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AReadShowsPublicLinesOnlyAndIsAuditedWithoutTheirText(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long writer) = await Person(probe, "Writer");
		await using AppDbContext db = probe.Open();
		ChatMessage deleted = Line(ChatMessageKinds.Match, writer, "deleted words");
		deleted.DeletedAt = DateTime.UtcNow;
		long[] ids = await Store(db, Line(ChatMessageKinds.Channel, writer, "room words"), deleted, Line(ChatMessageKinds.Direct, writer, "private words", 77));

		(ChatLogFilter? filter, _) = StaffChatLogs.ReadFilter(null, writer.ToString(), null, null, null, "10");
		PortalChatLogPage page = await ProbeServices.ChatLogs(probe).ReadAsync(Actor(writer), filter!);

		Assert.Equal([ids[1], ids[0]], page.Messages.Select(m => m.Id));
		Assert.Equal((true, "deleted words", "Writer"), (page.Messages[0].Deleted, page.Messages[0].Text, page.Messages[0].Sender.Name));
		AuditLogEntry view = Assert.Single(await Views(db));
		Assert.Equal(writer, view.ActorID);
		Assert.Contains("\"limit\"", view.Details);
		Assert.DoesNotContain("words", view.Details);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheLiveStreamSendsEachNewPublicLineOnceAndIsAuditedOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(_, long writer) = await Person(probe, "Writer");
		await using AppDbContext db = probe.Open();
		long[] ids = await Store(db, Line(ChatMessageKinds.Channel, writer, "before"), Line(ChatMessageKinds.Channel, writer, "waiting"), Line(ChatMessageKinds.Direct, writer, "private", 77));

		(ChatLogFilter? filter, _) = StaffChatLogs.ReadFilter(null, null, null, null, null, null);
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var context = new DefaultHttpContext();
		var body = new MemoryStream();
		context.Response.Body = body;
		string Written() => Encoding.UTF8.GetString(body.ToArray());
		async Task Until(string text)
		{
			while (!Written().Contains(text) && !stop.IsCancellationRequested)
			{
				await Task.Delay(50);
			}
			Assert.Contains(text, Written());
		}

		Task stream = ProbeServices.ChatLogs(probe).StreamAsync(Actor(writer), filter!, ids[0], context.Response, TimeProvider.System, stop.Token);
		await Until("waiting");
		await Store(db, Line(ChatMessageKinds.Match, writer, "fresh"));
		await Until("fresh");
		// one more look, which reads both lines again
		await Task.Delay(StaffChatLogs.LivePoll * 1.5);
		stop.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);

		string sent = Written();
		Assert.StartsWith("id: " + ids[0] + "\n\n", sent);
		Assert.Equal("text/event-stream", context.Response.ContentType);
		Assert.Equal((2, 2), (sent.Split("waiting").Length, sent.Split("fresh").Length));
		Assert.True(sent.IndexOf("waiting") < sent.IndexOf("fresh"));
		Assert.DoesNotContain("before", sent);
		Assert.DoesNotContain("private", sent);
		AuditLogEntry view = Assert.Single(await Views(db));
		Assert.Contains("\"live\"", view.Details);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheRoutesNeedTheChatLogPermissionAndTranslationIsOffWithoutASetup(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser admin, long chief) = await Person(probe, "Chief", StaffRoles.Admin);
		(AdminBrowser moderator, _) = await Person(probe, "Warden", StaffRoles.Moderator);
		await using AppDbContext db = probe.Open();
		await ProbeServices.Roles.RunAsync(db);
		long line = (await Store(db, Line(ChatMessageKinds.Channel, chief, "bonjour")))[0];

		const string chat = "/api/v1/admin/chat";
		Assert.Equal(403, (await moderator.Get(chat)).Status);
		Assert.Equal(403, (await moderator.Get(chat + "/conversations")).Status);
		Assert.Equal(400, (await admin.Get(chat + "?conversation=dm:5")).Status);
		PageResponse page = await admin.Get(chat + "?conversation=channel:1");
		Assert.Equal(200, page.Status);
		Assert.Equal(line, JsonDocument.Parse(page.Body).RootElement.GetProperty("messages")[0].GetProperty("id").GetInt64());
		Assert.Equal(200, (await admin.Get(chat + "/conversations")).Status);

		Dictionary<string, string> csrf = await admin.Csrf();
		Assert.Equal(503, (await admin.SendJson("POST", chat + "/" + line + "/translate", new { }, csrf)).Status);
	}
}
