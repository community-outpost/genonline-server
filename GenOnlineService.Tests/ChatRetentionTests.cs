using Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GenOnlineService.Tests;

// The 30-day purge of chat messages, read markers and resolved reports
[Collection(AdminAreaCollection.Name)]
public class ChatRetentionTests
{
	private readonly ChatRepository m_chat = new();
	private readonly ReportRepository m_reports = new();

	private Task<ChatPurgeCounts> Purge(AppDbContext db, DateTime now) => new ChatRetention(m_chat, m_reports, new GroupRepository(), ProbeServices.FeedbackRows, new MatchEventRepository(), new ConnectionReportRepository(ProbeServices.Audit)).PurgeAsync(db, now);

	// Only the hourly job asks for it, so nothing else would notice a missing registration
	[Fact]
	public void TheHourlyJobFindsThePurge() => Assert.NotNull(new ServiceCollection().AddChat().BuildServiceProvider().GetService<ChatRetention>());

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ExpiredChatGoesWhileOpenReportsKeepTheLinesAroundTheirMessage(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long reader = await LiveControlsRoomProbeTests.AddUser(db, "Reader", 3001);
		long author = await LiveControlsRoomProbeTests.AddUser(db, "Author", 3002);

		await m_chat.InsertChannelMessage(db, 5, author, "chat", "before");
		ChatMessage reported = await m_chat.InsertChannelMessage(db, 5, author, "chat", "insult");
		ChatMessage settled = await m_chat.InsertChannelMessage(db, 5, author, "chat", "after");
		await m_chat.InsertChannelMessage(db, 6, author, "chat", "other room");
		await m_chat.SetReadMarker(db, reader, "channel:5", settled.ID);
		long open = (await m_reports.CreateReport(db, reported, reader, "rude")).ReportID;
		long closed = (await m_reports.CreateReport(db, settled, reader, null)).ReportID;
		long damaged = (await m_reports.CreateReport(db, reported, author, null)).ReportID;
		await db.PlayerReports.Where(r => r.ID == damaged).ExecuteUpdateAsync(s => s.SetProperty(r => r.Evidence, "[]"));
		Assert.True(await m_reports.ResolveReport(db, closed, PlayerReportStatuses.Dismissed, null, AuditActorKinds.User, author));

		Assert.Equal(new ChatPurgeCounts(0, 0, 0, 0), await Purge(db, DateTime.UtcNow));
		Assert.True(Chat.ReadEvidence((await m_reports.GetReport(db, open))!).AfterPending);

		ChatMessage fresh = await m_chat.InsertChannelMessage(db, 7, author, "chat", "fresh");
		DateTime later = DateTime.UtcNow + Chat.MessageRetention + TimeSpan.FromHours(1);
		await db.ChatMessages.Where(m => m.ID == fresh.ID).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, later.AddDays(-1)));
		Assert.Equal(new ChatPurgeCounts(4, 1, 1, 0), await Purge(db, later));

		Assert.Equal([fresh.ID], await db.ChatMessages.Select(m => m.ID).ToListAsync());
		Assert.Null(await m_reports.GetReport(db, closed));
		Assert.Equal("[]", (await m_reports.GetReport(db, damaged))!.Evidence);
		Chat.ReportEvidence kept = Chat.ReadEvidence((await m_reports.GetReport(db, open))!);
		Assert.Equal(("insult", false), (kept.Message!.Content, kept.AfterPending));
		Assert.Equal(["before"], kept.Before.Select(m => m.Content));
		Assert.Equal(["after"], kept.After.Select(m => m.Content));

		// the frozen lines stay as they are on the next run
		Assert.Equal(new ChatPurgeCounts(0, 0, 0, 0), await Purge(db, later));
		Assert.Equal(["after"], Chat.ReadEvidence((await m_reports.GetReport(db, open))!).After.Select(m => m.Content));
	}
}
