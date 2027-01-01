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
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using GenOnlineService.Rooms;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Globalization;

namespace GenOnlineService.Rest
{
	// Staff reading, following and translating the public chat. Every read of chat text writes an audit row
	public sealed class ChatLogService
	{
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly Names.LiveNames m_liveNames;
		private readonly ChatLogRepository m_logs;
		private readonly ChatRepository m_messages;
		private readonly ReportRepository m_reports;
		private readonly RoomRepository m_rooms;
		private readonly MatchRepository m_matches;
		private readonly ChatTranslation m_translation;
		private readonly LobbyManager? m_lobbies;

		// without a lobby manager a recent lobby is listed without its name
		public ChatLogService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, Names.LiveNames liveNames, ChatLogRepository logs, ChatRepository messages, ReportRepository reports, RoomRepository rooms, MatchRepository matches, ChatTranslation translation, LobbyManager? lobbies = null)
		{
			m_audit = audit;
			m_dbFactory = dbFactory;
			m_liveNames = liveNames;
			m_logs = logs;
			m_messages = messages;
			m_reports = reports;
			m_rooms = rooms;
			m_matches = matches;
			m_translation = translation;
			m_lobbies = lobbies;
		}

		// Null while translation is off
		public ChatTranslator? Translator => m_translation.Translator;

		// The older lines that got a translation lately, which the live streams of the web chat look at again
		// shortcut: kept per service copy, as only one copy serves the portal. Store the time with the line once several do
		private readonly ConcurrentDictionary<long, DateTime> m_translated = new();

		internal void Translated(long messageID, DateTime now)
		{
			m_translated[messageID] = now;
			foreach (long old in m_translated.Where(t => now - t.Value > TimeSpan.FromMinutes(5)).Select(t => t.Key).ToList())
			{
				m_translated.TryRemove(old, out _);
			}
		}

		internal long[] TranslatedSince(DateTime since) => m_translated.Where(t => t.Value >= since).Select(t => t.Key).ToArray();

