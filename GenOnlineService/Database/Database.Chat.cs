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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text.Json;
using System.Text.Json.Serialization;

public static class ChatMessageKinds
{
	public const string Channel = "channel";
	public const string Lobby = "lobby";
	public const string Direct = "direct";
	public const string Group = "group";
	public const string Match = "match";
}

public static class ChatMessageScopes
{
	public const string Everyone = "everyone";
	public const string Allies = "allies";
	public const string Self = "self";

	public static readonly IReadOnlyList<string> All = [Everyone, Allies, Self];
}

public static class ChatMessageTypes
{
	public const string Chat = "chat";
	public const string Action = "action";
	public const string Announcement = "announcement";
}

public static class PlayerReportStatuses
{
	public const string Open = "open";
	public const string Actioned = "actioned";
	public const string Dismissed = "dismissed";
}

// Stored as sent without encryption, who deleted a message and why live in audit_log
public class ChatMessage
{
	public Int64 ID { get; set; }
	public string Kind { get; set; } = String.Empty;

	public Int64? ChannelID { get; set; }

	// lobby messages only; the match id stays null until the game starts
	public Int64? LobbyID { get; set; }

	// set on lobby lines written after the match started and on every match line
	public Int64? MatchID { get; set; }

	// match lines only: the scope the player chose in game and the user ids the line was addressed to (EncodeMentions form), null for none
	public string? Scope { get; set; }
	public string? Recipients { get; set; }

	public Int64 SenderID { get; set; }

	public Int64? RecipientID { get; set; }

	// group messages only; the group row may be gone while messages wait for the retention purge
	public Int64? GroupID { get; set; }

	public string Type { get; set; } = String.Empty;
	public string Content { get; set; } = String.Empty;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;

	// set on staff deletion; history shows a tombstone
	public DateTime? DeletedAt { get; set; }

	// user ids in order, comma separated (EncodeMentions); null for none
	public string? Mentions { get; set; }

	// The English text of a line in another language, null until ChatTranslator fills it
	public string? Translation { get; set; }
}

public class ChatGroup
{
	public Int64 ID { get; set; }

	public string? Name { get; set; }

	// The member of rank owner; a staff group has none and keeps the id of its creator, or 0 when seeded
	public Int64 OwnerID { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;

	public GroupKind Kind { get; set; } = GroupKind.Chat;

	// Clans only: the tag as typed, and the look-alike key it is unique by
	public string? Tag { get; set; }
	public string? TagKey { get; set; }
	public string? Description { get; set; }

	// Null uses the default of the kind
	public int? MemberLimit { get; set; }
}

public class ChatGroupMember
{
	public Int64 ID { get; set; }
	public Int64 GroupID { get; set; }
	public Int64 UserID { get; set; }
	public DateTime JoinedAt { get; set; } = DateTime.UnixEpoch;

	public GroupRank Rank { get; set; } = GroupRank.Member;

	// True on clan rows only, unique with the user, so a player is in one clan at a time. NULLs never collide.
	public bool? ClanSlot { get; set; }
}

// The last message a user has read in one conversation, keyed by the wire channel id (dm:<user_id>, channel:<id>, group:<id>)
public class ChatReadMarker
{
	public Int64 UserID { get; set; }
	public string Conversation { get; set; } = String.Empty;
	public Int64 LastReadMessageID { get; set; }
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

// Evidence outlives the purged messages until the report is resolved.
public class PlayerReport
{
	public Int64 ID { get; set; }
	public Int64 ReporterID { get; set; }

	public Int64 ReportedUserID { get; set; }

	public Int64? MessageID { get; set; }

	public string? Reason { get; set; }

	// message report: {message, before, after, after_filled_at}; the retention purge fills "after" just before the message expires
	// player report: {messages, match_messages}, up to 10 of the player's latest messages the reporter could see and, with a match, up to 10 of their lines of it
	public string Evidence { get; set; } = "{}";

	public string Category { get; set; } = PlayerReportCategories.Chat;

	public Int64? MatchID { get; set; }
	public Int64? LobbyID { get; set; }

	public string Status { get; set; } = PlayerReportStatuses.Open;
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;

	// Whatever resolves a report sets resolved_at too, the purge counts from it
	public DateTime? ResolvedAt { get; set; }
	public string? ResolvedByKind { get; set; }
	public Int64? ResolvedByID { get; set; }
	public string? ResolutionNote { get; set; }

	// The moderation case that decided it, null while open and for reports resolved before cases existed
	public Int64? CaseID { get; set; }
}

// a message report is always chat
public static class PlayerReportCategories
{
	public const string Chat = "chat";
	public const string Cheating = "cheating";
	public const string Griefing = "griefing";
	public const string Name = "name";
	public const string Harassment = "harassment";
	public const string Other = "other";

