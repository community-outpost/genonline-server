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

		// Streams new lines as server-sent events from the database, so the lines of every service copy reach the stream
		public static async Task StreamAsync(IDbContextFactory<AppDbContext> dbFactory, Database.ModerationActor actor, ChatLogFilter filter, long? afterID, HttpResponse response, TimeProvider time, CancellationToken cancellationToken)
		{
			long start;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
			{
				start = afterID ?? await Database.Chat.LastMessageId(db, cancellationToken);
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { live = true, details = AuditDetails(filter), after_id = start });
			}

			response.ContentType = "text/event-stream";
			response.Headers.CacheControl = "no-cache";
			response.Headers["X-Accel-Buffering"] = "no";
			await response.WriteAsync("id: " + start.ToString(CultureInfo.InvariantCulture) + "\n\n", cancellationToken);
			await response.Body.FlushAsync(cancellationToken);

			Dictionary<long, DateTime> sent = [];
			DateTime end = time.GetUtcNow().UtcDateTime + LiveDuration;
			DateTime quietSince = time.GetUtcNow().UtcDateTime;
			bool first = true;
			while (!cancellationToken.IsCancellationRequested && time.GetUtcNow().UtcDateTime < end)
			{
				DateTime now = time.GetUtcNow().UtcDateTime;
				List<ChatMessage> rows;
				Dictionary<long, (string Name, int Tag)> names;
				await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
				{
					// shortcut: more than LiveBatch lines inside LiveLookBack can hide newer lines until the window passes, page the poll if chat grows that busy
					rows = (await Database.Chat.GetLogAfter(db, filter.Kind, filter.ConversationID, filter.UserID, start, first ? null : now - LiveLookBack, LiveBatch, cancellationToken)).Where(r => !sent.ContainsKey(r.ID)).ToList();
					names = rows.Count == 0 ? [] : await RealtimeHub.NamesAsync(db, rows.Select(r => r.SenderID));
				}
				first = false;
				foreach (ChatMessage row in rows)
				{
					sent[row.ID] = now;
					await response.WriteAsync(EventOf(LineOf(row, names)), cancellationToken);
				}
				if (rows.Count > 0 || now - quietSince >= LiveHeartbeat)
				{
					if (rows.Count == 0)
					{
						await response.WriteAsync(": ping\n\n", cancellationToken);
					}
					await response.Body.FlushAsync(cancellationToken);
					quietSince = now;
				}
				foreach (long old in sent.Where(s => now - s.Value > LiveLookBack * 2).Select(s => s.Key).ToList())
				{
					sent.Remove(old);
				}
				await Task.Delay(LivePoll, time, cancellationToken);
			}
		}

		// The audit row is written before anything is shown, so a failed audit write returns no lines
		public static async Task<PortalChatLogPage> ReadAsync(IDbContextFactory<AppDbContext> dbFactory, Database.ModerationActor actor, ChatLogFilter filter, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatMessage> rows = await Database.Chat.GetLog(db, filter.Kind, filter.ConversationID, filter.UserID, filter.From, filter.To, filter.BeforeID, filter.Limit, cancellationToken);
			await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, AuditDetails(filter));

			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, rows.Select(r => r.SenderID));
			return new PortalChatLogPage { Messages = rows.Select(r => LineOf(r, names)).ToList() };
		}

		// Translates one older public line on a staff request and keeps the translation. The line comes back without one when it is English.
		// The audit row is written before the text leaves, like a read
		// A caller without the chat log permission translates only the lines a report holds as evidence, and only as a person
		public static async Task<(PortalChatLogLine? Line, Failure? Failure)> TranslateAsync(IDbContextFactory<AppDbContext> dbFactory, ChatTranslator? translator, Database.ModerationActor actor, long messageID, CancellationToken cancellationToken = default, bool evidenceOnly = false)
		{
			if (translator == null)
			{
				return (null, Result.Fail(RestCodes.ServiceUnavailable, new { What = "translation" }));
			}
			if (evidenceOnly && (actor.Kind != AuditActorKinds.User || actor.UserID is not > 0))
			{
				return (null, Result.NotFound("message"));
			}
			if (!TranslateRateLimiter.TryConsume(actor.UserID ?? 0, out long retryAfterMs))
			{
				return (null, Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs }));
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			ChatMessage? row = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.ID == messageID, cancellationToken);
			if (row == null || row.Kind is not (ChatMessageKinds.Channel or ChatMessageKinds.Lobby or ChatMessageKinds.Match) || (evidenceOnly && !await IsReportEvidenceAsync(db, messageID, cancellationToken)))
			{
				return (null, Result.NotFound("message"));
			}
			await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { translate = true, message_id = messageID });

			if (row.Translation == null)
			{
				try
				{
					ChatTranslator.TranslatedText? translated = await translator.TranslateNowAsync(row.Content, cancellationToken);
					if (translated != null)
					{
						row.Translation = ChatTranslator.Labelled(translated);
						await Database.Chat.SetTranslation(db, row.ID, row.Translation, cancellationToken);
						StaffWebChat.Translated(row.ID, DateTime.UtcNow);
					}
				}
				catch (Exception ex) when (ChatTranslator.IsFailure(ex) && !cancellationToken.IsCancellationRequested)
				{
					return (null, Result.Fail(RestCodes.ServiceUnavailable, new { What = "translation" }));
				}
			}

			Dictionary<long, (string Name, int Tag)> names = await RealtimeHub.NamesAsync(db, [row.SenderID]);
			return (LineOf(row, names), null);
		}

		// The evidence is a jsonb column, so the pattern only narrows the rows and the parsed ids decide
		private static async Task<bool> IsReportEvidenceAsync(AppDbContext db, long messageID, CancellationToken cancellationToken)
		{
			string pattern = "\"id\": ?" + messageID.ToString(CultureInfo.InvariantCulture) + "[,}]";
			List<PlayerReport> candidates = await db.PlayerReports.FromSql($"SELECT * FROM player_reports WHERE evidence::text ~ {pattern}").AsNoTracking().Take(50).ToListAsync(cancellationToken);
			return candidates.Any(r =>
			{
				Database.Chat.ReportEvidence evidence = Database.Chat.ReadEvidence(r);
				return (evidence.Message != null ? evidence.Before.Append(evidence.Message).Concat(evidence.After) : evidence.Messages.Concat(evidence.MatchMessages)).Any(m => m.ID == messageID);
			});
		}

		public const int RecentScanned = 2000;
		public const int RecentConversations = 40;

		// Every room, and the lobbies and matches that chatted last. Names only and no chat text, so no audit row
		// shortcut: only the lobbies and matches among the newest RecentScanned lobby and match lines are offered, an older one opens from its page or as lobby:<id>
		public static async Task<PortalChatConversations> ConversationsAsync(IDbContextFactory<AppDbContext> dbFactory, LobbyManager? lobbies, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatRoomRow> rooms = await db.ChatRooms.AsNoTracking().OrderBy(r => r.ParentID).ThenBy(r => r.Position).ToListAsync(cancellationToken);
			List<(string Kind, long ID, DateTime LastAt)> recent = await Database.Chat.GetRecentConversations(db, RecentScanned, RecentConversations, cancellationToken);

			List<long> matchIDs = recent.Where(c => c.Kind == ChatMessageKinds.Match).Select(c => c.ID).ToList();
			Dictionary<long, (string Name, string Map, long? Host)> matches = (await db.Matches.AsNoTracking().Where(m => matchIDs.Contains(m.Id))
				.Select(m => new { m.Id, m.Name, m.MapName, m.OwnerUserId }).ToListAsync(cancellationToken)).ToDictionary(m => m.Id, m => (m.Name, m.MapName, m.OwnerUserId));
			// a past lobby keeps no name, only a live one has it
			List<(string Name, string Map, long? Host)> about = recent.Select(c => c.Kind == ChatMessageKinds.Match
				? matches.GetValueOrDefault(c.ID, ("", "", null))
				: lobbies?.GetLobby(c.ID) is Lobby lobby ? (lobby.Name, lobby.MapName, (long?)lobby.Owner) : ("", "", null)).ToList();
			Dictionary<long, (string Name, int Tag)> hosts = await RealtimeHub.NamesAsync(db, about.Where(a => a.Host > 0).Select(a => a.Host!.Value));

			string? Detail((string Name, string Map, long? Host) a)
			{
				string host = a.Host is long id && hosts.TryGetValue(id, out (string Name, int Tag) name) ? "host " + name.Name + (PlayerTags.Of(name.Tag) is string tag ? "#" + tag : "") : "";
				string text = String.Join(" · ", new[] { a.Map, host }.Where(p => p.Length > 0));
				return text.Length > 0 ? text : null;
			}

			return new PortalChatConversations
			{
				Channels = rooms.Select(r => new PortalChatConversation { Conversation = "channel:" + r.ID.ToString(CultureInfo.InvariantCulture), Name = r.Name, Detail = r.Enabled ? null : "disabled" }).ToList(),
				Recent = recent.Select((c, i) => new PortalChatConversation { Conversation = c.Kind + ":" + c.ID.ToString(CultureInfo.InvariantCulture), Name = about[i].Name, Detail = Detail(about[i]), LastAt = c.LastAt }).ToList()
			};
		}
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

	[ApiController]
	[Authorize]
	public sealed class StaffChatLogsController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public StaffChatLogsController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// ?conversation=channel:<id>|lobby:<id>|match:<id>&user_id=&from=&to=&before_id=&limit= (default 50, at most 200), newest first, keyset paged
		// by before_id, where no filter or a player alone spans the channel, lobby and match lines, direct and group messages are never readable and every read writes an audit row
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Reads the chat of public channels, lobbies and matches, newest first.")]
		[ProducesResponseType<PortalChatLogPage>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/chat")]
		public async Task<IActionResult> Read()
		{
			(ChatLogFilter? filter, Failure? failure) = StaffChatLogs.ReadFilter(Text("conversation"), Text("user_id"), Text("from"), Text("to"), Text("before_id"), Text("limit"));
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			return RestResults.Ok(await StaffChatLogs.ReadAsync(m_dbFactory, CallerActors.Of(User), filter!, HttpContext.RequestAborted));
		}

		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Lists the public channels and the lobbies and matches that chatted last, to pick a chat log.")]
		[ProducesResponseType<PortalChatConversations>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/chat/conversations")]
		public async Task<IActionResult> Conversations() =>
			RestResults.Ok(await StaffChatLogs.ConversationsAsync(m_dbFactory, HttpContext.RequestServices.GetService<LobbyManager>(), HttpContext.RequestAborted));

		// The line comes back with its English translation, or without one when it is English already. 503 while translation is off or the translator fails
		// Case reviewers translate the chat lines of a report too
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs, PermissionGroups.Cases)]
		[EndpointSummary("Translates one public chat line to English and keeps the translation.")]
		[EndpointDescription("Without the chat log permission only a line a report holds as evidence is translated, otherwise the answer is 404. Each person may translate 30 lines a minute.")]
		[ProducesResponseType<PortalChatLogLine>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/chat/{id:long}/translate")]
		public async Task<IActionResult> Translate(long id)
		{
			bool full = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.ChatLogs))).Succeeded;
			// anticheat and rule hits hold no chat lines, so only the reports kind opens evidence
			if (!full && !await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.Moderate))
			{
				return RestResults.Fail(Result.NotFound("message"));
			}
			(PortalChatLogLine? line, Failure? failure) = await StaffChatLogs.TranslateAsync(m_dbFactory, ChatTranslator.Current, CallerActors.Of(User), id, HttpContext.RequestAborted, !full);
			return failure != null ? RestResults.Fail(failure.Value) : RestResults.Ok(line!);
		}

		// ?conversation=&user_id=&after_id=, both filters optional, as server-sent events of the new lines oldest first, with one audit row per opened stream
		[AllowSignInCookie]
		[RequirePermission(Permissions.ChatLogs)]
		[EndpointSummary("Streams new chat lines of public channels, lobbies and matches as server-sent events.")]
		[Produces("text/event-stream")]
		[HttpGet("~/api/v1/admin/chat/live")]
		public async Task<IActionResult> Live()
		{
			(ChatLogFilter? filter, Failure? failure) = StaffChatLogs.ReadFilter(Text("conversation"), Text("user_id"), null, null, null, null);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			long? after = null;
			if (Text("after_id") is string afterText)
			{
				if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
				{
					return RestResults.Fail(Result.Invalid("after_id"));
				}
				after = parsed;
			}
			try
			{
				await StaffChatLogs.StreamAsync(m_dbFactory, CallerActors.Of(User), filter!, after, Response, TimeProvider.System, HttpContext.RequestAborted);
			}
			catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
			{
			}
			return new EmptyResult();
		}

		private string? Text(string name) => StaffPlayerActions.First(Request.Query, name) is { Length: > 0 } text ? text : null;
	}
}
