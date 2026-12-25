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
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// Kind is null for the lines of a player across every public conversation, and the times are a start and an exclusive end
	public sealed record ChatLogFilter(string? Kind, long? ConversationID, long? UserID, DateTime? From, DateTime? To, long? BeforeID, int Limit);

	public static class StaffChatLogs
	{
		public const int DefaultLimit = 50;
		public const int MaximumLimit = 200;

		public const int LiveBatch = 500;
		public static readonly TimeSpan LivePoll = TimeSpan.FromSeconds(1);
		public static readonly TimeSpan LiveHeartbeat = TimeSpan.FromSeconds(15);
		// A line may commit after a line with a higher id, so each poll looks back this far and skips the lines already sent
		public static readonly TimeSpan LiveLookBack = TimeSpan.FromSeconds(10);
		// The stream ends after this long so the reconnect checks the sign-in and the permission again
		public static readonly TimeSpan LiveDuration = TimeSpan.FromMinutes(10);

		// No conversation and no player read every public conversation. Only public conversations are readable: dm: and group: are refused with every other prefix
		public static (ChatLogFilter? Filter, Failure? Failure) ReadFilter(string? conversation, string? userID, string? from, string? to, string? beforeID, string? limit)
		{
			string? kind = null;
			long? conversationID = null;
			if (conversation != null)
			{
				if (!RealtimeHub.TryParseChannel(conversation, out string parsed, out long id) || parsed is not ("channel" or "lobby" or "match"))
				{
					return (null, Result.Invalid("conversation"));
				}
				kind = parsed;
				conversationID = id;
			}

			long? user = null;
			if (userID != null)
			{
				if (!long.TryParse(userID, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedUser) || parsedUser <= 0)
				{
					return (null, Result.Invalid("user_id"));
				}
				user = parsedUser;
			}

			(DateTime? start, bool fromValid) = StaffMatchActions.ReadTime(from, endOfDay: false);
			if (!fromValid)
			{
				return (null, Result.Invalid("from"));
			}
			(DateTime? end, bool toValid) = StaffMatchActions.ReadTime(to, endOfDay: true);
			if (!toValid)
			{
				return (null, Result.Invalid("to"));
			}

			long? before = null;
			if (beforeID != null)
			{
				if (!long.TryParse(beforeID, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedBefore) || parsedBefore <= 0)
				{
					return (null, Result.Invalid("before_id"));
				}
				before = parsedBefore;
			}

			int count = DefaultLimit;
			if (limit != null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > MaximumLimit))
			{
				return (null, Result.Invalid("limit"));
			}
			return (new ChatLogFilter(kind, conversationID, user, start, end, before, count), null);
		}

		// The filter only, the audit row never holds chat text
		public static object AuditDetails(ChatLogFilter filter) => new
		{
			conversation = filter.Kind == null ? null : filter.Kind + ":" + filter.ConversationID?.ToString(CultureInfo.InvariantCulture),
			user_id = filter.UserID,
			from = filter.From,
			to = filter.To,
			before_id = filter.BeforeID,
			limit = filter.Limit
		};

		public static PortalChatLogLine LineOf(ChatMessage row, IReadOnlyDictionary<long, (string Name, int Tag)> names)
		{
			(string name, int tag) = names.TryGetValue(row.SenderID, out (string Name, int Tag) found) ? found : (String.Empty, 0);
			return new PortalChatLogLine
			{
				Id = row.ID,
				Conversation = RealtimeHub.ConversationIDOf(row, row.SenderID),
				Sender = new PortalChatLogSender { Id = row.SenderID, Name = name, Tag = PlayerTags.Of(tag) },
				Scope = row.Kind == ChatMessageKinds.Match ? row.Scope : null,
				Text = row.Content,
				Translation = row.Translation,
				CreatedAt = DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
				Deleted = row.DeletedAt != null
			};
		}

		// One server-sent event per line, the line holds no line break once written as JSON
		public static string EventOf(PortalChatLogLine line) => "id: " + line.Id.ToString(CultureInfo.InvariantCulture) + "\ndata: " + JsonSerializer.Serialize(line, ApiResults.Json) + "\n\n";
	}

	// Each person translates at most 30 lines in any 60 s window, since every line costs a call to the translator
	internal static class TranslateRateLimiter
	{
		public const int Lines = 30;
		public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

		private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, Queue<DateTime>> s_recent = new();

		public static bool TryConsume(long userID, out long retryAfterMs)
		{
			DateTime now = DateTime.UtcNow;
			Queue<DateTime> recent = s_recent.GetOrAdd(userID, _ => new Queue<DateTime>());
			lock (recent)
			{
				while (recent.Count > 0 && now - recent.Peek() >= Window)
				{
					recent.Dequeue();
				}
				if (recent.Count >= Lines)
				{
					retryAfterMs = Math.Max(1, (long)Math.Ceiling((recent.Peek() + Window - now).TotalMilliseconds));
					return false;
				}
				recent.Enqueue(now);
				retryAfterMs = 0;
				return true;
			}
		}

		internal static void Reset() => s_recent.Clear();
	}
}