	public static readonly IReadOnlyList<string> All = [Chat, Cheating, Griefing, Name, Harassment, Other];
}

public class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
	public void Configure(EntityTypeBuilder<ChatMessage> builder)
	{
		builder.ToTable("chat_messages");

		builder.HasKey(e => e.ID);

		builder.HasIndex(e => new { e.Kind, e.ChannelID, e.ID }).HasDatabaseName("ix_chat_messages_channel");

		builder.HasIndex(e => new { e.LobbyID, e.ID }).HasDatabaseName("ix_chat_messages_lobby");

		builder.HasIndex(e => new { e.MatchID, e.ID }).HasDatabaseName("ix_chat_messages_match");

		builder.HasIndex(e => new { e.SenderID, e.RecipientID, e.ID }).HasDatabaseName("ix_chat_messages_sender_recipient");
		builder.HasIndex(e => new { e.RecipientID, e.SenderID, e.ID }).HasDatabaseName("ix_chat_messages_recipient_sender");

		builder.HasIndex(e => new { e.GroupID, e.ID }).HasDatabaseName("ix_chat_messages_group");

		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_chat_messages_created_at");

		// The live staff chat looks for fresh removals every second, however old the line is
		builder.HasIndex(e => e.DeletedAt).HasDatabaseName("ix_chat_messages_deleted_at").HasFilter("deleted_at IS NOT NULL");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(16);
		builder.Property(e => e.ChannelID).HasColumnName("channel_id");
		builder.Property(e => e.LobbyID).HasColumnName("lobby_id");
		builder.Property(e => e.MatchID).HasColumnName("match_id");
		builder.Property(e => e.Scope).HasColumnName("scope").HasMaxLength(16);
		builder.Property(e => e.Recipients).HasColumnName("recipients").HasMaxLength(Database.Chat.MaximumMentionsLength);
		builder.Property(e => e.SenderID).HasColumnName("sender_id");
		builder.Property(e => e.RecipientID).HasColumnName("recipient_id");
		builder.Property(e => e.GroupID).HasColumnName("group_id");
		builder.Property(e => e.Type).HasColumnName("type").HasMaxLength(16);
		builder.Property(e => e.Content).HasColumnName("content").HasMaxLength(Database.Chat.MaximumContentLength);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.DeletedAt).HasColumnName("deleted_at");
		builder.Property(e => e.Mentions).HasColumnName("mentions").HasMaxLength(Database.Chat.MaximumMentionsLength);
		builder.Property(e => e.Translation).HasColumnName("translation").HasMaxLength(Database.Chat.MaximumTranslationLength);
	}
}

public class ChatGroupConfiguration : IEntityTypeConfiguration<ChatGroup>
{
	public void Configure(EntityTypeBuilder<ChatGroup> builder)
	{
		builder.ToTable("chat_groups");

		builder.HasKey(e => e.ID);

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(Database.Chat.MaximumGroupNameLength);
		builder.Property(e => e.OwnerID).HasColumnName("owner_id");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.Kind).HasColumnName("kind").HasConversion<short>().HasDefaultValue(GroupKind.Chat);
		builder.Property(e => e.Tag).HasColumnName("tag").HasMaxLength(Database.GroupStore.TagMaxLength);
		builder.Property(e => e.TagKey).HasColumnName("tag_key").HasMaxLength(Database.GroupStore.TagKeyMaxLength);
		builder.Property(e => e.Description).HasColumnName("description").HasMaxLength(Database.GroupStore.DescriptionMaxLength);
		builder.Property(e => e.MemberLimit).HasColumnName("member_limit");

		// NULL keys never collide, so this covers clans only
		builder.HasIndex(e => e.TagKey).IsUnique().HasDatabaseName("ux_chat_groups_tag_key");
	}
}

public class ChatGroupMemberConfiguration : IEntityTypeConfiguration<ChatGroupMember>
{
	public void Configure(EntityTypeBuilder<ChatGroupMember> builder)
	{
		builder.ToTable("chat_group_members");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.GroupID, e.UserID }).IsUnique().HasDatabaseName("ux_chat_group_members_group_user");
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_chat_group_members_user_id");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.GroupID).HasColumnName("group_id");
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.JoinedAt).HasColumnName("joined_at");
		builder.Property(e => e.Rank).HasColumnName("rank").HasConversion<short>().HasDefaultValue(GroupRank.Member);
		builder.Property(e => e.ClanSlot).HasColumnName("clan_slot");

		builder.HasIndex(e => new { e.UserID, e.ClanSlot }).IsUnique().HasDatabaseName("ux_chat_group_members_user_clan_slot");
	}
}

public class ChatReadMarkerConfiguration : IEntityTypeConfiguration<ChatReadMarker>
{
	public void Configure(EntityTypeBuilder<ChatReadMarker> builder)
	{
		builder.ToTable("chat_read_markers");

		builder.HasKey(e => new { e.UserID, e.Conversation });
		builder.HasIndex(e => e.UpdatedAt).HasDatabaseName("ix_chat_read_markers_updated_at");

		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Conversation).HasColumnName("conversation").HasMaxLength(Database.Chat.MaximumConversationLength);
		builder.Property(e => e.LastReadMessageID).HasColumnName("last_read_message_id");
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
	}
}

