/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using Database;
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// Staff deleting messages, and players reporting messages and players
[Collection(AdminAreaCollection.Name)]
public class MessageServiceTests
{
	private readonly ChatRepository m_chat = new();

	private static MessageService Service(ProbeDatabase probe) => new(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new ChatRepository(), new ReportRepository(), ProbeServices.UserRows, new GroupRepository(), new MatchRepository(), new SessionRegistry(), new GenOnlineService.Realtime.RealtimeMessageNotices(), ProbeServices.SocialRows);

	private static Task<Failure?> Allowed(string permission) => Task.FromResult<Failure?>(null);

	private static Task<long> User(AppDbContext db, string name, int tag, string? role = null) => LiveControlsRoomProbeTests.AddUser(db, name, tag, role);

	// the report limit counts by user id for the whole process, so a reporter has an id no other test uses
	private static async Task<long> Reporter(AppDbContext db, long id)
	{
		db.Users.Add(new User { ID = id, Username = "Witness", UsernameNormalized = NameNormalizer.Normalize("Witness"), NameTag = 3001, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();
		return id;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task DeletingAMessageIsRankedAuditedOnceAndToldToItsReaders(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long moderator = await User(db, "Warden", 3001, StaffRoles.Moderator);
		long admin = await User(db, "Chief", 3002, StaffRoles.Admin);
		long player = await User(db, "Raider", 3003);
		long friend = await User(db, "Buddy", 3004);
		await ProbeServices.Roles.RunAsync(db);
		long inRoom = (await m_chat.InsertChannelMessage(db, 5, player, "chat", "spam")).ID;
		long direct = (await m_chat.InsertDirectMessage(db, player, friend, "chat", "psst")).ID;
		long fromAdmin = (await m_chat.InsertChannelMessage(db, 5, admin, "chat", "calm down")).ID;

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			MessageService messages = Service(probe);
			Task<Result<Empty>> Delete(string id, string? reason = null) => messages.DeleteAsync(moderator, id, reason, Allowed);

			Failure refused = Result.Fail(ErrorCodes.ModerationTargetOutranks);
			Assert.Equal(refused.Code, (await messages.DeleteAsync(moderator, inRoom.ToString(), null, _ => Task.FromResult<Failure?>(refused))).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await Delete("abc")).Code);
			Assert.Equal(ErrorCodes.NotFound, (await Delete("999999")).Code);
			Assert.Equal(ErrorCodes.ModerationReasonTooLong, (await Delete(inRoom.ToString(), new string('a', ModerationManager.MaximumReasonLength + 1))).Code);
			Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await Delete(fromAdmin.ToString())).Code);
			Assert.Empty(sent);
			Assert.False(await db.ChatMessages.AnyAsync(m => m.DeletedAt != null));

			Assert.True((await Delete(inRoom.ToString(), "spam")).Ok);
			Assert.True((await Delete(inRoom.ToString(), "again")).Ok);
			AuditLogEntry entry = await db.AuditLog.AsNoTracking().SingleAsync(e => e.Action == ModerationActions.MessageDelete);
			Assert.Equal((moderator, inRoom, "spam"), (entry.ActorID, entry.TargetID, entry.Reason));
			Assert.DoesNotContain("content", entry.Details);
			Assert.Equal(player, JsonDocument.Parse(entry.Details!).RootElement.GetProperty("sender_id").GetInt64());
			(string group, string method, object? told) = Assert.Single(sent);
			Assert.Equal((RealtimeGroups.Channel(5), nameof(IRealtimeClient.MessageDelete), "channel:5", inRoom.ToString()),
				(group, method, ((MessageRefEvent)told!).ChannelId, ((MessageRefEvent)told).MessageId));

			// each side of a direct message knows the conversation by the other
			sent.Clear();
			Assert.True((await Delete(direct.ToString())).Ok);
			Assert.Equal([(RealtimeGroups.User(player), $"dm:{friend}"), (RealtimeGroups.User(friend), $"dm:{player}")], sent.Select(s => (s.Group, ((MessageRefEvent)s.Event!).ChannelId)));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAReceivedMessageCanBeReportedAndOnlyOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long witness = await Reporter(db, 7001001);
		long suspect = await User(db, "Suspect", 3002);
		long friend = await User(db, "Buddy", 3003);
		long blocked = await User(db, "Blocked", 3004);
		await ProbeServices.Roles.RunAsync(db);
		db.Blocks.Add(new UserBlock { UserId = witness, BlockedUserId = blocked, CreatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();

		await m_chat.InsertChannelMessage(db, 5, friend, "chat", "before");
		await m_chat.InsertChannelMessage(db, 6, friend, "chat", "other room");
		long insult = (await m_chat.InsertChannelMessage(db, 5, suspect, "chat", "insult")).ID;
		await m_chat.InsertChannelMessage(db, 5, friend, "chat", "after");
		long own = (await m_chat.InsertChannelMessage(db, 5, witness, "chat", "mine")).ID;
		long hidden = (await m_chat.InsertChannelMessage(db, 5, blocked, "chat", "hidden")).ID;
		long private_ = (await m_chat.InsertDirectMessage(db, suspect, friend, "chat", "not yours")).ID;
		long lobby = (await m_chat.InsertLobbyMessage(db, 940001, null, suspect, "chat", "lobby line")).ID;

		MessageService messages = Service(probe);
		Task<Result<Api.CreateReportResponse>> Report(long id, string? reason = null) => messages.ReportAsync(witness, new Api.CreateReportRequest { MessageId = id.ToString(), Reason = reason });
		foreach (long unseen in new[] { own, hidden, private_, lobby, 999999 })
		{
			Assert.Equal(ErrorCodes.NotFound, (await Report(unseen)).Code);
		}
		Assert.Equal(ErrorCodes.InvalidArgument, (await messages.ReportAsync(witness, new Api.CreateReportRequest())).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await messages.ReportAsync(witness, new Api.CreateReportRequest { MessageId = "1", UserId = suspect })).Code);

		Result<Api.CreateReportResponse> filed = await Report(insult, "rude");
		Assert.True(filed.Ok, filed.Code);
		Assert.Equal(ErrorCodes.ReportDuplicate, (await Report(insult)).Code);

		PlayerReport report = await db.PlayerReports.AsNoTracking().SingleAsync();
		Assert.Equal((filed.Data!.ReportId, witness, suspect, insult, "rude", PlayerReportStatuses.Open), (report.ID, report.ReporterID, report.ReportedUserID, report.MessageID, report.Reason, report.Status));
		Chat.ReportEvidence evidence = Chat.ReadEvidence(report);
		Assert.Equal(("insult", true), (evidence.Message!.Content, evidence.AfterPending));
		Assert.Equal(["before"], evidence.Before.Select(m => m.Content));

		// a member who was in the lobby when the line was sent received it
		LobbyChatAudience.Record(940001, [witness, suspect]);
		Assert.True((await Report(lobby)).Ok);

		// eight reports so far this minute, the tenth is the last
		Assert.Equal(ErrorCodes.NotFound, (await Report(own)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Report(own)).Code);
		Assert.Equal(ErrorCodes.RateLimited, (await Report(own)).Code);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlayerReportHoldsOnlyTheLinesTheReporterSaw(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long witness = await Reporter(db, 7001002);
		long suspect = await User(db, "Suspect", 3002);
		long friend = await User(db, "Buddy", 3003);
		await ProbeServices.Roles.RunAsync(db);
		long shared = (await ProbeServices.GroupChanges.CreateGroup(db, witness, "Shared", [witness, suspect, friend])).Group.ID;
		long other = (await ProbeServices.GroupChanges.CreateGroup(db, suspect, "Other", [suspect, friend, witness])).Group.ID;
		await ProbeServices.GroupChanges.LeaveGroup(db, other, witness);
		await m_chat.InsertChannelMessage(db, 5, suspect, "chat", "in the room");
		await m_chat.InsertDirectMessage(db, suspect, witness, "chat", "to you");
		await m_chat.InsertDirectMessage(db, suspect, friend, "chat", "not to you");
		await m_chat.InsertGroupMessage(db, shared, suspect, "chat", "in our group");
		await m_chat.InsertGroupMessage(db, other, suspect, "chat", "in their group");
		await m_chat.InsertLobbyMessage(db, 940002, null, suspect, "chat", "in their lobby");

		MessageService messages = Service(probe);
		Task<Result<Api.CreateReportResponse>> Report(long player, long? lobby = null) => messages.ReportAsync(witness, new Api.CreateReportRequest { UserId = player, LobbyId = lobby });
		Assert.Equal(ErrorCodes.InvalidArgument, (await Report(witness)).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await Report(suspect, 940002)).Code);
		Assert.Equal(ErrorCodes.NotFound, (await Report(999999)).Code);

		Assert.True((await Report(suspect)).Ok);
		Assert.Equal(ErrorCodes.ReportDuplicate, (await Report(suspect)).Code);
		PlayerReport report = await db.PlayerReports.AsNoTracking().SingleAsync();
		Assert.Equal((PlayerReportCategories.Other, (long?)null, (string?)null), (report.Category, report.MessageID, report.Reason));
		Assert.Equal(["in the room", "to you", "in our group"], Chat.ReadEvidence(report).Messages.Select(m => m.Content));

		// a closed report makes room for a new one
		Assert.True(await new ReportRepository().ResolveReport(db, report.ID, PlayerReportStatuses.Dismissed, null, AuditActorKinds.User, friend));
		Assert.False(await new ReportRepository().ResolveReport(db, report.ID, PlayerReportStatuses.Dismissed, null, AuditActorKinds.User, friend));
		Assert.True((await Report(suspect)).Ok);
	}
}
