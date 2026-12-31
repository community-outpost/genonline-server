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

using GenOnlineService.Api;
using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// Staff deleting chat messages, and players reporting messages and players
	public sealed class MessageService
	{
		private const int EvidenceMessages = 10;
		private const int EvidenceCandidates = 200;

		// One player report per reporter and player at a time on this copy, so the open report check holds
		private readonly SemaphoreSlim[] m_reportLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly ChatRepository m_messages;
		private readonly ReportRepository m_reports;
		private readonly UserRepository m_users;
		private readonly GroupRepository m_groups;
		private readonly MatchRepository m_matches;
		private readonly SessionRegistry m_sessions;

		public MessageService(IDbContextFactory<AppDbContext> dbFactory, ChatRepository messages, ReportRepository reports, UserRepository users, GroupRepository groups, MatchRepository matches, SessionRegistry sessions)
		{
			m_dbFactory = dbFactory;
			m_messages = messages;
			m_reports = reports;
			m_users = users;
			m_groups = groups;
			m_matches = matches;
			m_sessions = sessions;
		}

		public async Task<Result<Empty>> DeleteAsync(Int64 me, string messageText, string? reason, Func<string, Task<Failure?>> requirePermission)
		{
			Failure? failure = await requirePermission(Permissions.ChatDeleteAny);
			if (failure != null)
			{
				return failure.Value;
			}
			if (reason != null && reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}
			if (!RealtimeHub.TryParseMessageID(messageText, out Int64 messageID))
			{
				return Result.Invalid("id");
			}

			ChatMessage row;
			List<long> groupMembers = new();
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				// staff delete their own messages and those of lower ranked users only, checked before any change
				ChatMessage? existing = await m_messages.GetMessage(db, messageID);
				if (existing == null)
				{
					return Result.NotFound("message");
				}
				if (existing.SenderID != me && !StaffRoles.CanModerate(me, existing.SenderID))
				{
					return Result.Fail(ErrorCodes.ModerationTargetOutranks);
				}

				Database.ChatTombstone tombstone = await m_messages.TombstoneMessage(db, messageID);
				if (tombstone.Message == null)
				{
					return Result.NotFound("message");
				}
				if (tombstone.AlreadyDeleted)
				{
					return Result.Success();
				}
				row = tombstone.Message;

				// ids only, the audit row never holds the chat text
				object details = new { kind = row.Kind, sender_id = row.SenderID, channel_id = row.ChannelID, lobby_id = row.LobbyID, match_id = row.MatchID, recipient_id = row.RecipientID, group_id = row.GroupID };
				await Database.Moderation.LogAction(db, SanctionActions.ApiActorOf(me), ModerationActions.MessageDelete, AuditTargetKinds.Message, messageID, reason, details);

				if (row.Kind == ChatMessageKinds.Group)
				{
					Database.GroupInfo? group = await m_groups.GetGroup(db, row.GroupID ?? -1);
					groupMembers = group == null ? new List<long>() : GroupAudience.Of(group).ToList();
				}
			}

			string id = messageID.ToString(CultureInfo.InvariantCulture);
			switch (row.Kind)
			{
				case ChatMessageKinds.Channel:
				{
					string channel = Database.Chat.ChannelConversationKey(row.ChannelID ?? -1);
					await RealtimeOut.Group(RealtimeGroups.Channel(row.ChannelID ?? -1)).MessageDelete(new MessageRefEvent { ChannelId = channel, MessageId = id });
					break;
				}
				case ChatMessageKinds.Lobby:
				{
					Int64 lobbyID = row.LobbyID ?? -1;
					await RealtimeOut.Lobby(lobbyID).MessageDelete(new MessageRefEvent { ChannelId = RealtimeGroups.Lobby(lobbyID), MessageId = id });
					break;
				}
				case ChatMessageKinds.Match:
				{
					// the lobby group only reaches players while the lobby exists, the match line has no other audience
					if (row.LobbyID is Int64 matchLobby)
					{
						await RealtimeOut.Lobby(matchLobby).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.MatchConversationKey(row.MatchID ?? -1), MessageId = id });
					}
					break;
				}
				case ChatMessageKinds.Group:
				{
					// the current audience, a member who left lost the history with the group
					await RealtimeOut.Users(groupMembers).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.GroupConversationKey(row.GroupID ?? -1), MessageId = id });
					break;
				}
				default:
				{
					Int64 recipient = row.RecipientID ?? -1;
					await RealtimeOut.User(row.SenderID).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.DirectConversationKey(recipient), MessageId = id });
					await RealtimeOut.User(recipient).MessageDelete(new MessageRefEvent { ChannelId = Database.Chat.DirectConversationKey(row.SenderID), MessageId = id });
					break;
				}
			}
			return Result.Success();
		}

		// a report names exactly one of a message and a player; both share the report rate limit
		public async Task<Result<CreateReportResponse>> ReportAsync(Int64 me, CreateReportRequest request)
		{
			if (request.Reason != null && request.Reason.Length > Database.Chat.MaximumReasonLength)
			{
				return Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = Database.Chat.MaximumReasonLength });
			}
			if (request.MessageId != null && request.UserId != null)
			{
				return Result.Invalid("user_id");
			}

			if (request.UserId is long player)
			{
				string category = request.Category ?? PlayerReportCategories.Other;
				if (!PlayerReportCategories.All.Contains(category))
				{
					return Result.Invalid("category");
				}
				return await ReportPlayerAsync(me, player, request.Reason, category, request.MatchId, request.LobbyId);
			}

			// a message report is about the message: it is chat, and the message names its own lobby and match
			if (request.Category != null && request.Category != PlayerReportCategories.Chat)
			{
				return Result.Invalid("category");
			}
			if (request.MatchId != null || request.LobbyId != null)
			{
				return Result.Invalid(request.MatchId != null ? "match_id" : "lobby_id");
			}

			if (!RealtimeHub.TryParseMessageID(request.MessageId, out Int64 messageID))
			{
				return Result.Invalid("message_id");
			}

			if (!ReportRateLimiter.TryConsume(me, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs });
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			ChatMessage? row = await m_messages.GetMessage(db, messageID);

			// a message the caller never received answers like an unknown one, so reports cannot probe for messages
			bool received = row != null && (row.Kind == ChatMessageKinds.Group
				? row.SenderID != me && await GroupAudience.IsAudienceAsync(m_groups, db, row.GroupID ?? -1, me)
				: ReceivedBy(row, me));
			if (row == null || !received || ((await RealtimeHub.BlockedEitherWayAsync(db, me)).Contains(row.SenderID) && !(row.Kind == ChatMessageKinds.Direct && RealtimeHub.IsStaffConversation(me, row.SenderID))))
			{
				return Result.NotFound("message");
			}

			string? reason = String.IsNullOrEmpty(request.Reason) ? null : request.Reason;
			(Database.ReportResult result, long reportID) = await m_reports.CreateReport(db, row, me, reason);
			return result == Database.ReportResult.Duplicate ? Result.Fail(ErrorCodes.ReportDuplicate) : Result.Success(new CreateReportResponse { ReportId = reportID });
		}

		private async Task<Result<CreateReportResponse>> ReportPlayerAsync(Int64 me, Int64 player, string? reason, string category, long? matchID, long? lobbyID)
		{
			if (player <= 0 || player == me)
			{
				return Result.Invalid("user_id");
			}
			// a lobby counts while the service still knows who was in it (lobby chat's audience), so a report cannot name any lobby
			if (lobbyID != null && (lobbyID <= 0 || !LobbyChatAudience.WasMember(lobbyID.Value, me) || !LobbyChatAudience.WasMember(lobbyID.Value, player)))
			{
				return Result.Invalid("lobby_id");
			}

			if (!ReportRateLimiter.TryConsume(me, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs });
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await m_users.Exists(db, player))
			{
				return Result.NotFound("user");
			}
			if (matchID != null && !await BothPlayedAsync(db, matchID.Value, me, player))
			{
				return Result.Invalid("match_id");
			}

			SemaphoreSlim gate = m_reportLocks[(int)((UInt64)HashCode.Combine(me, player) % (UInt64)m_reportLocks.Length)];
			await gate.WaitAsync();
			try
			{
				if (await m_reports.HasOpenPlayerReport(db, me, player))
				{
					return Result.Fail(ErrorCodes.ReportDuplicate);
				}

				List<ChatMessage> evidence = await EvidenceAsync(db, me, player);
				List<ChatMessage> matchLines = matchID == null ? [] : VisibleMatchLines(await m_messages.GetMatchMessagesBy(db, matchID.Value, player, EvidenceCandidates), me, matchID.Value);
				long reportID = await m_reports.CreatePlayerReport(db, me, player, String.IsNullOrEmpty(reason) ? null : reason, evidence, category, matchID, lobbyID, matchLines);
				return Result.Success(new CreateReportResponse { ReportId = reportID });
			}
			finally
			{
				gate.Release();
			}
		}

		private async Task<bool> BothPlayedAsync(AppDbContext db, long matchID, long me, long player)
		{
			if (matchID <= 0)
			{
				return false;
			}
			MatchHistory_Entry? entry = await m_matches.LoadMatchHistoryEntryAsync(db, matchID);
			if (entry == null)
			{
				return false;
			}
			HashSet<long> players = Rest.MatchResponse.UserIdsOf(entry).ToHashSet();
			return players.Contains(me) && players.Contains(player);
		}

		// Up to 10 of the player's latest messages the reporter could see, oldest first. Channel and lobby messages follow ReceivedBy, group messages
		// need the reporter in the group, a block either way hides both; direct messages are those the player sent to the reporter.
		private async Task<List<ChatMessage>> EvidenceAsync(AppDbContext db, Int64 me, Int64 player)
		{
			bool blocked = (await RealtimeHub.BlockedEitherWayAsync(db, me)).Contains(player);
			HashSet<long> groups = (await m_groups.GetGroupsOf(db, me, StaffRoles.RolesOf(me))).Select(g => g.Group.ID).ToHashSet();
			List<ChatMessage> recent = await m_messages.GetRecentMessagesBy(db, player, EvidenceCandidates);

			List<ChatMessage> seen = recent.Where(m => m.Kind switch
			{
				ChatMessageKinds.Direct => m.RecipientID == me,
				ChatMessageKinds.Group => !blocked && groups.Contains(m.GroupID ?? -1),
				_ => !blocked && ReceivedBy(m, me)
			}).Take(EvidenceMessages).ToList();
			seen.Reverse();
			return seen;
		}

		// Up to 10 lines of one match that the reporter saw in game, those to everyone or addressed to the reporter, oldest first
		internal static List<ChatMessage> VisibleMatchLines(IEnumerable<ChatMessage> lines, Int64 reporter, Int64 matchID)
		{
			List<ChatMessage> seen = lines
				.Where(m => m.Kind == ChatMessageKinds.Match && m.MatchID == matchID && (m.Scope == ChatMessageScopes.Everyone || Database.Chat.DecodeMentions(m.Recipients).Contains(reporter)))
				.OrderByDescending(m => m.ID).Take(EvidenceMessages).ToList();
			seen.Reverse();
			return seen;
		}

		// Members who left since still count. Direct: the recipient. Channel: any user (history is public). Group: any other current member, checked by the caller.
		// Lobby: a member when the lobby chat was sent (kept 24 h after its last message), a current member, or a player of its match.
		// The author never reports their own message; the caller checks blocks.
		private bool ReceivedBy(ChatMessage row, Int64 userID)
		{
			if (row.SenderID == userID)
			{
				return false;
			}

			switch (row.Kind)
			{
				case ChatMessageKinds.Direct:
					return row.RecipientID == userID;
				case ChatMessageKinds.Channel:
					return true;
				case ChatMessageKinds.Lobby:
				{
					Int64 lobbyID = row.LobbyID ?? -1;
					if (LobbyChatAudience.WasMember(lobbyID, userID))
					{
						return true;
					}

					List<UserSession> sessions = m_sessions.GetAllDataFromUser(userID);
					return sessions.Any(s => s.currentLobbyID != -1 && s.currentLobbyID == lobbyID)
						|| (row.MatchID is Int64 matchID && matchID > 0 && sessions.Any(s => s.WasPlayerInMatch((UInt64)matchID, out _, out _, out _)));
				}
				default:
					return false;
			}
		}
	}

	public static class ChatWiring
	{
		public static IServiceCollection AddChat(this IServiceCollection services) => services
			.AddMatches()
			.AddSingleton<ChatRepository>()
			.AddSingleton<ReportRepository>()
			.AddSingleton<GroupRepository>()
			.AddSingleton<MessageService>()
			.AddSingleton<ChatLogRepository>()
			.AddSingleton<Rest.ChatLogService>()
			.AddFeedback()
			.AddSingleton<ChatRetention>()
			.AddSingleton<MatchChat>()
			.AddSingleton<Realtime.ChatSending>()
			.AddSingleton<Rest.StaffWebChatService>()
			.AddSingleton(sp => new ChatTranslation(ChatTranslator.Create(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), sp.GetRequiredService<ChatRepository>())));
	}
}