public class PlayerReportConfiguration : IEntityTypeConfiguration<PlayerReport>
{
	public void Configure(EntityTypeBuilder<PlayerReport> builder)
	{
		builder.ToTable("player_reports");

		builder.HasKey(e => e.ID);

		// NULL message ids never collide, so this covers message reports only
		builder.HasIndex(e => new { e.ReporterID, e.MessageID }).IsUnique().HasDatabaseName("ux_player_reports_reporter_message");
		builder.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_player_reports_status_created_at");
		builder.HasIndex(e => new { e.ReportedUserID, e.CreatedAt }).HasDatabaseName("ix_player_reports_reported_user_created_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.ReporterID).HasColumnName("reporter_id");
		builder.Property(e => e.ReportedUserID).HasColumnName("reported_user_id");
		builder.Property(e => e.MessageID).HasColumnName("message_id");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(Database.Chat.MaximumReasonLength);
		builder.Property(e => e.Evidence).HasColumnName("evidence");
		builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.ResolvedAt).HasColumnName("resolved_at");
		builder.Property(e => e.ResolvedByKind).HasColumnName("resolved_by_kind").HasMaxLength(16);
		builder.Property(e => e.ResolvedByID).HasColumnName("resolved_by_id");
		builder.Property(e => e.ResolutionNote).HasColumnName("resolution_note").HasMaxLength(Database.Chat.MaximumReasonLength);
		builder.Property(e => e.Category).HasColumnName("category").HasMaxLength(16);
		builder.Property(e => e.MatchID).HasColumnName("match_id");
		builder.Property(e => e.LobbyID).HasColumnName("lobby_id");
		builder.Property(e => e.CaseID).HasColumnName("case_id");
		builder.HasIndex(e => e.CaseID).HasDatabaseName("ix_player_reports_case");
		builder.HasIndex(e => e.MatchID).HasDatabaseName("ix_player_reports_match");
	}
}

namespace Database
{
	// oldest first
	public sealed record ChatPage(List<ChatMessage> Messages, bool HasMore);

	public sealed record DirectConversation(long OtherUserID, int Unread, ChatMessage Last);

	// Ranks and Roles are filled by the readers of the group; a group built without them has plain members and no linked roles
	public sealed record GroupInfo(ChatGroup Group, List<long> MemberIDs, Dictionary<long, GroupRank>? Ranks = null, List<string>? Roles = null)
	{
		public GroupRank RankOf(long userId) => Ranks != null && Ranks.TryGetValue(userId, out GroupRank rank) ? rank : GroupRank.Member;

		public IReadOnlyList<long> OfficerIDs => MemberIDs.Where(id => RankOf(id) == GroupRank.Officer).ToList();

		public IReadOnlyList<string> LinkedRoles => Roles ?? [];
	}

	// Last is null while the group has no message the user may see
	public sealed record GroupConversation(long GroupID, int Unread, ChatMessage? Last);

	// Remaining is null when the last member left and the group is gone
	public sealed record GroupLeaveResult(bool WasMember, GroupInfo? Remaining);

	// AlreadyDeleted: it was a tombstone before the call
	public sealed record ChatTombstone(ChatMessage? Message, bool AlreadyDeleted);

	public enum ReportResult
	{
		Created,
		Duplicate
	}

	public sealed record ChatPurgeCounts(int Messages, int ReadMarkers, int Reports, int ConnectionReports, int Invites = 0, int MatchEvents = 0, int Feedback = 0);