		// Streams new lines as server-sent events from the database, so the lines of every service copy reach the stream
		public async Task StreamAsync(Database.ModerationActor actor, ChatLogFilter filter, long? afterID, HttpResponse response, TimeProvider time, CancellationToken cancellationToken)
		{
			long start;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken))
			{
				start = afterID ?? await m_logs.LastMessageId(db, cancellationToken);
				await m_audit.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { live = true, details = StaffChatLogs.AuditDetails(filter), after_id = start });
			}

			response.ContentType = "text/event-stream";
			response.Headers.CacheControl = "no-cache";
			response.Headers["X-Accel-Buffering"] = "no";
			await response.WriteAsync("id: " + start.ToString(CultureInfo.InvariantCulture) + "\n\n", cancellationToken);
			await response.Body.FlushAsync(cancellationToken);

			Dictionary<long, DateTime> sent = [];
			DateTime end = time.GetUtcNow().UtcDateTime + StaffChatLogs.LiveDuration;
			DateTime quietSince = time.GetUtcNow().UtcDateTime;
			bool first = true;
			while (!cancellationToken.IsCancellationRequested && time.GetUtcNow().UtcDateTime < end)
			{
				DateTime now = time.GetUtcNow().UtcDateTime;
				List<ChatMessage> rows;
				Dictionary<long, (string Name, int Tag)> names;
				await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken))
				{
					// shortcut: more than LiveBatch lines inside LiveLookBack can hide newer lines until the window passes, page the poll if chat grows that busy
					rows = (await m_logs.GetLogAfter(db, filter.Kind, filter.ConversationID, filter.UserID, start, first ? null : now - StaffChatLogs.LiveLookBack, StaffChatLogs.LiveBatch, cancellationToken)).Where(r => !sent.ContainsKey(r.ID)).ToList();
					names = rows.Count == 0 ? [] : await m_liveNames.OfAsync(db, rows.Select(r => r.SenderID));
				}
				first = false;
				foreach (ChatMessage row in rows)
				{
					sent[row.ID] = now;
					await response.WriteAsync(StaffChatLogs.EventOf(StaffChatLogs.LineOf(row, names)), cancellationToken);
				}
				if (rows.Count > 0 || now - quietSince >= StaffChatLogs.LiveHeartbeat)
				{
					if (rows.Count == 0)
					{
						await response.WriteAsync(": ping\n\n", cancellationToken);
					}
					await response.Body.FlushAsync(cancellationToken);
					quietSince = now;
				}
				foreach (long old in sent.Where(s => now - s.Value > StaffChatLogs.LiveLookBack * 2).Select(s => s.Key).ToList())
				{
					sent.Remove(old);
				}
				await Task.Delay(StaffChatLogs.LivePoll, time, cancellationToken);
			}
		}

		// The audit row is written before anything is shown, so a failed audit write returns no lines
		public async Task<PortalChatLogPage> ReadAsync(Database.ModerationActor actor, ChatLogFilter filter, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatMessage> rows = await m_logs.GetLog(db, filter.Kind, filter.ConversationID, filter.UserID, filter.From, filter.To, filter.BeforeID, filter.Limit, cancellationToken);
			await m_audit.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, StaffChatLogs.AuditDetails(filter));

			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, rows.Select(r => r.SenderID));
			return new PortalChatLogPage { Messages = rows.Select(r => StaffChatLogs.LineOf(r, names)).ToList() };
		}

		// Translates one older public line on a staff request and keeps the translation. The line comes back without one when it is English.
		// The audit row is written before the text leaves, like a read
		// A caller without the chat log permission translates only the lines a report holds as evidence, and only as a person
		public async Task<(PortalChatLogLine? Line, Failure? Failure)> TranslateAsync(Database.ModerationActor actor, long messageID, CancellationToken cancellationToken = default, bool evidenceOnly = false)
		{
			if (Translator is not ChatTranslator translator)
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
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			ChatMessage? row = await m_messages.GetMessage(db, messageID, cancellationToken);
			if (row == null || row.Kind is not (ChatMessageKinds.Channel or ChatMessageKinds.Lobby or ChatMessageKinds.Match) || (evidenceOnly && !await IsReportEvidenceAsync(db, messageID, cancellationToken)))
			{
				return (null, Result.NotFound("message"));
			}
			await m_audit.AddAuditEntry(db, actor, ModerationActions.ChatLogView, AuditTargetKinds.Investigation, null, null, new { translate = true, message_id = messageID });

			if (row.Translation == null)
			{
				try
				{
					ChatTranslator.TranslatedText? translated = await translator.TranslateNowAsync(row.Content, cancellationToken);
					if (translated != null)
					{
						row.Translation = ChatTranslator.Labelled(translated);
						await m_messages.SetTranslation(db, row.ID, row.Translation, cancellationToken);
						Translated(row.ID, DateTime.UtcNow);
					}
				}
				catch (Exception ex) when (ChatTranslator.IsFailure(ex) && !cancellationToken.IsCancellationRequested)
				{
					return (null, Result.Fail(RestCodes.ServiceUnavailable, new { What = "translation" }));
				}
			}

			Dictionary<long, (string Name, int Tag)> names = await m_liveNames.OfAsync(db, [row.SenderID]);
			return (StaffChatLogs.LineOf(row, names), null);
		}

		// The evidence is a jsonb column, so the pattern only narrows the rows and the parsed ids decide
		private async Task<bool> IsReportEvidenceAsync(AppDbContext db, long messageID, CancellationToken cancellationToken)
		{
			string pattern = "\"id\": ?" + messageID.ToString(CultureInfo.InvariantCulture) + "[,}]";
			List<PlayerReport> candidates = await m_reports.ReportsWithEvidenceMatching(db, pattern, 50, cancellationToken);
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
		public async Task<PortalChatConversations> ConversationsAsync(CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			List<ChatRoomRow> rooms = await m_rooms.InOrderAsync(db, cancellationToken);
			List<(string Kind, long ID, DateTime LastAt)> recent = await m_logs.GetRecentConversations(db, RecentScanned, RecentConversations, cancellationToken);

			List<long> matchIDs = recent.Where(c => c.Kind == ChatMessageKinds.Match).Select(c => c.ID).ToList();
			Dictionary<long, (string Name, string Map, long? Host)> matches = await m_matches.SummariesOf(db, matchIDs, cancellationToken);
			// a past lobby keeps no name, only a live one has it
			List<(string Name, string Map, long? Host)> about = recent.Select(c => c.Kind == ChatMessageKinds.Match
				? matches.GetValueOrDefault(c.ID, ("", "", null))
				: m_lobbies?.GetLobby(c.ID) is Lobby lobby ? (lobby.Name, lobby.MapName, (long?)lobby.Owner) : ("", "", null)).ToList();
			Dictionary<long, (string Name, int Tag)> hosts = await m_liveNames.OfAsync(db, about.Where(a => a.Host > 0).Select(a => a.Host!.Value));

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
}
