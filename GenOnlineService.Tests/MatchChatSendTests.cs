using Database;
using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using Xunit;

namespace GenOnlineService.Tests;

// The copy of the in-game chat a running match sends, up to the stored line and its translation
[Collection(AdminAreaCollection.Name)]
public class MatchChatSendTests
{
	private const long MatchID = 97221;

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAConnectedPlayerOfTheMatchStoresALine(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long player = await LiveControlsRoomProbeTests.AddUser(db, "Player", 3001);
		long ally = await LiveControlsRoomProbeTests.AddUser(db, "Ally", 3002);
		long stranger = await LiveControlsRoomProbeTests.AddUser(db, "Stranger", 3003);
		db.Matches.Add(new Match { Id = MatchID, Name = "lobby", MapName = "Tournament Desert", RosterType = "1v1", StartedAt = DateTime.UtcNow });
		db.MatchPlayers.AddRange(new MatchPlayer { MatchId = MatchID, Slot = 0, UserId = player }, new MatchPlayer { MatchId = MatchID, Slot = 1, UserId = ally }, new MatchPlayer { MatchId = MatchID, Slot = 2 });
		await db.SaveChangesAsync();

		var factory = new ProbeFactory(probe);
		var lobbies = new LobbyManager(ProbeServices.NoRecords, null!, new LobbyMembershipConnections(SessionRegistry.Shared), null!, NullLogger<LobbyManager>.Instance, SessionRegistry.Shared, ProbeServices.Queue, null!, ProbeServices.Ratings, new GenOnlineService.Realtime.RealtimeLobbyClients(SessionRegistry.Shared));
		var translator = new ChatTranslator(new ChatTranslator.Settings(new Uri("http://libretranslate:5000/"), null), new HttpClient(new ChatTranslationTests.FakeLibreTranslate(ChatTranslationTests.French)),
			factory, new ChatRepository(), _ => DispatchProxy.Create<IRealtimeClient, ChatTranslationTests.Recorder>(), () => [], TimeProvider.System);
		Task<Result<SendMatchChatResponse>> Send(long me, long match = MatchID, AgreementsSettings? required = null, long? to = null)
		{
			var agreements = new AgreementService(factory, new AccountsSettings { Agreements = required ?? new AgreementsSettings() }, ProbeServices.UserRows);
			return new MatchChat(factory, new ChatRepository(), agreements, new ChatTranslation(translator), SessionRegistry.Shared, lobbies, ProbeServices.SanctionRows).SendAsync(me, match, new SendMatchChatRequest { Text = " bien joué ", Scope = "allies", RecipientUserIds = [to ?? ally] });
		}

		Assert.Equal(ErrorCodes.NotFound, (await Send(player)).Code);
		using IDisposable connected = AgreementGateTests.Connected(player, "Player");
		Assert.Equal(ErrorCodes.NotFound, (await Send(player, match: MatchID + 1)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Send(player, match: -1)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Send(stranger)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await Send(player, to: stranger)).Code);
		Assert.Equal(ErrorCodes.AgreementsOwed, (await Send(player, required: new AgreementsSettings { TermsDocument = new AgreementDocument { Name = AgreementsSettings.Terms, Version = "1" } })).Code);

		var mute = new Sanction { UserID = player, Type = SanctionTypes.Mute, Reason = "spam", CreatedByKind = AuditActorKinds.Cli, CreatedAt = DateTime.UtcNow };
		db.Sanctions.Add(mute);
		await db.SaveChangesAsync();
		Assert.Equal(ErrorCodes.ChatMuted, (await Send(player)).Code);
		db.Sanctions.Remove(mute);
		await db.SaveChangesAsync();
		Assert.False(await db.ChatMessages.AnyAsync());

		Result<SendMatchChatResponse> sent = await Send(player);
		Assert.True(sent.Ok, sent.Code);
		ChatMessage line = await db.ChatMessages.AsNoTracking().SingleAsync();
		Assert.Equal((sent.Data!.MessageId, ChatMessageKinds.Match, MatchID, player, "bien joué", "allies", ally.ToString()),
			(line.ID.ToString(), line.Kind, line.MatchID, line.SenderID, line.Content, line.Scope, line.Recipients));
		Assert.Null(line.LobbyID);

		// the translation is stored in the background
		string? translation = null;
		for (int i = 0; i < 100 && translation == null; i++)
		{
			await Task.Delay(50);
			translation = await db.ChatMessages.AsNoTracking().Select(m => m.Translation).SingleAsync();
		}
		Assert.Equal("[FR] Good game everyone", translation);
	}
}
