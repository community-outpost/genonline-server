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

using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The queries of the chat as staff read it: the public log, the live feeds and the stored translations
	public sealed class ChatLogRepository
	{
		// The lines staff read, newest first with the deleted ones: one public conversation (kind and id), its lines of one sender, or
		// every channel, lobby and match line of one sender, never direct or group lines
		public async Task<List<ChatMessage>> GetLog(AppDbContext db, string? kind, long? conversationId, long? senderId, DateTime? from, DateTime? to, long? beforeId, int limit, CancellationToken cancellationToken = default)
		{
			IQueryable<ChatMessage> query = PublicLog(db, kind, conversationId, senderId);
			if (from is DateTime start)
			{
				query = query.Where(m => m.CreatedAt >= start);
			}
			if (to is DateTime end)
			{
				query = query.Where(m => m.CreatedAt < end);
				// The scan runs newest first by id, so without an id bound an old end walks every newer line first
				DateTime clear = end + LogTimeSlack;
				if (await db.ChatMessages.AsNoTracking().Where(m => m.CreatedAt >= clear).OrderBy(m => m.CreatedAt).Select(m => (long?)m.ID).FirstOrDefaultAsync(cancellationToken) is long bound)
				{
					query = query.Where(m => m.ID < bound);
				}
			}
			if (beforeId is long before)
			{
				query = query.Where(m => m.ID < before);
			}
			return await query.OrderByDescending(m => m.ID).Take(limit).ToListAsync(cancellationToken);
		}

		// How far a line's time may trail a line with a higher id (commit order, the clocks of the service copies)
		public static readonly TimeSpan LogTimeSlack = TimeSpan.FromHours(1);

		// The lobbies and matches among the newest scanned lines, the most recent first, with the time of their last line
		public async Task<List<(string Kind, long ID, DateTime LastAt)>> GetRecentConversations(AppDbContext db, int scanned, int limit, CancellationToken cancellationToken = default)
		{
			var lines = await db.ChatMessages.AsNoTracking().Where(m => m.Kind == ChatMessageKinds.Lobby || m.Kind == ChatMessageKinds.Match).OrderByDescending(m => m.ID).Take(scanned)
				.Select(m => new { m.Kind, m.LobbyID, m.MatchID, m.CreatedAt }).ToListAsync(cancellationToken);
			return lines.Select(m => (m.Kind, ID: (m.Kind == ChatMessageKinds.Lobby ? m.LobbyID : m.MatchID) ?? 0, LastAt: DateTime.SpecifyKind(m.CreatedAt, DateTimeKind.Utc)))
				.DistinctBy(c => (c.Kind, c.ID)).Take(limit).ToList();
		}

		// Oldest first, for the live log: the lines after afterId, and with since only the lines written from then on
		public async Task<List<ChatMessage>> GetLogAfter(AppDbContext db, string? kind, long? conversationId, long? senderId, long afterId, DateTime? since, int limit, CancellationToken cancellationToken = default)
		{
			IQueryable<ChatMessage> query = PublicLog(db, kind, conversationId, senderId).Where(m => m.ID > afterId);
			if (since is DateTime start)
			{
				query = query.Where(m => m.CreatedAt >= start);
			}
			return await query.OrderBy(m => m.ID).Take(limit).ToListAsync(cancellationToken);
		}

		// The lines the web chat of one staff member shows: the public rooms, their own groups and direct messages and, with the chat logs, every lobby and match.
		// Without since the lines after afterId, with it the lines up to afterId that were written or deleted from then on, which may have changed since they were read. Those come in pages, each after the last id of the one before
		public async Task<List<ChatMessage>> GetStaffFeedAfter(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, bool games, long afterId, DateTime? since, int limit, long pageAfter = 0, IReadOnlyCollection<long>? translated = null, CancellationToken cancellationToken = default)
		{
			long[] late = translated?.ToArray() ?? [];
			long[] groups = groupIds.ToArray();
			IQueryable<ChatMessage> query = db.ChatMessages.AsNoTracking().Where(m => m.Kind == ChatMessageKinds.Channel
				|| (m.Kind == ChatMessageKinds.Direct && (m.SenderID == userId || m.RecipientID == userId))
				|| (m.Kind == ChatMessageKinds.Group && m.GroupID != null && groups.Contains(m.GroupID.Value))
				|| (games && (m.Kind == ChatMessageKinds.Lobby || m.Kind == ChatMessageKinds.Match)));
			query = since is DateTime start
				? query.Where(m => m.ID > pageAfter && m.ID <= afterId && (m.CreatedAt >= start || m.DeletedAt >= start || late.Contains(m.ID)))
				: query.Where(m => m.ID > afterId);
			return await query.OrderBy(m => m.ID).Take(limit).ToListAsync(cancellationToken);
		}

		public async Task<long> LastMessageId(AppDbContext db, CancellationToken cancellationToken = default) =>
			await db.ChatMessages.AsNoTracking().MaxAsync(m => (long?)m.ID, cancellationToken) ?? 0;

		// Direct and group messages never reach the staff log
		private static IQueryable<ChatMessage> PublicLog(AppDbContext db, string? kind, long? conversationId, long? senderId)
		{
			IQueryable<ChatMessage> query = db.ChatMessages.AsNoTracking();
			query = kind switch
			{
				ChatMessageKinds.Channel => query.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == conversationId),
				ChatMessageKinds.Lobby => query.Where(m => m.Kind == ChatMessageKinds.Lobby && m.LobbyID == conversationId),
				ChatMessageKinds.Match => query.Where(m => m.Kind == ChatMessageKinds.Match && m.MatchID == conversationId),
				_ => query.Where(m => m.Kind == ChatMessageKinds.Channel || m.Kind == ChatMessageKinds.Lobby || m.Kind == ChatMessageKinds.Match)
			};
			if (senderId is long sender)
			{
				query = query.Where(m => m.SenderID == sender);
			}
			return query;
		}

		// the stored translation of each line that has one
		public async Task<Dictionary<long, string>> TranslationsOf(AppDbContext db, IReadOnlyCollection<long> messageIDs, CancellationToken cancellationToken = default) =>
			messageIDs.Count == 0 ? [] : (await db.ChatMessages.AsNoTracking().Where(m => messageIDs.Contains(m.ID) && m.Translation != null)
				.Select(m => new { m.ID, Text = m.Translation! }).ToListAsync(cancellationToken)).ToDictionary(m => m.ID, m => m.Text);
	}
}
