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
using System.Text.Json.Nodes;

// Local rows are managed in this environment, upstream rows are replaced at each sign-in through that provider
public static class AuthoritySources
{
	public const string Local = "local";
	public const string UpstreamPrefix = "upstream:";

	public static string Upstream(string provider) => UpstreamPrefix + provider;
}

public static class SanctionTypes
{
	public const string Kick = "kick";
	public const string Mute = "mute";
	public const string Ban = "ban";

	// Restricts nothing, it only reaches the player and counts in their history
	public const string Warn = "warn";

	// A mute in one chat room only, which no check of type mute ever sees
	public const string RoomMute = "room_mute";
}

public static class AuditActorKinds
{
	public const string User = "user";
	public const string Cli = "cli";
	public const string Discord = "discord";
	public const string ServiceAccount = "service_account";
	public const string Upstream = "upstream";

	// An automated rule acted, the actor name is rule:<id>@v<version>
	public const string Automation = "automation";
}

public static class AuditTargetKinds
{
	public const string User = "user";
	public const string ServiceAccount = "service_account";
	public const string Token = "token";
	public const string Message = "message";
	public const string Report = "report";
	public const string Client = "client";
	public const string Setting = "setting";
	public const string Announcement = "announcement";
	public const string Lobby = "lobby";
	public const string Role = "role";
	public const string Flag = "flag";
	public const string Playlist = "playlist";
	public const string Room = "room";
	public const string FlagRevision = "flag_revision";
	public const string AnticheatReport = "anticheat_report";
	public const string Case = "case";
	// a staff search by an identifier, which names no single target
	public const string Investigation = "investigation";
	// a clan, a staff group or a friend group chat
	public const string Group = "group";
	public const string Offence = "offence";
}

public static class ModerationActions
{
	public const string Kick = "kick";
	public const string Warn = "warn";
	public const string Ban = "ban";
	public const string Unban = "unban";
	public const string Mute = "mute";
	public const string Unmute = "unmute";
	public const string RoomMute = SanctionTypes.RoomMute;
	public const string RoomUnmute = "room_unmute";
	public const string Rename = "rename";
	public const string NameReset = "name_reset";
	public const string RoleGrant = "role_grant";
	public const string RoleRevoke = "role_revoke";
	public const string DiscordBotLink = "discord_bot_link";
	public const string DiscordBotUnlink = "discord_bot_unlink";
	public const string RoleCreate = "role_create";
	public const string RoleUpdate = "role_update";
	public const string RoleDelete = "role_delete";
	public const string RoleReorder = "role_reorder";
	public const string MessageDelete = "message_delete";
	public const string MessageLookup = "message_lookup";
	public const string ChatLogView = "chat_log_view";
	public const string StaffMessage = "staff_message";
	public const string ReportView = "report_view";
	public const string ReportClose = "report_close";
	public const string CaseView = "case_view";
	public const string CaseClose = "case_close";
	public const string CaseTakeover = "case_takeover";
	public const string CaseEscalate = "case_escalate";
	public const string CaseReturn = "case_return";
	public const string PlayerNoteAdd = "player_note_add";
	public const string PlayerNoteDelete = "player_note_delete";
	public const string PlayerWatch = "player_watch";
	public const string PlayerUnwatch = "player_unwatch";
	public const string SettingUpdate = "setting_update";
	public const string RoomCreate = "room_create";
	public const string RoomUpdate = "room_update";
	public const string RoomModeration = "room_moderation";
	public const string RoomClear = "room_clear";
	public const string LobbyKick = "lobby_kick";
	public const string LobbyClose = "lobby_close";
	public const string Announcement = "announcement";
	public const string ConnectionLookup = "connection_lookup";

	public const string PlayerInspect = "player_inspect";
	public const string DeviceReveal = "device_reveal";
	public const string InvestigateSearch = "investigate_search";
	public const string AnticheatReview = "anticheat_review";
	// a video or screenshot added to or removed from a signal of a case
	public const string CaseMediaAdd = "case_media_add";
	public const string CaseMediaDelete = "case_media_delete";
	public const string CaseMediaLink = "case_media_link";
	// a read of the list of a player's media, or of the signals a media can be linked to
	public const string CaseMediaView = "case_media_view";

	public const string SanctionEvidence = "sanction_evidence";

	public const string AppealOpen = "appeal_open";
	public const string AppealDecide = "appeal_decide";

	public const string SanctionDelete = "sanction_delete";
	public const string SanctionEdit = "sanction_edit";
	public const string SanctionEscalate = "sanction_escalate";
	public const string SanctionTargetRemove = "sanction_target_remove";

	public const string OffenceCreate = "offence_create";
	public const string OffenceUpdate = "offence_update";
	public const string OffenceReorder = "offence_reorder";
	public const string OffenceDelete = "offence_delete";

	public const string PlaylistCreate = "playlist_create";
	public const string PlaylistUpdate = "playlist_update";
	public const string PlaylistDelete = "playlist_delete";
	public const string PlaylistMapChange = "playlist_map_change";

	public const string GroupCreate = "group_create";
	public const string GroupUpdate = "group_update";
	public const string GroupDisband = "group_disband";
	public const string GroupMemberAdd = "group_member_add";
	public const string GroupMemberRemove = "group_member_remove";
	public const string GroupRank = "group_rank";
	public const string GroupTransfer = "group_transfer";
	public const string GroupInvite = "group_invite";
	public const string GroupInviteRevoke = "group_invite_revoke";
	public const string GroupInviteDecline = "group_invite_decline";
	public const string GroupInviteExpire = "group_invite_expire";
}