	// Block filtering stays with the caller; the queries only take ids to leave out.
	public static class Chat
	{
		public static Task<List<ChatRoomRow>> RoomsInOrder(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.ChatRooms.AsNoTracking().OrderBy(r => r.ParentID).ThenBy(r => r.Position).ToListAsync(cancellationToken);

		public static Task<bool> RoomExists(AppDbContext db, long roomID) => db.ChatRooms.AnyAsync(r => r.ID == roomID);

		// the stored translation of each line that has one
		public static async Task<Dictionary<long, string>> TranslationsOf(AppDbContext db, IReadOnlyCollection<long> messageIDs, CancellationToken cancellationToken = default) =>
			messageIDs.Count == 0 ? [] : (await db.ChatMessages.AsNoTracking().Where(m => messageIDs.Contains(m.ID) && m.Translation != null)
				.Select(m => new { m.ID, Text = m.Translation! }).ToListAsync(cancellationToken)).ToDictionary(m => m.ID, m => m.Text);

		// shortcut: the queries live on ChatRepository and ReportRepository; these forward to one shared instance of each for the callers that do
		// not take them by constructor yet (the staff web chat, chat sending, match chat, translations, chat logs, the purge, the moderation commands), deleted per caller, gone by phase 11
		private static readonly ChatRepository s_messages = new();
		private static readonly ReportRepository s_reports = new();

		public static Task<ChatMessage> InsertMatchMessage(AppDbContext db, long matchId, long? lobbyId, long senderId, string content, string scope, IReadOnlyList<long> recipients, CancellationToken cancellationToken = default) => s_messages.InsertMatchMessage(db, matchId, lobbyId, senderId, content, scope, recipients, cancellationToken);

		public static Task<ChatMessage?> GetMessage(AppDbContext db, long messageId, CancellationToken cancellationToken = default) => s_messages.GetMessage(db, messageId, cancellationToken);

		public static Task<int> SetTranslation(AppDbContext db, long messageId, string translation, CancellationToken cancellationToken = default) => s_messages.SetTranslation(db, messageId, translation, cancellationToken);

		public static Task<ChatMessage> InsertChannelMessage(AppDbContext db, long channelId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default) => s_messages.InsertChannelMessage(db, channelId, senderId, type, content, mentions, cancellationToken);

		public static Task<ChatMessage> InsertDirectMessage(AppDbContext db, long senderId, long recipientId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default) => s_messages.InsertDirectMessage(db, senderId, recipientId, type, content, mentions, cancellationToken);

		public static Task<ChatMessage> InsertGroupMessage(AppDbContext db, long groupId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default) => s_messages.InsertGroupMessage(db, groupId, senderId, type, content, mentions, cancellationToken);

		public static Task<ChatMessage> InsertLobbyMessage(AppDbContext db, long lobbyId, long? matchId, long senderId, string type, string content, IReadOnlyList<long>? mentions = null, CancellationToken cancellationToken = default) => s_messages.InsertLobbyMessage(db, lobbyId, matchId, senderId, type, content, mentions, cancellationToken);

		public static Task<ChatPage> GetChannelHistory(AppDbContext db, long channelId, long? beforeId, int limit, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default) => s_messages.GetChannelHistory(db, channelId, beforeId, limit, excludeSenderIds, cancellationToken);

		public static Task<ChatPage> GetDirectHistory(AppDbContext db, long userId, long otherUserId, long? beforeId, int limit, CancellationToken cancellationToken = default) => s_messages.GetDirectHistory(db, userId, otherUserId, beforeId, limit, cancellationToken);

		public static Task<ChatPage> GetGroupHistory(AppDbContext db, long groupId, long? beforeId, int limit, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default) => s_messages.GetGroupHistory(db, groupId, beforeId, limit, excludeSenderIds, cancellationToken);

		public static Task<List<GroupConversation>> GetGroupConversations(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default) => s_messages.GetGroupConversations(db, userId, groupIds, excludeSenderIds, cancellationToken);

		public static Task<Dictionary<long, int>> GetUnreadDirect(AppDbContext db, long userId, long[]? senders = null, CancellationToken cancellationToken = default) => s_messages.GetUnreadDirect(db, userId, senders, cancellationToken);

		public static Task<Dictionary<long, int>> GetUnreadGroups(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, IReadOnlyCollection<long>? excludeSenderIds = null, CancellationToken cancellationToken = default) => s_messages.GetUnreadGroups(db, userId, groupIds, excludeSenderIds, cancellationToken);

		public static Task<long[]> GetStaffGroupIdsOf(AppDbContext db, long userId, IReadOnlyCollection<string> userRoles, CancellationToken cancellationToken = default) => s_messages.GetStaffGroupIdsOf(db, userId, userRoles, cancellationToken);

		public static Task<bool> HasDirectMessage(AppDbContext db, long senderId, long recipientId, CancellationToken cancellationToken = default) => s_messages.HasDirectMessage(db, senderId, recipientId, cancellationToken);

		public static Task<bool> SetReadMarker(AppDbContext db, long userId, string conversation, long messageId, CancellationToken cancellationToken = default) => s_messages.SetReadMarker(db, userId, conversation, messageId, cancellationToken);

		public static Task<List<ChatMessage>> GetMessagesAfter(AppDbContext db, ChatMessage message, CancellationToken cancellationToken = default) => s_messages.GetMessagesAfter(db, message, cancellationToken);

		public static Task<List<PlayerReport>> ReportsWithEvidenceMatching(AppDbContext db, string pattern, int take, CancellationToken cancellationToken = default) => s_reports.ReportsWithEvidenceMatching(db, pattern, take, cancellationToken);

		public static Task<List<PlayerReport>> GetReports(AppDbContext db, string? status, int limit, CancellationToken cancellationToken = default) => s_reports.GetReports(db, status, limit, cancellationToken);

		public static Task<PlayerReport?> GetReport(AppDbContext db, long reportId, CancellationToken cancellationToken = default) => s_reports.GetReport(db, reportId, cancellationToken);

		public static Task<bool> ResolveReport(AppDbContext db, long reportId, string status, string? note, string actorKind, long? actorId, CancellationToken cancellationToken = default) => s_reports.ResolveReport(db, reportId, status, note, actorKind, actorId, cancellationToken);

		public const int MaximumContentLength = 512;

		// A translation can run longer than the line it translates
		public const int MaximumTranslationLength = 1024;
		public const int MaximumReasonLength = 512;
		public const int MaximumConversationLength = 64;
		public const int SnapshotContextMessages = 10;
		public const int MaximumPageSize = 100;
		public const int MaximumGroupNameLength = 32;

		// Ten ids of up to 19 digits and their commas
		public const int MaximumMentionsLength = 256;

		// Every stored message and tombstone is kept 30 days, resolved reports 30 days after resolving
		public static readonly TimeSpan MessageRetention = TimeSpan.FromDays(30);
		public static readonly TimeSpan ResolvedReportRetention = TimeSpan.FromDays(30);

		public const string DirectConversationPrefix = "dm:";
		public const string ChannelConversationPrefix = "channel:";
		public const string GroupConversationPrefix = "group:";
		public const string MatchConversationPrefix = "match:";

		public static string DirectConversationKey(long otherUserId) => DirectConversationPrefix + otherUserId;
		public static string ChannelConversationKey(long channelId) => ChannelConversationPrefix + channelId;
		public static string GroupConversationKey(long groupId) => GroupConversationPrefix + groupId;
		public static string MatchConversationKey(long matchId) => MatchConversationPrefix + matchId;

		// "42,7" for the ids in order, null for none so a message without mentions is stored as before
		public static string? EncodeMentions(IReadOnlyList<long>? mentions)
		{
			return mentions == null || mentions.Count == 0 ? null : String.Join(',', mentions.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
		}

		public static long[] DecodeMentions(string? mentions)
		{
			if (String.IsNullOrEmpty(mentions))
			{
				return [];
			}
			return mentions.Split(',').Select(id => Int64.Parse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
		}

		// The purge fills in the messages after it, before the reported message goes
		internal static string MessageEvidenceJson(ChatMessage message, IReadOnlyList<ChatMessage> before)
		{
			return JsonSerializer.Serialize(new ChatReportSnapshot(ToSnapshot(message), before.Select(ToSnapshot).ToList(), new List<ChatSnapshotMessage>(), null), s_snapshotJson);
		}

		// match_messages is left out without match lines, so the stored shape of other reports stays as it was
		internal static string PlayerEvidenceJson(IReadOnlyList<ChatMessage> evidence, IReadOnlyList<ChatMessage> matchLines)
		{
			return JsonSerializer.Serialize(new PlayerEvidence(evidence.Select(ToSnapshot).ToList(), matchLines.Count == 0 ? null : matchLines.Select(ToSnapshot).ToList()), s_snapshotJson);
		}

		// The lines staff read, newest first with the deleted ones: one public conversation (kind and id), its lines of one sender, or
		// every channel, lobby and match line of one sender, never direct or group lines
		public static async Task<List<ChatMessage>> GetLog(AppDbContext db, string? kind, long? conversationId, long? senderId, DateTime? from, DateTime? to, long? beforeId, int limit, CancellationToken cancellationToken = default)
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
		public static async Task<List<(string Kind, long ID, DateTime LastAt)>> GetRecentConversations(AppDbContext db, int scanned, int limit, CancellationToken cancellationToken = default)
		{
			var lines = await db.ChatMessages.AsNoTracking().Where(m => m.Kind == ChatMessageKinds.Lobby || m.Kind == ChatMessageKinds.Match).OrderByDescending(m => m.ID).Take(scanned)
				.Select(m => new { m.Kind, m.LobbyID, m.MatchID, m.CreatedAt }).ToListAsync(cancellationToken);
			return lines.Select(m => (m.Kind, ID: (m.Kind == ChatMessageKinds.Lobby ? m.LobbyID : m.MatchID) ?? 0, LastAt: DateTime.SpecifyKind(m.CreatedAt, DateTimeKind.Utc)))
				.DistinctBy(c => (c.Kind, c.ID)).Take(limit).ToList();
		}

		// Oldest first, for the live log: the lines after afterId, and with since only the lines written from then on
		public static async Task<List<ChatMessage>> GetLogAfter(AppDbContext db, string? kind, long? conversationId, long? senderId, long afterId, DateTime? since, int limit, CancellationToken cancellationToken = default)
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
		public static async Task<List<ChatMessage>> GetStaffFeedAfter(AppDbContext db, long userId, IReadOnlyCollection<long> groupIds, bool games, long afterId, DateTime? since, int limit, long pageAfter = 0, IReadOnlyCollection<long>? translated = null, CancellationToken cancellationToken = default)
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

		public static async Task<long> LastMessageId(AppDbContext db, CancellationToken cancellationToken = default) =>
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

		public static bool SnapshotAfterPending(string snapshot)
		{
			ChatReportSnapshot? parsed = ParseSnapshot(snapshot);
			return parsed != null && parsed.AfterFilledAt == null;
		}

		// Open reports are never purged.
		public static async Task<ChatPurgeCounts> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime messageCutoff = utcNow - MessageRetention;
			DateTime reportCutoff = utcNow - ResolvedReportRetention;

			await FillReportsAfter(db, messageCutoff, utcNow, cancellationToken);

			int messages = await db.ChatMessages.Where(m => m.CreatedAt < messageCutoff).ExecuteDeleteAsync(cancellationToken);

			// A marker untouched for the retention period only points at purged messages
			int markers = await db.ChatReadMarkers.Where(r => r.UpdatedAt < messageCutoff).ExecuteDeleteAsync(cancellationToken);

			int reports = await db.PlayerReports
				.Where(r => r.Status != PlayerReportStatuses.Open && r.ResolvedAt != null && r.ResolvedAt < reportCutoff)
				.ExecuteDeleteAsync(cancellationToken);

			int connectionReports = await ConnectionReports.PurgeExpired(db, utcNow, cancellationToken);

			int invites = await GroupStore.PurgeExpiredInvites(db, utcNow, cancellationToken);

			int matchEvents = await MatchEvents.PurgeExpired(db, utcNow, cancellationToken);

			int feedback = await Feedback.PurgeExpired(db, utcNow, cancellationToken);

			return new ChatPurgeCounts(messages, markers, reports, connectionReports, invites, matchEvents, feedback);
		}

		// Account deletion removes rows instead of anonymising: sent messages, read markers, resolved reports filed, group memberships and connection reports
		// Open reports keep their evidence until resolved, then the normal purge removes them
		// A group the user owned passes to its oldest officer or member, a group the user was alone in is deleted, and invites to and from the user go
		public static async Task<int> DeleteUserData(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			string conversationWithUser = DirectConversationKey(userId);

			// joins the caller's transaction (account erasure), else runs in its own
			await using var transaction = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;

			int removed = await db.ChatMessages.Where(m => m.SenderID == userId).ExecuteDeleteAsync(cancellationToken);
			removed += await db.ChatReadMarkers.Where(r => r.UserID == userId || r.Conversation == conversationWithUser).ExecuteDeleteAsync(cancellationToken);
			removed += await db.PlayerReports.Where(r => r.ReporterID == userId && r.Status != PlayerReportStatuses.Open).ExecuteDeleteAsync(cancellationToken);
			removed += await ConnectionReports.DeleteUserData(db, userId, cancellationToken);
			removed += await MatchEvents.DeleteUserData(db, userId, cancellationToken);
			removed += await Feedback.DeleteUserData(db, userId, cancellationToken);
			removed += await db.ChatGroupInvites.Where(i => i.UserID == userId || i.InvitedBy == userId).ExecuteDeleteAsync(cancellationToken);

			List<long> groups = await db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userId).Select(m => m.GroupID).ToListAsync(cancellationToken);
			foreach (long groupId in groups)
			{
				if ((await LeaveGroupCore(db, groupId, userId, cancellationToken)).WasMember)
				{
					removed++;
				}
			}

			if (transaction != null)
			{
				await transaction.CommitAsync(cancellationToken);
			}
			return removed;
		}

		public static async Task<GroupInfo> CreateGroup(AppDbContext db, long ownerId, string? name, IReadOnlyList<long> memberIds, CancellationToken cancellationToken = default)
		{
			if (name != null && (name.Length == 0 || name.Length > MaximumGroupNameLength))
			{
				throw new ArgumentOutOfRangeException(nameof(name));
			}

			DateTime now = TruncateToMicroseconds(DateTime.UtcNow);
			List<long> members = new() { ownerId };
			members.AddRange(memberIds.Where(id => id != ownerId).Distinct());

			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			ChatGroup group = new() { Name = name, OwnerID = ownerId, CreatedAt = now };
			try
			{
				db.ChatGroups.Add(group);
				await db.SaveChangesAsync(cancellationToken);

				// one save per member keeps the ids in join order
				foreach (long userId in members)
				{
					db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = group.ID, UserID = userId, JoinedAt = now, Rank = userId == ownerId ? GroupRank.Owner : GroupRank.Member });
					await db.SaveChangesAsync(cancellationToken);
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			await transaction.CommitAsync(cancellationToken);
			return new GroupInfo(group, members, members.ToDictionary(id => id, id => id == ownerId ? GroupRank.Owner : GroupRank.Member));
		}

		public static async Task<GroupInfo?> GetGroup(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			ChatGroup? group = await db.ChatGroups.AsNoTracking().FirstOrDefaultAsync(g => g.ID == groupId, cancellationToken);
			if (group == null)
			{
				return null;
			}

			var members = await db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == groupId).OrderBy(m => m.ID).Select(m => new { m.UserID, m.Rank }).ToListAsync(cancellationToken);
			List<string> roles = await db.ChatGroupRoles.AsNoTracking().Where(r => r.GroupID == groupId).OrderBy(r => r.Role).Select(r => r.Role).ToListAsync(cancellationToken);
			return new GroupInfo(group, members.Select(m => m.UserID).ToList(), members.ToDictionary(m => m.UserID, m => m.Rank), roles);
		}

