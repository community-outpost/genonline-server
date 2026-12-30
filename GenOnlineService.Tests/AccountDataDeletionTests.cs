using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace GenOnlineService.Tests;

// Which rows the erasure of an account takes with it, and that it stays inside the erasure's own transaction
public class AccountDataDeletionTests
{
	private const long Gone = 5;
	private const long Kept = 6;
	private static readonly DateTime Now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

	private static async Task SeedAsync(ProbeDatabase probe)
	{
		await using AppDbContext db = probe.Open();
		foreach ((long mine, long other) in new[] { (Gone, Kept), (Kept, 7L) })
		{
			db.ChatMessages.Add(new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = mine, Type = ChatMessageTypes.Chat, Content = $"by {mine}", CreatedAt = Now });
			db.ChatReadMarkers.Add(new ChatReadMarker { UserID = mine, Conversation = "channel:1", UpdatedAt = Now });
			db.ChatReadMarkers.Add(new ChatReadMarker { UserID = other + 100, Conversation = Database.Chat.DirectConversationKey(mine), UpdatedAt = Now });
			foreach (string status in new[] { PlayerReportStatuses.Open, PlayerReportStatuses.Actioned })
			{
				db.PlayerReports.Add(new PlayerReport { ReporterID = mine, ReportedUserID = 8, Category = PlayerReportCategories.Other, Evidence = "{\"messages\":[]}", Status = status, CreatedAt = Now });
			}
			db.ConnectionReports.Add(new ConnectionReport { ReporterID = mine, TargetUserID = 8, LobbyID = 1, Outcome = "connected", Transport = "direct", CreatedAt = Now, UpdatedAt = Now });
			db.ConnectionReports.Add(new ConnectionReport { ReporterID = 8, TargetUserID = mine, LobbyID = 1, Outcome = "connected", Transport = "direct", CreatedAt = Now, UpdatedAt = Now });
			db.MatchEvents.Add(new MatchEvent { MatchID = 1, ReporterID = mine, Seq = 1, Type = "vote", CreatedAt = Now });
			db.MatchEvents.Add(new MatchEvent { MatchID = 1, ReporterID = 8, Seq = (int)mine, Type = "vote", SubjectUserID = mine, CreatedAt = Now });
			db.MatchEvents.Add(new MatchEvent { MatchID = 1, ReporterID = 9, Seq = (int)mine, Type = "vote", ActorUserID = mine, CreatedAt = Now });
			db.FeedbackReports.Add(new FeedbackReport { ReporterID = mine, Category = "bug", Faction = "none", Description = "it broke", ClientVersion = "1", Game = "zerohour", CreatedAt = Now });
		}
		await db.SaveChangesAsync();
	}

	private static async Task<string> LeftAsync(ProbeDatabase probe)
	{
		await using AppDbContext db = probe.Open();
		return String.Join(' ', new[]
		{
			"messages=" + String.Join(',', await db.ChatMessages.OrderBy(m => m.SenderID).Select(m => m.SenderID).ToListAsync()),
			"markers=" + String.Join(',', await db.ChatReadMarkers.OrderBy(m => m.UserID).Select(m => m.UserID).ToListAsync()),
			"reports=" + String.Join(',', await db.PlayerReports.OrderBy(r => r.ReporterID).ThenBy(r => r.Status).Select(r => r.ReporterID + ":" + r.Status).ToListAsync()),
			"connections=" + String.Join(',', await db.ConnectionReports.OrderBy(r => r.ReporterID).ThenBy(r => r.TargetUserID).Select(r => r.ReporterID + ">" + r.TargetUserID).ToListAsync()),
			"events=" + String.Join(',', await db.MatchEvents.OrderBy(e => e.ReporterID).ThenBy(e => e.Seq).Select(e => e.ReporterID + "#" + e.Seq).ToListAsync()),
			"feedback=" + String.Join(',', await db.FeedbackReports.OrderBy(f => f.ReporterID).Select(f => f.ReporterID).ToListAsync())
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyTheRowsOfTheErasedAccountGoAndOpenReportsStay(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await SeedAsync(probe);
		string before = await LeftAsync(probe);

		// the erasure can still fail after this step, and then nothing is gone
		await using (AppDbContext db = probe.Open())
		await using (IDbContextTransaction erasure = await db.Database.BeginTransactionAsync())
		{
			Assert.Equal(10, await ProbeServices.DataDeletion.DeleteAsync(db, Gone));
			await erasure.RollbackAsync();
		}
		Assert.Equal(before, await LeftAsync(probe));

		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal(10, await ProbeServices.DataDeletion.DeleteAsync(db, Gone));
		}
		Assert.Equal("messages=6 markers=6,107 reports=5:open,6:actioned,6:open connections=6>8,8>6 events=6#1,8#6,9#6 feedback=6", await LeftAsync(probe));
	}
}