public static class ModerationSources
{
	public const string WebSocket = "websocket";
	public const string Discord = "discord";
	public const string Cli = "cli";
	public const string Realtime = "realtime";
	public const string Api = "api";
	public const string AutomatedRules = "automated_rules";
	// a player linked to an integration, on /profile/integrations: tells their changes apart from staff's on the same integration;
	// the value keeps the old name of the feature because existing rows are read to tell who switched an app off
	public const string IntegrationSelfService = "partner_self_service";
}

public class UserRole
{
	public Int64 UserID { get; set; }
	public string Role { get; set; } = String.Empty;
	public string Source { get; set; } = AuthoritySources.Local;

	// An actor label such as "cli", "user:42" or "discord:123"
	public string? GrantedBy { get; set; }

	public DateTime GrantedAt { get; set; } = DateTime.UnixEpoch;
	public string? Reason { get; set; }
}

// A kick, warning, mute or ban, lifted ones stay as history until the retention purge removes them two years after they ended
public class Sanction
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Type { get; set; } = SanctionTypes.Ban;
	public string Source { get; set; } = AuthoritySources.Local;
	public string? Reason { get; set; }
	public string CreatedByKind { get; set; } = AuditActorKinds.Cli;
	public Int64? CreatedByID { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;

	// A kick or a warning expires as it starts, a mute always expires, a ban without one is permanent
	public DateTime? ExpiresAt { get; set; }

	// When the player closed the warning in the game, a warning without it is sent again at every sign-in
	public DateTime? AcknowledgedAt { get; set; }

	public DateTime? LiftedAt { get; set; }
	public string? LiftedByKind { get; set; }
	public Int64? LiftedByID { get; set; }
	public string? LiftReason { get; set; }

	public Int64? ReportID { get; set; }

	// The mute an escalation lifted to add this ban
	public Int64? ReplacesID { get; set; }

	// The offence staff picked from the managed list, null for free text and for every outside authority
	public Int64? OffenceID { get; set; }

	// The chat room of a room mute, no foreign key because a room is never deleted
	public Int16? RoomID { get; set; }

	// Shared by the sanctions staff gave to linked accounts in one step, each of which is still lifted and edited alone
	public Guid? GroupID { get; set; }
}

// What a ban covers besides its account: a hardware device (the hash of the device row) or an address, which has its own short end.
// No foreign key, like every row that carries a sanction id; DeleteSanctionRecord and PurgeEndedTargets remove them.
public class SanctionTarget
{
	public const int IpMaxLength = 45;

	public Int64 ID { get; set; }
	public Int64 SanctionID { get; set; }
	public string Kind { get; set; } = String.Empty;
	public byte[]? ValueHmac { get; set; }
	public string? Ip { get; set; }
	public DateTime? ExpiresAt { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
}

public static class SanctionTargetKinds
{
	public const string Ip = "ip";

	public static bool IsDevice(string kind) => kind is DeviceKinds.MachineGuid or DeviceKinds.VolumeSerial or DeviceKinds.Mac;
}

// Append only, every row is an action that already happened; the retention purge removes rows after two years
public class AuditLogEntry
{
	public Int64 ID { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public string ActorKind { get; set; } = String.Empty;
	public Int64? ActorID { get; set; }
	public string Actor { get; set; } = String.Empty;
	public string Action { get; set; } = String.Empty;
	public string TargetKind { get; set; } = String.Empty;
	public Int64? TargetID { get; set; }
	public string? Reason { get; set; }
	public string Source { get; set; } = String.Empty;

	public string? Details { get; set; }
}

public class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
	public void Configure(EntityTypeBuilder<UserRole> builder)
	{
		builder.ToTable("user_roles");

		builder.HasKey(e => new { e.UserID, e.Role, e.Source });

		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Role).HasColumnName("role").HasMaxLength(32);
		builder.Property(e => e.Source).HasColumnName("source").HasMaxLength(32);
		builder.Property(e => e.GrantedBy).HasColumnName("granted_by").HasMaxLength(64);
		builder.Property(e => e.GrantedAt).HasColumnName("granted_at");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(ModerationManager.MaximumReasonLength);
	}
}

public class SanctionConfiguration : IEntityTypeConfiguration<Sanction>
{
	public void Configure(EntityTypeBuilder<Sanction> builder)
	{
		builder.ToTable("sanctions");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.Type, e.LiftedAt, e.ExpiresAt }).HasDatabaseName("ix_sanctions_user_type_lifted_expires");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Type).HasColumnName("type").HasMaxLength(16);
		builder.Property(e => e.Source).HasColumnName("source").HasMaxLength(32);
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.CreatedByKind).HasColumnName("created_by_kind").HasMaxLength(16);
		builder.Property(e => e.CreatedByID).HasColumnName("created_by_id");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
		builder.Property(e => e.LiftedAt).HasColumnName("lifted_at");
		builder.Property(e => e.LiftedByKind).HasColumnName("lifted_by_kind").HasMaxLength(16);
		builder.Property(e => e.LiftedByID).HasColumnName("lifted_by_id");
		builder.Property(e => e.LiftReason).HasColumnName("lift_reason").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.ReportID).HasColumnName("report_id");
		builder.Property(e => e.ReplacesID).HasColumnName("replaces_id");
		builder.HasOne<Sanction>().WithMany().HasForeignKey(e => e.ReplacesID).OnDelete(DeleteBehavior.SetNull);
		builder.Property(e => e.OffenceID).HasColumnName("offence_id");
		builder.Property(e => e.RoomID).HasColumnName("room_id");
		builder.HasIndex(e => e.OffenceID).HasDatabaseName("ix_sanctions_offence");
		builder.HasOne<SanctionOffence>().WithMany().HasForeignKey(e => e.OffenceID).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_sanctions_offence");
		builder.Property(e => e.AcknowledgedAt).HasColumnName("acknowledged_at");
		builder.Property(e => e.GroupID).HasColumnName("group_id");
		builder.HasIndex(e => e.GroupID).HasDatabaseName("ix_sanctions_group");
	}
}

