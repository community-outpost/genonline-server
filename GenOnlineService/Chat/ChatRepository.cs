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
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The stored messages, their history pages and the read markers; every method works on the caller's context.
	// Block filtering stays with the caller, the queries only take ids to leave out
	public sealed class ChatRepository
	{
		public Task<ChatMessage> InsertChannelMessage(AppDbContext db, long channelId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default)
		{
			return Insert(db, new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = channelId, SenderID = senderId, Type = type, Content = content, Mentions = Chat.EncodeMentions(mentions) }, cancellationToken);
		}

		public Task<ChatMessage> InsertLobbyMessage(AppDbContext db, long lobbyId, long? matchId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default)
		{
			return Insert(db, new ChatMessage { Kind = ChatMessageKinds.Lobby, LobbyID = lobbyId, MatchID = matchId, SenderID = senderId, Type = type, Content = content, Mentions = Chat.EncodeMentions(mentions) }, cancellationToken);
		}

		// The scope and recipients are stored as the game sent them, the text is never masked
		public Task<ChatMessage> InsertMatchMessage(AppDbContext db, long matchId, long? lobbyId, long senderId, string content, string scope, IReadOnlyList<long> recipients, CancellationToken cancellationToken = default)
		{
			return Insert(db, new ChatMessage { Kind = ChatMessageKinds.Match, MatchID = matchId, LobbyID = lobbyId, SenderID = senderId, Type = ChatMessageTypes.Chat, Content = content, Scope = scope, Recipients = Chat.EncodeMentions(recipients) }, cancellationToken);
		}

		public Task<ChatMessage> InsertDirectMessage(AppDbContext db, long senderId, long recipientId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default)
		{
			return Insert(db, new ChatMessage { Kind = ChatMessageKinds.Direct, SenderID = senderId, RecipientID = recipientId, Type = type, Content = content, Mentions = Chat.EncodeMentions(mentions) }, cancellationToken);
		}

		public Task<ChatMessage> InsertGroupMessage(AppDbContext db, long groupId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default)
		{
			return Insert(db, new ChatMessage { Kind = ChatMessageKinds.Group, GroupID = groupId, SenderID = senderId, Type = type, Content = content, Mentions = Chat.EncodeMentions(mentions) }, cancellationToken);
		}

		// Failures throw so the caller can answer the sender.
		private async Task<ChatMessage> Insert(AppDbContext db, ChatMessage message, CancellationToken cancellationToken)
		{
			if (message.Content.Length == 0 || message.Content.Length > Chat.MaximumContentLength)
			{
				throw new ArgumentOutOfRangeException(nameof(message), "Chat content must be 1 to 512 characters.");
			}

			message.CreatedAt = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			db.ChatMessages.Add(message);

			try
			{
				await db.SaveChangesAsync(cancellationToken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			return message;
		}

		public async Task<ChatPage> GetChannelHistory(AppDbContext db, long channelId, long? beforeId, int limit, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default)
		{
			limit = Math.Clamp(limit, 1, Chat.MaximumPageSize);

			IQueryable<ChatMessage> query = db.ChatMessages.AsNoTracking()
				.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == channelId);

			if (beforeId is long before)
			{
				query = query.Where(m => m.ID < before);
			}

			if (excludeSenderIds is { Count: > 0 })
			{
				long[] excluded = excludeSenderIds.ToArray();
				query = query.Where(m => !excluded.Contains(m.SenderID));
			}

			List<ChatMessage> rows = await query.OrderByDescending(m => m.ID).Take(limit + 1).ToListAsync(cancellationToken);
			return ToPage(rows, limit);
		}

		// Messages since the lobby was created; lobby ids restart with the service.
		public async Task<ChatPage> GetLobbyHistory(AppDbContext db, long lobbyId, DateTime since, long? beforeId, int limit, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default)
		{
			limit = Math.Clamp(limit, 1, Chat.MaximumPageSize);
			DateTime from = Chat.TruncateToMicroseconds(since);

			IQueryable<ChatMessage> query = db.ChatMessages.AsNoTracking()
				.Where(m => m.Kind == ChatMessageKinds.Lobby && m.LobbyID == lobbyId && m.CreatedAt >= from);

			if (beforeId is long before)
			{
				query = query.Where(m => m.ID < before);
			}

			if (excludeSenderIds is { Count: > 0 })
			{
				long[] excluded = excludeSenderIds.ToArray();
				query = query.Where(m => !excluded.Contains(m.SenderID));
			}

			List<ChatMessage> rows = await query.OrderByDescending(m => m.ID).Take(limit + 1).ToListAsync(cancellationToken);
			return ToPage(rows, limit);
		}

		public async Task<ChatPage> GetGroupHistory(AppDbContext db, long groupId, long? beforeId, int limit, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default)
		{
			limit = Math.Clamp(limit, 1, Chat.MaximumPageSize);

			IQueryable<ChatMessage> query = VisibleGroupMessages(db, groupId, excludeSenderIds);
			if (beforeId is long before)
			{
				query = query.Where(m => m.ID < before);
			}

			List<ChatMessage> rows = await query.OrderByDescending(m => m.ID).Take(limit + 1).ToListAsync(cancellationToken);
			return ToPage(rows, limit);
		}

		private IQueryable<ChatMessage> VisibleGroupMessages(AppDbContext db, long groupId, IReadOnlyCollection<long>? excludeSenderIds)
		{
			IQueryable<ChatMessage> query = db.ChatMessages.AsNoTracking().Where(m => m.GroupID == groupId);
			if (excludeSenderIds is { Count: > 0 })
			{
				long[] excluded = excludeSenderIds.ToArray();
				query = query.Where(m => !excluded.Contains(m.SenderID));
			}
			return query;
		}

		public async Task<ChatPage> GetDirectHistory(AppDbContext db, long userId, long otherUserId, long? beforeId, int limit, CancellationToken cancellationToken = default)
		{
			limit = Math.Clamp(limit, 1, Chat.MaximumPageSize);
			long before = beforeId ?? long.MaxValue;

			// One range scan per direction keeps both on their index and the merge happens here
			List<ChatMessage> sent = await db.ChatMessages.AsNoTracking()
				.Where(m => m.SenderID == userId && m.RecipientID == otherUserId && m.ID < before)
				.OrderByDescending(m => m.ID).Take(limit + 1).ToListAsync(cancellationToken);

			List<ChatMessage> received = await db.ChatMessages.AsNoTracking()
				.Where(m => m.SenderID == otherUserId && m.RecipientID == userId && m.ID < before)
				.OrderByDescending(m => m.ID).Take(limit + 1).ToListAsync(cancellationToken);

			List<ChatMessage> rows = sent.Concat(received).OrderByDescending(m => m.ID).Take(limit + 1).ToList();
			return ToPage(rows, limit);
		}

		// includeUser picks whose conversation is listed, before the limit applies
		public async Task<List<DirectConversation>> GetDirectConversations(AppDbContext db, long userId, int maxConversations = 50, Func<long, bool>? includeUser = null, CancellationToken cancellationToken = default)
		{
			var outgoing = await db.ChatMessages.AsNoTracking()
				.Where(m => m.SenderID == userId && m.RecipientID != null)
				.GroupBy(m => m.RecipientID!.Value)
				.Select(g => new { Other = g.Key, Last = g.Max(m => m.ID) })
				.ToListAsync(cancellationToken);

			var incoming = await db.ChatMessages.AsNoTracking()
				.Where(m => m.RecipientID == userId)
				.GroupBy(m => m.SenderID)
				.Select(g => new { Other = g.Key, Last = g.Max(m => m.ID) })
				.ToListAsync(cancellationToken);

			Dictionary<long, long> lastIncoming = incoming.ToDictionary(x => x.Other, x => x.Last);
			Dictionary<long, long> lastAny = new(lastIncoming);
			foreach (var row in outgoing)
			{
				lastAny[row.Other] = lastAny.TryGetValue(row.Other, out long existing) ? Math.Max(existing, row.Last) : row.Last;
			}

			List<KeyValuePair<long, long>> selected = lastAny
				.Where(kv => includeUser == null || includeUser(kv.Key))
				.OrderByDescending(kv => kv.Value)
				.Take(maxConversations)
				.ToList();

			if (selected.Count == 0)
			{
				return new List<DirectConversation>();
			}

			long[] lastIds = selected.Select(kv => kv.Value).ToArray();
			Dictionary<long, ChatMessage> lastMessages = await db.ChatMessages.AsNoTracking()
				.Where(m => lastIds.Contains(m.ID))
				.ToDictionaryAsync(m => m.ID, cancellationToken);

			long[] senders = selected.Where(kv => lastIncoming.ContainsKey(kv.Key)).Select(kv => kv.Key).ToArray();
			Dictionary<long, int> unreadBySender = senders.Length > 0 ? await GetUnreadDirect(db, userId, senders, cancellationToken) : new();

			List<DirectConversation> result = new(selected.Count);
			foreach (var (other, lastId) in selected)
			{
				if (lastMessages.TryGetValue(lastId, out ChatMessage? last))
				{
					result.Add(new DirectConversation(other, unreadBySender.GetValueOrDefault(other), last));
				}
			}

			return result;
		}

		// The unread direct lines to the user by sender, of the given senders or of everyone
		public async Task<Dictionary<long, int>> GetUnreadDirect(AppDbContext db, long userId, long[]? senders = null, CancellationToken cancellationToken = default)
		{
			IQueryable<ChatMessage> received = db.ChatMessages.AsNoTracking().Where(m => m.RecipientID == userId && m.DeletedAt == null);
			if (senders != null)
			{
				received = received.Where(m => senders.Contains(m.SenderID));
			}
			var rows = await (
				from m in received
				join r in db.ChatReadMarkers.AsNoTracking().Where(r => r.UserID == userId)
					on Chat.DirectConversationPrefix + m.SenderID.ToString() equals r.Conversation into joined
				from r in joined.DefaultIfEmpty()
				where r == null || m.ID > r.LastReadMessageID
				group m by m.SenderID into g
				select new { Sender = g.Key, Count = g.Count() })
				.ToListAsync(cancellationToken);
			return rows.ToDictionary(x => x.Sender, x => x.Count);
		}

		// The unread lines of the user by group, in one query for all groups: after their read marker, not their own and not deleted
		public async Task<Dictionary<long, int>> GetUnreadGroups(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default)
		{
			if (groupIds.Count == 0)
			{
				return new();
			}
			long[] groups = groupIds.ToArray();
			long[] excluded = excludeSenderIds?.ToArray() ?? [];
			// counted per group, so the index on group and id starts at the read marker and the read lines are never visited
			var rows = await db.ChatGroups.AsNoTracking().Where(g => groups.Contains(g.ID)).Select(g => new
			{
				Group = g.ID,
				Count = db.ChatMessages.Count(m => m.GroupID == g.ID
					&& m.ID > db.ChatReadMarkers.Where(r => r.UserID == userId && r.Conversation == Chat.GroupConversationPrefix + g.ID.ToString()).Select(r => r.LastReadMessageID).FirstOrDefault()
					&& m.SenderID != userId && m.DeletedAt == null && !excluded.Contains(m.SenderID))
			}).ToListAsync(cancellationToken);
			return rows.Where(x => x.Count > 0).ToDictionary(x => x.Group, x => x.Count);
		}

		// The staff groups the user is in, as a member or by a linked role
		public async Task<long[]> GetStaffGroupIdsOf(AppDbContext db, long userId, IReadOnlyCollection<string> userRoles, CancellationToken cancellationToken = default)
		{
			string[] roles = userRoles.ToArray();
			return await db.ChatGroups.AsNoTracking().Where(g => g.Kind == GroupKind.Staff
				&& (db.ChatGroupMembers.Any(m => m.GroupID == g.ID && m.UserID == userId) || db.ChatGroupRoles.Any(r => r.GroupID == g.ID && roles.Contains(r.Role)))).Select(g => g.ID).ToArrayAsync(cancellationToken);
		}

		public async Task<List<GroupConversation>> GetGroupConversations(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default)
		{
			if (groupIds.Count == 0)
			{
				return new();
			}
			// three queries however many groups there are
			long[] groups = groupIds.ToArray();
			long[] excluded = excludeSenderIds?.ToArray() ?? [];
			// the newest line of each group from the end of its index
			List<long> lastIds = await db.ChatGroups.AsNoTracking().Where(g => groups.Contains(g.ID))
				.Select(g => db.ChatMessages.Where(m => m.GroupID == g.ID && !excluded.Contains(m.SenderID)).OrderByDescending(m => m.ID).Select(m => m.ID).FirstOrDefault()).ToListAsync(cancellationToken);
			Dictionary<long, ChatMessage> last = await db.ChatMessages.AsNoTracking().Where(m => lastIds.Contains(m.ID)).ToDictionaryAsync(m => m.GroupID!.Value, cancellationToken);
			Dictionary<long, int> unread = await GetUnreadGroups(db, userId, groups, excluded, cancellationToken);
			return groups.Select(id => new GroupConversation(id, unread.GetValueOrDefault(id), last.GetValueOrDefault(id))).ToList();
		}

		public async Task<bool> HasDirectMessage(AppDbContext db, long senderId, long recipientId, CancellationToken cancellationToken = default)
		{
			return await db.ChatMessages.AnyAsync(m => m.Kind == ChatMessageKinds.Direct && m.SenderID == senderId && m.RecipientID == recipientId, cancellationToken);
		}

		public async Task<Dictionary<string, long>> GetReadMarkers(AppDbContext db, long userId, string? conversationPrefix = null, CancellationToken cancellationToken = default)
		{
			IQueryable<ChatReadMarker> query = db.ChatReadMarkers.AsNoTracking().Where(r => r.UserID == userId);

			if (!String.IsNullOrEmpty(conversationPrefix))
			{
				query = query.Where(r => r.Conversation.StartsWith(conversationPrefix));
			}

			return await query.ToDictionaryAsync(r => r.Conversation, r => r.LastReadMessageID, cancellationToken);
		}

		public async Task<bool> MarkConversationRead(AppDbContext db, long userId, string conversation, CancellationToken cancellationToken = default)
		{
			long? newest = null;
			if (conversation.StartsWith(Chat.DirectConversationPrefix, StringComparison.Ordinal) && long.TryParse(conversation.AsSpan(Chat.DirectConversationPrefix.Length), out long other))
			{
				newest = await db.ChatMessages.AsNoTracking()
					.Where(m => (m.SenderID == userId && m.RecipientID == other) || (m.SenderID == other && m.RecipientID == userId))
					.MaxAsync(m => (long?)m.ID, cancellationToken);
			}
			else if (conversation.StartsWith(Chat.GroupConversationPrefix, StringComparison.Ordinal) && long.TryParse(conversation.AsSpan(Chat.GroupConversationPrefix.Length), out long groupId))
			{
				newest = await db.ChatMessages.AsNoTracking()
					.Where(m => m.Kind == ChatMessageKinds.Group && m.GroupID == groupId)
					.MaxAsync(m => (long?)m.ID, cancellationToken);
			}

			return newest != null && await SetReadMarker(db, userId, conversation, newest.Value, cancellationToken);
		}

		// Moves forward only.
		public async Task<bool> SetReadMarker(AppDbContext db, long userId, string conversation, long messageId, CancellationToken cancellationToken = default)
		{
			if (conversation.Length == 0 || conversation.Length > Chat.MaximumConversationLength)
			{
				throw new ArgumentOutOfRangeException(nameof(conversation));
			}

			if (!await MessageBelongsTo(db, userId, conversation, messageId, cancellationToken))
			{
				return false;
			}

			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);

			for (int attempt = 0; attempt < 2; attempt++)
			{
				int updated = await db.ChatReadMarkers
					.Where(r => r.UserID == userId && r.Conversation == conversation && r.LastReadMessageID < messageId)
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.LastReadMessageID, messageId).SetProperty(r => r.UpdatedAt, now), cancellationToken);

				if (updated > 0)
				{
					return true;
				}

				bool exists = await db.ChatReadMarkers.AnyAsync(r => r.UserID == userId && r.Conversation == conversation, cancellationToken);
				if (exists)
				{
					return false;
				}

				db.ChatReadMarkers.Add(new ChatReadMarker { UserID = userId, Conversation = conversation, LastReadMessageID = messageId, UpdatedAt = now });

				try
				{
					await db.SaveChangesAsync(cancellationToken);
					return true;
				}
				catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
				{
					// Another connection created the row first, the update path runs again
				}
				finally
				{
					db.ChangeTracker.Clear();
				}
			}

			return false;
		}

		private async Task<bool> MessageBelongsTo(AppDbContext db, long userId, string conversation, long messageId, CancellationToken cancellationToken)
		{
			if (conversation.StartsWith(Chat.DirectConversationPrefix, StringComparison.Ordinal) && long.TryParse(conversation.AsSpan(Chat.DirectConversationPrefix.Length), out long other))
			{
				return await db.ChatMessages.AnyAsync(m => m.ID == messageId && ((m.SenderID == userId && m.RecipientID == other) || (m.SenderID == other && m.RecipientID == userId)), cancellationToken);
			}

			if (conversation.StartsWith(Chat.ChannelConversationPrefix, StringComparison.Ordinal) && long.TryParse(conversation.AsSpan(Chat.ChannelConversationPrefix.Length), out long channelId))
			{
				return await db.ChatMessages.AnyAsync(m => m.ID == messageId && m.Kind == ChatMessageKinds.Channel && m.ChannelID == channelId, cancellationToken);
			}

			// membership is the caller's check, the message only has to be in the group
			if (conversation.StartsWith(Chat.GroupConversationPrefix, StringComparison.Ordinal) && long.TryParse(conversation.AsSpan(Chat.GroupConversationPrefix.Length), out long groupId))
			{
				return await db.ChatMessages.AnyAsync(m => m.ID == messageId && m.Kind == ChatMessageKinds.Group && m.GroupID == groupId, cancellationToken);
			}

			return false;
		}

		public async Task<ChatMessage?> GetMessage(AppDbContext db, long messageId, CancellationToken cancellationToken = default)
		{
			return await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.ID == messageId, cancellationToken);
		}

		public async Task<ChatTombstone> TombstoneMessage(AppDbContext db, long messageId, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);

			int updated = await db.ChatMessages
				.Where(m => m.ID == messageId && m.DeletedAt == null)
				.ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, now), cancellationToken);

			ChatMessage? message = await GetMessage(db, messageId, cancellationToken);
			return new ChatTombstone(message, message != null && updated == 0);
		}

		// The room's live messages since the time, from the given senders only, become tombstones at once
		public Task<int> TombstoneChannelMessages(AppDbContext db, long channelId, DateTime since, IReadOnlyCollection<long> senderIds, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			return ChannelMessagesSince(db, channelId, since)
				.Where(m => senderIds.Contains(m.SenderID))
				.ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, now), cancellationToken);
		}

		public Task<List<long>> ChannelSendersSince(AppDbContext db, long channelId, DateTime since) =>
			ChannelMessagesSince(db, channelId, since).Select(m => m.SenderID).Distinct().ToListAsync();

		// Of the newest messages a client holds, the live ones since the time from the given senders
		public Task<List<long>> NewestChannelMessagesSince(AppDbContext db, long channelId, int newest, DateTime since, IReadOnlyCollection<long> senderIds) =>
			db.ChatMessages.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == channelId)
				.OrderByDescending(m => m.ID).Take(newest)
				.Where(m => m.CreatedAt >= since && m.DeletedAt == null && senderIds.Contains(m.SenderID))
				.Select(m => m.ID).ToListAsync();

		private IQueryable<ChatMessage> ChannelMessagesSince(AppDbContext db, long channelId, DateTime since) =>
			db.ChatMessages.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == channelId && m.CreatedAt >= since && m.DeletedAt == null);

		public Task<int> SetTranslation(AppDbContext db, long messageId, string translation, CancellationToken cancellationToken = default)
		{
			return db.ChatMessages.Where(m => m.ID == messageId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Translation, translation), cancellationToken);
		}

		public Task<int> DeleteMessagesBefore(AppDbContext db, DateTime cutoff, CancellationToken cancellationToken = default) =>
			db.ChatMessages.Where(m => m.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);

		// A marker untouched for the retention period only points at purged messages
		public Task<int> DeleteReadMarkersBefore(AppDbContext db, DateTime cutoff, CancellationToken cancellationToken = default) =>
			db.ChatReadMarkers.Where(r => r.UpdatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);

		private ChatPage ToPage(List<ChatMessage> newestFirst, int limit)
		{
			bool hasMore = newestFirst.Count > limit;
			if (hasMore)
			{
				newestFirst.RemoveRange(limit, newestFirst.Count - limit);
			}

			newestFirst.Reverse();
			return new ChatPage(newestFirst, hasMore);
		}

		// Who may write in the chat of a match: when it started, null for an unknown match, and the accounts that played a slot
		public async Task<(DateTime? StartedAt, List<long> Roster)> MatchRosterOf(AppDbContext db, long matchId, CancellationToken cancellationToken = default)
		{
			DateTime? startedAt = matchId <= 0 ? null : await db.Matches.AsNoTracking().Where(m => m.Id == matchId).Select(m => (DateTime?)m.StartedAt).FirstOrDefaultAsync(cancellationToken);
			List<long> roster = startedAt == null ? [] : await db.MatchPlayers.AsNoTracking().Where(p => p.MatchId == matchId && p.UserId != null).Select(p => p.UserId!.Value).ToListAsync(cancellationToken);
			return (startedAt, roster);
		}

		// The newest match lines of one player in one match, the caller keeps the ones a reporter could see
		public async Task<List<ChatMessage>> GetMatchMessagesBy(AppDbContext db, long matchId, long senderId, int limit, CancellationToken cancellationToken = default)
		{
			return await db.ChatMessages.AsNoTracking().Where(m => m.Kind == ChatMessageKinds.Match && m.MatchID == matchId && m.SenderID == senderId).OrderByDescending(m => m.ID).Take(limit).ToListAsync(cancellationToken);
		}

		public async Task<List<ChatMessage>> GetRecentMessagesBy(AppDbContext db, long senderId, int limit, CancellationToken cancellationToken = default)
		{
			return await db.ChatMessages.AsNoTracking().Where(m => m.SenderID == senderId).OrderByDescending(m => m.ID).Take(limit).ToListAsync(cancellationToken);
		}

		public static IQueryable<ChatMessage> ConversationOf(AppDbContext db, ChatMessage message)
		{
			IQueryable<ChatMessage> conversation = db.ChatMessages.AsNoTracking();
			return message.Kind switch
			{
				ChatMessageKinds.Channel => conversation.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == message.ChannelID),
				ChatMessageKinds.Lobby => conversation.Where(m => m.Kind == ChatMessageKinds.Lobby && m.LobbyID == message.LobbyID),
				ChatMessageKinds.Group => conversation.Where(m => m.Kind == ChatMessageKinds.Group && m.GroupID == message.GroupID),
				ChatMessageKinds.Match => conversation.Where(m => m.Kind == ChatMessageKinds.Match && m.MatchID == message.MatchID),
				_ => conversation.Where(m => m.Kind == ChatMessageKinds.Direct && ((m.SenderID == message.SenderID && m.RecipientID == message.RecipientID) || (m.SenderID == message.RecipientID && m.RecipientID == message.SenderID)))
			};
		}

		public async Task<List<ChatMessage>> GetMessagesAfter(AppDbContext db, ChatMessage message, CancellationToken cancellationToken = default)
		{
			return await ConversationOf(db, message).Where(m => m.ID > message.ID).OrderBy(m => m.ID).Take(Chat.SnapshotContextMessages).ToListAsync(cancellationToken);
		}

		public Task<int> DeleteMessagesOf(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.ChatMessages.Where(m => m.SenderID == userId).ExecuteDeleteAsync(cancellationToken);

		// The user's own markers and those of others in a direct conversation with the user
		public Task<int> DeleteReadMarkersOf(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			string conversationWithUser = Chat.DirectConversationKey(userId);
			return db.ChatReadMarkers.Where(r => r.UserID == userId || r.Conversation == conversationWithUser).ExecuteDeleteAsync(cancellationToken);
		}
	}
}