		// The groups the user is a member of, then the staff groups whose linked roles the user holds
		public static async Task<List<GroupInfo>> GetGroupsOf(AppDbContext db, long userId, IReadOnlyCollection<string>? userRoles = null, CancellationToken cancellationToken = default)
		{
			List<long> groupIds = await db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userId).OrderBy(m => m.ID).Select(m => m.GroupID).ToListAsync(cancellationToken);
			if (userRoles is { Count: > 0 })
			{
				string[] roles = userRoles.ToArray();
				List<long> viaRoles = await db.ChatGroupRoles.AsNoTracking().Where(r => roles.Contains(r.Role)).Select(r => r.GroupID).Distinct().OrderBy(id => id).ToListAsync(cancellationToken);
				groupIds.AddRange(viaRoles.Where(id => !groupIds.Contains(id)));
			}
			if (groupIds.Count == 0)
			{
				return new List<GroupInfo>();
			}

			Dictionary<long, ChatGroup> groups = await db.ChatGroups.AsNoTracking().Where(g => groupIds.Contains(g.ID)).ToDictionaryAsync(g => g.ID, cancellationToken);
			var members = await db.ChatGroupMembers.AsNoTracking().Where(m => groupIds.Contains(m.GroupID)).OrderBy(m => m.ID).Select(m => new { m.GroupID, m.UserID, m.Rank }).ToListAsync(cancellationToken);
			ILookup<long, string> rolesByGroup = (await db.ChatGroupRoles.AsNoTracking().Where(r => groupIds.Contains(r.GroupID)).OrderBy(r => r.Role).Select(r => new { r.GroupID, r.Role }).ToListAsync(cancellationToken))
				.ToLookup(r => r.GroupID, r => r.Role);
			ILookup<long, (long UserID, GroupRank Rank)> byGroup = members.ToLookup(m => m.GroupID, m => (m.UserID, m.Rank));