public class SanctionTargetConfiguration : IEntityTypeConfiguration<SanctionTarget>
{
	public void Configure(EntityTypeBuilder<SanctionTarget> builder)
	{
		builder.ToTable("sanction_targets");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.SanctionID).HasDatabaseName("ix_sanction_targets_sanction");
		builder.HasIndex(e => new { e.Kind, e.ValueHmac }).HasDatabaseName("ix_sanction_targets_kind_value");
		builder.HasIndex(e => new { e.Ip, e.ExpiresAt }).HasDatabaseName("ix_sanction_targets_ip");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.SanctionID).HasColumnName("sanction_id");
		builder.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(32);
		builder.Property(e => e.ValueHmac).HasColumnName("value_hmac").HasMaxLength(Device.ValueHmacLength).IsFixedLength();
		builder.Property(e => e.Ip).HasColumnName("ip").HasMaxLength(SanctionTarget.IpMaxLength);
		builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
	}
}

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
	public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
	{
		builder.ToTable("audit_log");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.TargetKind, e.TargetID }).HasDatabaseName("ix_audit_log_target");
		builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_audit_log_created_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.ActorKind).HasColumnName("actor_kind").HasMaxLength(16);
		builder.Property(e => e.ActorID).HasColumnName("actor_id");
		builder.Property(e => e.Actor).HasColumnName("actor").HasMaxLength(64);
		builder.Property(e => e.Action).HasColumnName("action").HasMaxLength(64);
		builder.Property(e => e.TargetKind).HasColumnName("target_kind").HasMaxLength(16);
		builder.Property(e => e.TargetID).HasColumnName("target_id");
		builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.Source).HasColumnName("source").HasMaxLength(32);
		builder.Property(e => e.Details).HasColumnName("details");
	}
}

namespace Database
{
	public sealed class ModerationActor
	{
		public string Kind { get; init; } = AuditActorKinds.Cli;
		public Int64? UserID { get; init; }
		public string Name { get; init; } = String.Empty;
		public string Source { get; init; } = String.Empty;

		// Where the staff member took the action, such as channel:3, kept in the details of its audit entries
		public string? Context { get; init; }

		// Kept on the sanction row and in the details of its audit entries
		public OffenceChoice? Offence { get; init; }

		// A staff action through the REST API, such as the sanction endpoints and the staff rename
		public static ModerationActor Api(Int64 userID, string? context = null) => new ModerationActor
		{
			Kind = AuditActorKinds.User,
			UserID = userID,
			Name = $"user:{userID}",
			Source = ModerationSources.Api,
			Context = context
		};

		// Kept on the sanction row and in its audit entry
		public SanctionGroup? Group { get; init; }
	}

	public sealed record SanctionGroup(Guid ID, int Size);

	public static class Moderation
	{
		public static Task<List<Sanction>> SanctionsOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID).ToListAsync(cancellationToken);

		public static Task<List<Sanction>> LiftedOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.LiftedAt != null).ToListAsync(cancellationToken);

		// The player's sanctions given to linked accounts in one step
		public static Task<List<Sanction>> GroupedOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.GroupID != null).ToListAsync(cancellationToken);

		public static Task<List<Sanction>> OthersInGroups(AppDbContext db, List<Guid?> groups, long userID, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => groups.Contains(s.GroupID) && s.UserID != userID).ToListAsync(cancellationToken);

		public static Task<Dictionary<long, Sanction>> SanctionsByID(AppDbContext db, IReadOnlyCollection<long?> sanctionIDs, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => sanctionIDs.Contains(s.ID)).ToDictionaryAsync(s => s.ID, cancellationToken);

		public static Task<Dictionary<long, Sanction>> SanctionsByID(AppDbContext db, IReadOnlyCollection<long> sanctionIDs, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => sanctionIDs.Contains(s.ID)).ToDictionaryAsync(s => s.ID, cancellationToken);

		// The newest sanctions; the primary key orders by creation without an index on created_at
		public static Task<List<Sanction>> Newest(AppDbContext db, int take, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().OrderByDescending(s => s.ID).Take(take).ToListAsync(cancellationToken);

		// The sanction_edit audit rows about a player, oldest first
		public static Task<List<AuditLogEntry>> SanctionEditRowsOf(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.Action == ModerationActions.SanctionEdit && e.Details != null)
				.OrderBy(e => e.CreatedAt).ThenBy(e => e.ID)
				.ToListAsync(cancellationToken);

		// The audit rows an automated rule wrote about a player at the moments
		public static Task<List<AuditLogEntry>> AutomationRowsAt(AppDbContext db, long userID, List<DateTime> times, CancellationToken cancellationToken = default) =>
			db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.ActorKind == AuditActorKinds.Automation && times.Contains(e.CreatedAt))
				.ToListAsync(cancellationToken);

		// the player's sanctions made in the window, oldest first, leaving one out
		public static Task<List<Sanction>> SanctionsBetween(AppDbContext db, long userID, DateTime since, DateTime until, long? except, CancellationToken cancellationToken = default) =>
			db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.CreatedAt >= since && s.CreatedAt <= until && s.ID != except).OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);

		// points a sanction at the report it came from, unless it already points at one
		public static Task<int> LinkReport(AppDbContext db, long sanctionID, long reportID, CancellationToken cancellationToken = default) =>
			db.Sanctions.Where(s => s.ID == sanctionID && s.ReportID == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReportID, reportID), cancellationToken);

		private static readonly ILogger s_log = AppLog.For(typeof(Moderation));

		// Privacy Policy: a sanction is kept until two years after it ended, the staff log for two years
		public const int SanctionRetentionYears = 2;
		public const int AuditLogRetentionYears = 2;

		// A sanction ended when it was lifted or expired, whichever came first; an active permanent ban never ends. No foreign key
		// refers to a sanction row, but appeals, evidence, held identifier hashes and case decisions carry its id, and audit rows
		// only name it in their details text. DeleteSanctionRecord removes all of those, and this purge removes the appeals only.
		public static async Task<(int Sanctions, int AuditLog)> PurgeExpired(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime sanctionCutoff = utcNow.AddYears(-SanctionRetentionYears);
			DateTime auditCutoff = utcNow.AddYears(-AuditLogRetentionYears);

			await db.Appeals
				.Where(a => db.Sanctions.Any(s => s.ID == a.SanctionID && ((s.LiftedAt != null && s.LiftedAt < sanctionCutoff) || (s.ExpiresAt != null && s.ExpiresAt < sanctionCutoff))))
				.ExecuteDeleteAsync(cancellationToken);

			int sanctions = await db.Sanctions
				.Where(s => (s.LiftedAt != null && s.LiftedAt < sanctionCutoff) || (s.ExpiresAt != null && s.ExpiresAt < sanctionCutoff))
				.ExecuteDeleteAsync(cancellationToken);
			int auditLog = await db.AuditLog.Where(e => e.CreatedAt < auditCutoff).ExecuteDeleteAsync(cancellationToken);

			return (sanctions, auditLog);
		}

		// Unlifted and unexpired, so a kick or a warning is never active
		public static bool IsActive(Sanction sanction, DateTime now) =>
			sanction.Type != SanctionTypes.Kick && sanction.LiftedAt == null && (sanction.ExpiresAt == null || sanction.ExpiresAt > now);

		// The shortest and longest a mute or ban lasts: a minute and ten years
		public const long MinimumDurationS = 60;
		public const long MaximumDurationS = 315360000;

		// The one rule for a new end of a mute or ban, used by edits and appeals: the end lies in the future and at most ten years ahead,
		// a mute always keeps one, and only a ban may become permanent; writes the end only when the rule holds
		public static bool TrySetExpiry(Sanction sanction, DateTime? expiresAt, DateTime now)
		{
			bool valid = expiresAt is DateTime end
				? end > now && end <= now.AddSeconds(MaximumDurationS)
				: sanction.Type == SanctionTypes.Ban;
			if (!valid || sanction.Type is not (SanctionTypes.Mute or SanctionTypes.RoomMute or SanctionTypes.Ban))
			{
				return false;
			}
			sanction.ExpiresAt = expiresAt;
			return true;
		}

		public static IQueryable<Sanction> ActiveSanctions(AppDbContext db, string type, DateTime now)
		{
			return db.Sanctions.AsNoTracking().Where(s => s.Type == type && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
		}

		private static AuditLogEntry UserEntry(ModerationActor actor, string action, Int64 target, string? reason, object? details, DateTime now)
		{
			return Entry(actor, action, AuditTargetKinds.User, target, reason, details, now);
		}

		internal static AuditLogEntry Entry(ModerationActor actor, string action, string targetKind, Int64? target, string? reason, object? details, DateTime now)
		{
			return new AuditLogEntry
			{
				CreatedAt = now,
				ActorKind = actor.Kind,
				ActorID = actor.UserID,
				Actor = actor.Name,
				Action = action,
				TargetKind = targetKind,
				TargetID = target,
				Reason = String.IsNullOrEmpty(reason) ? null : reason,
				Source = actor.Source,
				Details = DetailsOf(actor, details)
			};
		}

		private static string? DetailsOf(ModerationActor actor, object? details)
		{
			if (actor.Context == null && actor.Offence == null && actor.Group == null)
			{
				return details == null ? null : JsonSerializer.Serialize(details);
			}

			JsonObject merged = details == null ? new JsonObject() : JsonSerializer.SerializeToNode(details) as JsonObject ?? new JsonObject();
			if (actor.Context != null)
			{
				merged["context"] = actor.Context;
			}
			if (actor.Offence != null)
			{
				merged["offence"] = JsonSerializer.SerializeToNode(actor.Offence.Details);
			}
			if (actor.Group != null)
			{
				merged["group"] = new JsonObject { ["id"] = actor.Group.ID.ToString(), ["size"] = actor.Group.Size };
			}
			return merged.ToJsonString();
		}

		public static async Task<List<UserRole>> GetAllRoles(AppDbContext db)
		{
			return await db.UserRoles.AsNoTracking().ToListAsync();
		}

		public static async Task<List<UserRole>> GetRoles(AppDbContext db, Int64 userID)
		{
			return await db.UserRoles.AsNoTracking().Where(r => r.UserID == userID).OrderBy(r => r.Role).ThenBy(r => r.Source).ToListAsync();
		}

		// Every source counts, so an upstream grant and a local grant of the same role read as one role
		public static async Task<List<string>> GetRoleNames(AppDbContext db, Int64 userID)
		{
			try
			{
				return await db.UserRoles.AsNoTracking().Where(r => r.UserID == userID).Select(r => r.Role).Distinct().ToListAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "GetRoleNames failed");
				return new List<string>();
			}
		}

		// The roles in the database decide, so a role granted on another copy counts at once
		public static async Task<bool> IsExemptFromAutomationAsync(AppDbContext db, Int64 userID) => StaffRoles.ExemptFromAutomation(await GetRoleNames(db, userID));

		public static async Task<List<Int64>> GetPlayBannedUserIDs(AppDbContext db)
		{
			return await ActiveSanctions(db, SanctionTypes.Ban, DateTime.UtcNow).Select(s => s.UserID).Distinct().ToListAsync();
		}

		public static Task<Sanction?> GetActivePlayBan(AppDbContext db, Int64 userID) => LongestActive(db, SanctionTypes.Ban, userID);

		public static Task<Sanction?> GetActiveMute(AppDbContext db, Int64 userID) => LongestActive(db, SanctionTypes.Mute, userID);

		public static Task<Sanction?> GetActiveRoomMute(AppDbContext db, Int64 userID, long roomID) =>
			ActiveSanctions(db, SanctionTypes.RoomMute, DateTime.UtcNow)
				.Where(s => s.UserID == userID && s.RoomID == roomID)
				.OrderByDescending(s => s.ExpiresAt)
				.FirstOrDefaultAsync();

		private static async Task<Sanction?> LongestActive(AppDbContext db, string type, Int64 userID)
		{
			return await ActiveSanctions(db, type, DateTime.UtcNow)
				.Where(s => s.UserID == userID)
				.OrderByDescending(s => s.ExpiresAt == null)
				.ThenByDescending(s => s.ExpiresAt)
				.FirstOrDefaultAsync();
		}

		public static async Task<List<AuditLogEntry>> GetUserLog(AppDbContext db, Int64 targetUserID, int limit)
		{
			return await db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == targetUserID)
				.OrderByDescending(e => e.ID)
				.Take(limit)
				.ToListAsync();
		}

		public static async Task<List<AuditLogEntry>> GetAuditEvents(AppDbContext db, Int64? actorID, Int64? targetID, string? action, Int64? afterID, int limit, string? targetKind = null, AuditFilter? filter = null)
		{
			IQueryable<AuditLogEntry> query = db.AuditLog.AsNoTracking();
			if (filter?.ActorIDs is IReadOnlyCollection<long> actors)
			{
				query = query.Where(e => e.ActorID != null && actors.Contains(e.ActorID.Value) && e.ActorKind == AuditActorKinds.User);
			}
			if (filter?.TargetUserIDs is IReadOnlyCollection<long> targets)
			{
				query = query.Where(e => e.TargetID != null && targets.Contains(e.TargetID.Value) && e.TargetKind == AuditTargetKinds.User);
			}
			if (filter?.From is DateTime from)
			{
				query = query.Where(e => e.CreatedAt >= from);
			}
			if (filter?.To is DateTime to)
			{
				query = query.Where(e => e.CreatedAt < to);
			}
			if (actorID != null)
			{
				// actor_id names a user; service account and token rows keep other ids in that column
				query = query.Where(e => e.ActorID == actorID && e.ActorKind == AuditActorKinds.User);
			}
			if (targetID != null)
			{
				query = query.Where(e => e.TargetID == targetID);
			}
			if (targetKind != null)
			{
				query = query.Where(e => e.TargetKind == targetKind);
			}
			if (action != null)
			{
				query = query.Where(e => e.Action == action);
			}
			if (afterID != null)
			{
				query = query.Where(e => e.ID < afterID);
			}
			return await query.OrderByDescending(e => e.ID).Take(limit).ToListAsync();
		}

		// The filters of the staff audit log beyond the single ids: players by name (users only), a time range [From, To)
		public sealed record AuditFilter(IReadOnlyCollection<long>? ActorIDs, IReadOnlyCollection<long>? TargetUserIDs, DateTime? From, DateTime? To);

		// The role row and its audit row are saved together, so the log never misses a change
		public static async Task<bool> GrantRole(AppDbContext db, Int64 userID, string role, string source, string reason, ModerationActor actor)
		{
			if (await db.UserRoles.AnyAsync(r => r.UserID == userID && r.Role == role && r.Source == source))
			{
				return false;
			}

			DateTime now = DateTime.UtcNow;
			db.UserRoles.Add(new UserRole { UserID = userID, Role = role, Source = source, GrantedBy = actor.Name, GrantedAt = now, Reason = String.IsNullOrEmpty(reason) ? null : reason });
			db.AuditLog.Add(UserEntry(actor, ModerationActions.RoleGrant, userID, reason, new { role, source }, now));

			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// a concurrent grant of the same role won, so this one changes nothing and logs nothing
				db.ChangeTracker.Clear();
				return false;
			}

			return true;
		}

		public static async Task<bool> RevokeRole(AppDbContext db, Int64 userID, string role, string source, string reason, ModerationActor actor)
		{
			UserRole? existing = await db.UserRoles.AsTracking().FirstOrDefaultAsync(r => r.UserID == userID && r.Role == role && r.Source == source);
			if (existing == null)
			{
				return false;
			}

			db.UserRoles.Remove(existing);
			db.AuditLog.Add(UserEntry(actor, ModerationActions.RoleRevoke, userID, reason, new { role, source }, DateTime.UtcNow));
			await db.SaveChangesAsync();
			return true;
		}

		// Targets are unsaved rows without their sanction id, a ban's only
		public static async Task<Sanction> AddSanction(AppDbContext db, Int64 userID, string type, string? reason, DateTime? expiresAt, ModerationActor actor, Int16? roomID = null, IReadOnlyList<SanctionTarget>? targets = null)
		{
			DateTime now = DateTime.UtcNow;
			var sanction = new Sanction { UserID = userID, Type = type, Source = AuthoritySources.Local, Reason = String.IsNullOrEmpty(reason) ? null : reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = expiresAt, OffenceID = actor.Offence?.OffenceID, RoomID = roomID, GroupID = actor.Group?.ID };
			targets ??= [];

			db.Sanctions.Add(sanction);
			db.AuditLog.Add(UserEntry(actor, type, userID, reason, targets.Count > 0 ? new
			{
				type,
				expires_at = expiresAt,
				devices = targets.Where(t => t.ValueHmac != null).Select(t => new { kind = t.Kind, key = StaffInspection.KeyOf(t.ValueHmac!) }).ToList(),
				addresses = targets.Where(t => t.Ip != null).Select(t => new { ip = t.Ip, expires_at = t.ExpiresAt }).ToList()
			} : roomID == null ? (object)new { type, expires_at = expiresAt } : new { type, expires_at = expiresAt, room_id = roomID }, now));
			// the targets need the sanction id, so both saves are one change unless the caller already holds a transaction
			await using var transaction = targets.Count > 0 && db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
			try
			{
				await db.SaveChangesAsync();
				if (targets.Count > 0)
				{
					foreach (SanctionTarget target in targets)
					{
						target.SanctionID = sanction.ID;
						target.CreatedAt = now;
					}
					db.SanctionTargets.AddRange(targets);
					await db.SaveChangesAsync();
				}
				if (transaction != null)
				{
					await transaction.CommitAsync();
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return sanction;
		}

		public static IQueryable<SanctionTarget> ActiveDeviceTargets(AppDbContext db, DateTime now) =>
			db.SanctionTargets.AsNoTracking().Where(t => t.ValueHmac != null && ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID));

		// The device targets of active bans on these hashes with the owner and end of each ban, by target ID; exceptOwner's bans are left out
		public static async Task<List<(SanctionTarget Target, Int64 Owner, DateTime? BanExpiresAt)>> BansOnDevices(AppDbContext db, DateTime now, List<byte[]> hashes, Int64? exceptOwner = null)
		{
			var rows = from t in ActiveDeviceTargets(db, now)
				join s in db.Sanctions on t.SanctionID equals s.ID
				where hashes.Contains(t.ValueHmac!)
				select new { Target = t, s.UserID, s.ExpiresAt };
			if (exceptOwner is Int64 owner)
			{
				rows = rows.Where(r => r.UserID != owner);
			}
			return (await rows.OrderBy(r => r.Target.ID).ToListAsync()).Select(r => (r.Target, r.UserID, r.ExpiresAt)).ToList();
		}

		// The latest end of an address block on this IP that holds back an account made at created, null when none does
		public static Task<DateTime?> AddressBlockUntil(AppDbContext db, string ip, Int64 userID, DateTime created, DateTime now) =>
			db.SanctionTargets.AsNoTracking()
				.Where(t => t.Kind == SanctionTargetKinds.Ip && t.Ip == ip && t.ExpiresAt > now && t.CreatedAt <= created
					&& ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID && s.UserID != userID))
				.MaxAsync(t => t.ExpiresAt);

		// The player's own warnings that wait for the player to close them, oldest first
		public static Task<List<Sanction>> UnacknowledgedWarnings(AppDbContext db, Int64 userID) =>
			db.Sanctions.AsNoTracking()
				.Where(s => s.UserID == userID && s.Type == SanctionTypes.Warn && s.AcknowledgedAt == null)
				.OrderBy(s => s.CreatedAt).ThenBy(s => s.ID)
				.ToListAsync();

		// Closes the player's own warning, false when the player has no such warning; closing it again changes nothing
		public static async Task<bool> AcknowledgeWarning(AppDbContext db, Int64 userID, Int64 sanctionID, DateTime now)
		{
			IQueryable<Sanction> own = db.Sanctions.Where(s => s.ID == sanctionID && s.UserID == userID && s.Type == SanctionTypes.Warn);
			return await own.Where(s => s.AcknowledgedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.AcknowledgedAt, now)) > 0 || await own.AnyAsync();
		}

		// Of these sanctions, the ones that target a device
		public static async Task<HashSet<long>> WithDeviceTargets(AppDbContext db, List<long> ids) =>
			(await db.SanctionTargets.Where(t => ids.Contains(t.SanctionID) && t.ValueHmac != null).Select(t => t.SanctionID).Distinct().ToListAsync()).ToHashSet();

		// Of these sanctions, the ones with an address block that has not ended
		public static async Task<HashSet<long>> WithAddressBlocks(AppDbContext db, List<long> ids, DateTime now) =>
			(await db.SanctionTargets.Where(t => ids.Contains(t.SanctionID) && t.Ip != null && t.ExpiresAt > now).Select(t => t.SanctionID).Distinct().ToListAsync()).ToHashSet();

		public static Task<bool> IsBan(AppDbContext db, Int64 sanctionID) => db.Sanctions.AnyAsync(s => s.ID == sanctionID && s.Type == SanctionTypes.Ban);

		public static Task<Sanction?> GetBan(AppDbContext db, Int64 sanctionID) => db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID && s.Type == SanctionTypes.Ban);

		// Tracked, for an edit the caller saves
		public static Task<Sanction?> GetTracked(AppDbContext db, Int64 sanctionID) => db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);

		public static Task<List<SanctionTarget>> TargetsOf(AppDbContext db, Int64 sanctionID) => db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == sanctionID).OrderBy(t => t.ID).ToListAsync();

		public static Task<List<SanctionTarget>> DeviceTargetsOf(AppDbContext db, Int64 sanctionID) => db.SanctionTargets.AsNoTracking().Where(t => t.SanctionID == sanctionID && t.ValueHmac != null).ToListAsync();

		public static Task<SanctionTarget?> GetTarget(AppDbContext db, Int64 sanctionID, Int64 targetID) => db.SanctionTargets.AsNoTracking().FirstOrDefaultAsync(t => t.ID == targetID && t.SanctionID == sanctionID);

		// The number deleted, lower when a concurrent removal got there first
		public static Task<int> DeleteTargets(AppDbContext db, List<Int64> targetIDs) => db.SanctionTargets.Where(t => targetIDs.Contains(t.ID)).ExecuteDeleteAsync();

		// Adds one audit row to the caller's unit of work, which the caller saves
		public static void AddAuditRow(AppDbContext db, AuditLogEntry entry) => db.AuditLog.Add(entry);

		// Adds one audit row to the caller's unit of work, which the caller saves
		public static void AddEntry(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64? target, string? reason, object? details, DateTime now) =>
			db.AuditLog.Add(Entry(actor, action, targetKind, target, reason, details, now));

		// Targets of a ban that ended, and address targets past their own end
		public static Task<int> PurgeEndedTargets(AppDbContext db, DateTime now, CancellationToken cancellationToken = default) =>
			db.SanctionTargets.Where(t => (t.ExpiresAt != null && t.ExpiresAt <= now) || !ActiveSanctions(db, SanctionTypes.Ban, now).Any(s => s.ID == t.SanctionID))
				.ExecuteDeleteAsync(cancellationToken);

		// Lifted sanctions stay in the table as history, the count is how many were active
		public static async Task<int> LiftActiveSanctions(AppDbContext db, Int64 userID, string type, string reason, ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;

			// every context defaults to no tracking, so the rows must be tracked for the lift to be saved
			List<Sanction> active = await db.Sanctions
				.AsTracking()
				.Where(s => s.UserID == userID && s.Type == type && s.Source == AuthoritySources.Local && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
				.ToListAsync();

			if (active.Count == 0)
			{
				return 0;
			}

			foreach (Sanction sanction in active)
			{
				Lift(sanction, reason, actor, now);
			}

			db.AuditLog.Add(UserEntry(actor, LiftAction(type), userID, reason, new { type, lifted = active.Count }, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return active.Count;
		}

		internal static void Lift(Sanction sanction, string? reason, ModerationActor actor, DateTime now)
		{
			sanction.LiftedAt = now;
			sanction.LiftedByKind = actor.Kind;
			sanction.LiftedByID = actor.UserID;
			sanction.LiftReason = String.IsNullOrEmpty(reason) ? null : reason;
		}

		private static string LiftAction(string type) => type switch
		{
			SanctionTypes.Mute => ModerationActions.Unmute,
			SanctionTypes.RoomMute => ModerationActions.RoomUnmute,
			_ => ModerationActions.Unban
		};

		// Stores a kick with its audit row before it is applied, a failed write throws so the kick is never applied
		public static Task<Sanction> AddKick(AppDbContext db, Int64 userID, string reason, ModerationActor actor) => AddEnded(db, userID, SanctionTypes.Kick, ModerationActions.Kick, reason, actor);

		public static Task<Sanction> AddWarning(AppDbContext db, Int64 userID, string reason, ModerationActor actor) => AddEnded(db, userID, SanctionTypes.Warn, ModerationActions.Warn, reason, actor);

		// A sanction that ends as it starts, so it never restricts the player
		private static async Task<Sanction> AddEnded(AppDbContext db, Int64 userID, string type, string action, string reason, ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			var sanction = new Sanction { UserID = userID, Type = type, Source = AuthoritySources.Local, Reason = String.IsNullOrEmpty(reason) ? null : reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = now, OffenceID = actor.Offence?.OffenceID, GroupID = actor.Group?.ID };
			try
			{
				db.Sanctions.Add(sanction);
				db.AuditLog.Add(UserEntry(actor, action, userID, reason, null, now));
				await db.SaveChangesAsync();
				return sanction;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public static async Task<Sanction?> GetSanction(AppDbContext db, Int64 sanctionID)
		{
			return await db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
		}

		// Every sanction of a user newest first, active only leaves out lifted and expired ones and therefore every kick
		public static async Task<List<Sanction>> GetSanctions(AppDbContext db, Int64 userID, bool activeOnly)
		{
			DateTime now = DateTime.UtcNow;
			IQueryable<Sanction> query = db.Sanctions.AsNoTracking().Where(s => s.UserID == userID);
			if (activeOnly)
			{
				query = query.Where(s => s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
			}
			return await query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.ID).ToListAsync();
		}

		// The lift reason of a mute an escalation replaced, which is no overturn
		public const string EscalatedLiftReason = "escalated";

		// Lifts an active local mute and adds the ban that replaces it under one audit row, null when the mute is no longer such a mute.
		// The row lock makes a second escalation of the same mute wait for the first and then find it lifted.
		public static async Task<Sanction?> EscalateMute(AppDbContext db, Int64 muteID, string reason, DateTime? banExpiresAt, string changeReason, ModerationActor actor)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM sanctions WHERE id = {muteID} FOR UPDATE");
			DateTime now = DateTime.UtcNow;
			try
			{
				Sanction? mute = await db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == muteID);
				if (mute == null || mute.Type != SanctionTypes.Mute || mute.Source != AuthoritySources.Local || !IsActive(mute, now))
				{
					return null;
				}

				Lift(mute, EscalatedLiftReason, actor, now);
				var ban = new Sanction { UserID = mute.UserID, Type = SanctionTypes.Ban, Source = AuthoritySources.Local, Reason = reason, CreatedByKind = actor.Kind, CreatedByID = actor.UserID, CreatedAt = now, ExpiresAt = banExpiresAt, ReplacesID = mute.ID };
				db.Sanctions.Add(ban);
				await db.SaveChangesAsync();

				// the audit row names the ban, whose ID exists only after the insert
				db.AuditLog.Add(UserEntry(actor, ModerationActions.SanctionEscalate, mute.UserID, changeReason, new { mute_id = mute.ID, ban_id = ban.ID, expires_at = banExpiresAt }, now));
				await db.SaveChangesAsync();
				await transaction.CommitAsync();
				return ban;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// Lifts one mute or ban, a sanction that already ended still gets its audit row, true when it was active
		public static async Task<bool> LiftSanction(AppDbContext db, Int64 sanctionID, string reason, ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			Sanction? sanction = await db.Sanctions.AsTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
			if (sanction == null)
			{
				return false;
			}

			bool active = sanction.LiftedAt == null && (sanction.ExpiresAt == null || sanction.ExpiresAt > now);
			if (active)
			{
				Lift(sanction, reason, actor, now);
			}

			db.AuditLog.Add(UserEntry(actor, LiftAction(sanction.Type), sanction.UserID, reason, new { type = sanction.Type, sanction_id = sanction.ID, lifted = active ? 1 : 0 }, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return active;
		}

		// Removes one sanction with its appeal, evidence rows and copies, held identifier hashes and targets, unlinks the cases that decided it
		// and keeps what the row held in one audit row, or removes nothing and returns false when evidence needs a store that is not there
		public static async Task<bool> DeleteSanctionRecord(AppDbContext db, GenOnlineService.Service.IMatchDataStore? store, Int64 sanctionID, string reason, ModerationActor actor)
		{
			Sanction? sanction = await db.Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sanctionID);
			if (sanction == null)
			{
				return true;
			}
			if (!await CanDeleteSanctionRecord(db, store, sanctionID))
			{
				return false;
			}

			await using var transaction = await db.Database.BeginTransactionAsync();
			bool appeal = await db.Appeals.Where(a => a.SanctionID == sanctionID).ExecuteDeleteAsync() > 0;
			(int evidence, IReadOnlyList<string> released) = await SanctionEvidenceStore.ReleaseAsync(db, sanctionID);
			int hashes = await db.IdentifierHashes.Where(h => h.SanctionID == sanctionID).ExecuteDeleteAsync();
			int targets = await db.SanctionTargets.Where(t => t.SanctionID == sanctionID).ExecuteDeleteAsync();
			int cases = await db.ModerationCases.Where(c => c.SanctionID == sanctionID).ExecuteUpdateAsync(set => set.SetProperty(c => c.SanctionID, (Int64?)null));
			await db.Sanctions.Where(s => s.ID == sanctionID).ExecuteDeleteAsync();

			db.AuditLog.Add(UserEntry(actor, ModerationActions.SanctionDelete, sanction.UserID, reason, new
			{
				type = sanction.Type,
				sanction_id = sanction.ID,
				original_reason = sanction.Reason,
				created_at = sanction.CreatedAt,
				expires_at = sanction.ExpiresAt,
				lifted_at = sanction.LiftedAt,
				appeal,
				evidence,
				identifier_hashes = hashes,
				targets,
				cases_unlinked = cases
			}, DateTime.UtcNow));
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();

			// the copies go only once the rows are gone for good, a copy left behind is removed by the evidence purge
			foreach (string key in released)
			{
				await store!.DeleteAsync(key);
			}
			return true;
		}

		// Evidence copies live in the match data store, so a sanction that holds any needs that store to be deleted
		public static async Task<bool> CanDeleteSanctionRecord(AppDbContext db, GenOnlineService.Service.IMatchDataStore? store, Int64 sanctionID) =>
			store != null || !await db.SanctionEvidence.AnyAsync(e => e.SanctionID == sanctionID);

		// One row per actor and player inside the window, written before the personal data is read, true when a row was written
		public static async Task<bool> LogInspection(AppDbContext db, ModerationActor actor, Int64 target, DateTime now, TimeSpan window)
		{
			DateTime since = now - window;
			bool logged = await db.AuditLog.AsNoTracking().AnyAsync(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == target
				&& e.Action == ModerationActions.PlayerInspect && e.ActorKind == actor.Kind && e.ActorID == actor.UserID && e.CreatedAt > since);
			if (logged)
			{
				return false;
			}

			db.AuditLog.Add(UserEntry(actor, ModerationActions.PlayerInspect, target, null, null, now));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return true;
		}

		// Writes one audit row for a non user target and throws on failure, for actions that must not happen unlogged
		public static async Task AddAuditEntry(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64? target, string? reason, object? details = null)
		{
			db.AuditLog.Add(Entry(actor, action, targetKind, target, reason, details, DateTime.UtcNow));
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// The staff name reset that left the player owing a name, null when no name is owed or a new account owes one
		public static async Task<AuditLogEntry?> NameResetEntry(AppDbContext db, Int64 userID)
		{
			DateTime? since = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => u.NameRequiredAt).FirstOrDefaultAsync();
			if (since == null)
			{
				return null;
			}
			return await db.AuditLog.AsNoTracking()
				.Where(e => e.Action == ModerationActions.NameReset && e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.CreatedAt >= since)
				.OrderByDescending(e => e.ID)
				.FirstOrDefaultAsync();
		}

		// Same as AddAuditEntry for an action that already happened, a failed write is only reported
		public static async Task LogAction(AppDbContext db, ModerationActor actor, string action, string targetKind, Int64 target, string? reason, object? details = null)
		{
			try
			{
				await AddAuditEntry(db, actor, action, targetKind, target, reason, details);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Moderation.LogAction failed for {Action} on {TargetKind} {TargetId}", action, targetKind, target);
			}
		}

		public static async Task LogUserAction(AppDbContext db, ModerationActor actor, string action, Int64 target, string reason)
		{
			try
			{
				db.AuditLog.Add(UserEntry(actor, action, target, reason, null, DateTime.UtcNow));
				await db.SaveChangesAsync();
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Moderation.LogUserAction failed for {Action} on user {UserId}", action, target);
			}
		}
	}
}