			return groupIds.Where(groups.ContainsKey).Select(id => new GroupInfo(groups[id], byGroup[id].Select(m => m.UserID).ToList(), byGroup[id].ToDictionary(m => m.UserID, m => m.Rank), rolesByGroup[id].ToList())).ToList();
		}

		// Explicit members only, the role holders of a staff group are checked by the caller
		public static async Task<bool> IsGroupMember(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupMembers.AnyAsync(m => m.GroupID == groupId && m.UserID == userId, cancellationToken);
		}

		// Skips current members; the caller checks the size limit.
		public static async Task AddGroupMembers(AppDbContext db, long groupId, IReadOnlyList<long> userIds, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(DateTime.UtcNow);
			HashSet<long> current = (await db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == groupId).Select(m => m.UserID).ToListAsync(cancellationToken)).ToHashSet();
			try
			{
				foreach (long userId in userIds.Distinct().Where(id => !current.Contains(id)))
				{
					db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = groupId, UserID = userId, JoinedAt = now });
					await db.SaveChangesAsync(cancellationToken);
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public static async Task<bool> RenameGroup(AppDbContext db, long groupId, string? name, CancellationToken cancellationToken = default)
		{
			if (name != null && (name.Length == 0 || name.Length > MaximumGroupNameLength))
			{
				throw new ArgumentOutOfRangeException(nameof(name));
			}

			return await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Name, name), cancellationToken) > 0;
		}

		// Passes ownership on and deletes the group when nobody is left. A staff group is never deleted and never changes owner, its audience is its roles too.
		public static async Task<GroupLeaveResult> LeaveGroup(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			GroupLeaveResult result = await LeaveGroupCore(db, groupId, userId, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return result;
		}

		private static async Task<GroupLeaveResult> LeaveGroupCore(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken)
		{
			// one change of the members and owner of the group at a time across service copies
			await GroupStore.LockGroup(db, groupId, cancellationToken);
			int removed = await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == userId).ExecuteDeleteAsync(cancellationToken);
			if (removed == 0)
			{
				return new GroupLeaveResult(false, await GetGroup(db, groupId, cancellationToken));
			}

			// a member who left keeps no read position, the history is theirs again only when added back
			string key = GroupConversationKey(groupId);
			await db.ChatReadMarkers.Where(r => r.UserID == userId && r.Conversation == key).ExecuteDeleteAsync(cancellationToken);

			GroupKind kind = await db.ChatGroups.AsNoTracking().Where(g => g.ID == groupId).Select(g => g.Kind).FirstOrDefaultAsync(cancellationToken);
			if (kind == GroupKind.Staff)
			{
				return new GroupLeaveResult(true, await GetGroup(db, groupId, cancellationToken));
			}

			var remaining = await db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == groupId).OrderBy(m => m.ID).Select(m => new { m.ID, m.UserID, m.Rank }).ToListAsync(cancellationToken);
			if (remaining.Count == 0)
			{
				// the stored messages stay until the normal retention purge, the invites and linked roles go with the group row
				await db.ChatGroups.Where(g => g.ID == groupId).ExecuteDeleteAsync(cancellationToken);
				return new GroupLeaveResult(true, null);
			}

			if (!remaining.Any(m => m.Rank == GroupRank.Owner))
			{
				// the oldest officer, else the oldest member
				long newOwner = GenOnlineService.GroupRules.NextOwner(remaining.Select(m => (m.UserID, m.Rank, m.ID))) ?? remaining[0].UserID;
				await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == newOwner).ExecuteUpdateAsync(s => s.SetProperty(m => m.Rank, GroupRank.Owner), cancellationToken);
				await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.OwnerID, newOwner), cancellationToken);
			}
			return new GroupLeaveResult(true, await GetGroup(db, groupId, cancellationToken));
		}

		private const int FillBatchSize = 100;

		// Freezes the later messages of every open message report whose reported message is about to be purged, in batches by report id
		private static async Task FillReportsAfter(AppDbContext db, DateTime messageCutoff, DateTime utcNow, CancellationToken cancellationToken)
		{
			DateTime filledAt = TruncateToMicroseconds(utcNow);
			long lastReportId = 0;

			while (true)
			{
				var batch = await (
					from r in db.PlayerReports.AsNoTracking()
					join m in db.ChatMessages.AsNoTracking() on r.MessageID equals (long?)m.ID
					where r.Status == PlayerReportStatuses.Open && r.ID > lastReportId && m.CreatedAt < messageCutoff
					orderby r.ID
					select new { Report = r, Message = m })
					.Take(FillBatchSize)
					.ToListAsync(cancellationToken);

				if (batch.Count == 0)
				{
					return;
				}

				foreach (var row in batch)
				{
					ChatReportSnapshot? snapshot = ParseSnapshot(row.Report.Evidence);
					if (snapshot == null || snapshot.AfterFilledAt != null)
					{
						continue;
					}

					List<ChatMessage> after = await GetMessagesAfter(db, row.Message, cancellationToken);
					string filled = JsonSerializer.Serialize(snapshot with { After = after.Select(ToSnapshot).ToList(), AfterFilledAt = filledAt }, s_snapshotJson);
					long reportId = row.Report.ID;
					await db.PlayerReports.Where(r => r.ID == reportId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Evidence, filled), cancellationToken);
				}

				lastReportId = batch[^1].Report.ID;
			}
		}

		private static ChatReportSnapshot? ParseSnapshot(string snapshot)
		{
			try
			{
				return JsonSerializer.Deserialize<ChatReportSnapshot>(snapshot, s_snapshotJson);
			}
			catch (JsonException)
			{
				return null;
			}
		}

		// PostgreSQL stores microseconds, so the returned row matches what a later read returns
		internal static DateTime TruncateToMicroseconds(DateTime value)
		{
			return new DateTime(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);
		}

		private static readonly JsonSerializerOptions s_snapshotJson = new()
		{
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		};

		private static ChatSnapshotMessage ToSnapshot(ChatMessage m)
		{
			return new ChatSnapshotMessage(m.ID, m.Kind, m.ChannelID, m.LobbyID, m.MatchID, m.SenderID, m.RecipientID, m.GroupID, m.Type, m.Content, m.CreatedAt, m.DeletedAt, m.Scope, m.Recipients);
		}

		private sealed record ChatReportSnapshot(
			[property: JsonPropertyName("message")] ChatSnapshotMessage Message,
			[property: JsonPropertyName("before")] List<ChatSnapshotMessage> Before,
			[property: JsonPropertyName("after")] List<ChatSnapshotMessage>? After,
			[property: JsonPropertyName("after_filled_at"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTime? AfterFilledAt);

		private sealed record PlayerEvidence(
			[property: JsonPropertyName("messages")] List<ChatSnapshotMessage> Messages,
			[property: JsonPropertyName("match_messages")] List<ChatSnapshotMessage>? MatchMessages = null);

		// The stored evidence of a report as staff read it: a message report has the message, the ones before it and, once the purge
		// filled them in (AfterPending false), the ones after it; a player report has Messages.
		// Scope is set on match lines only
		public sealed record ReportEvidenceMessage(long ID, long SenderID, string Content, DateTime CreatedAt, DateTime? DeletedAt, string? Scope = null);

		// MatchMessages are the in-game chat lines of the reported match that the reporter could see
		public sealed record ReportEvidence(ReportEvidenceMessage? Message, IReadOnlyList<ReportEvidenceMessage> Before, IReadOnlyList<ReportEvidenceMessage> After,
			bool AfterPending, IReadOnlyList<ReportEvidenceMessage> Messages, IReadOnlyList<ReportEvidenceMessage> MatchMessages)
		{
			public static readonly ReportEvidence Empty = new(null, [], [], false, [], []);

			public IEnumerable<long> SenderIDs => (Message == null ? Messages.Concat(MatchMessages) : Before.Append(Message).Concat(After)).Select(m => m.SenderID);
		}

		// Evidence that does not parse reads as empty, so one damaged row never hides the rest of a case
		public static ReportEvidence ReadEvidence(PlayerReport report)
		{
			static List<ReportEvidenceMessage> Of(List<ChatSnapshotMessage>? messages) =>
				(messages ?? []).Select(m => new ReportEvidenceMessage(m.ID, m.SenderID, m.Content, m.CreatedAt, m.DeletedAt, m.Scope)).ToList();
			try
			{
				if (report.MessageID != null)
				{
					ChatReportSnapshot? snapshot = JsonSerializer.Deserialize<ChatReportSnapshot>(report.Evidence, s_snapshotJson);
					if (snapshot?.Message == null)
					{
						return ReportEvidence.Empty;
					}
					return new ReportEvidence(Of([snapshot.Message])[0], Of(snapshot.Before), Of(snapshot.After), snapshot.AfterFilledAt == null, [], []);
				}
				PlayerEvidence? evidence = JsonSerializer.Deserialize<PlayerEvidence>(report.Evidence, s_snapshotJson);
				return new ReportEvidence(null, [], [], false, Of(evidence?.Messages), Of(evidence?.MatchMessages));
			}
			catch (JsonException)
			{
				return ReportEvidence.Empty;
			}
		}

		private sealed record ChatSnapshotMessage(
			[property: JsonPropertyName("id")] long ID,
			[property: JsonPropertyName("kind")] string Kind,
			[property: JsonPropertyName("channel_id")] long? ChannelID,
			[property: JsonPropertyName("lobby_id")] long? LobbyID,
			[property: JsonPropertyName("match_id")] long? MatchID,
			[property: JsonPropertyName("sender_id")] long SenderID,
			[property: JsonPropertyName("recipient_id")] long? RecipientID,
			[property: JsonPropertyName("group_id")] long? GroupID,
			[property: JsonPropertyName("type")] string Type,
			[property: JsonPropertyName("content")] string Content,
			[property: JsonPropertyName("created_at")] DateTime CreatedAt,
			[property: JsonPropertyName("deleted_at")] DateTime? DeletedAt,
			[property: JsonPropertyName("scope")] string? Scope = null,
			[property: JsonPropertyName("recipients")] string? Recipients = null);
	}
}
