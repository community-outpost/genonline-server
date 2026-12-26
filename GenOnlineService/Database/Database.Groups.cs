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

// Stored as numbers: chat is the friend group chat that existed first
public enum GroupKind : short
{
	Chat = 0,
	Clan = 1,
	Staff = 2
}

// A member has none of the management rights, an officer invites and kicks members, the owner does the rest
public enum GroupRank : short
{
	Member = 0,
	Officer = 1,
	Owner = 2
}

// The explicit members and linked roles of one staff group
public sealed record StaffGroupState(IReadOnlySet<long> Explicit, IReadOnlySet<string> Roles);

// The roles whose holders are part of a staff group's audience, next to its explicit members
public class ChatGroupRole
{
	public Int64 GroupID { get; set; }
	public string Role { get; set; } = String.Empty;
}

// An open invite to a clan, one per player and clan
public class ChatGroupInvite
{
	public Int64 GroupID { get; set; }
	public Int64 UserID { get; set; }
	public Int64 InvitedBy { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public DateTime ExpiresAt { get; set; } = DateTime.UnixEpoch;
}

public class ChatGroupRoleConfiguration : IEntityTypeConfiguration<ChatGroupRole>
{
	public void Configure(EntityTypeBuilder<ChatGroupRole> builder)
	{
		builder.ToTable("chat_group_roles");

		builder.HasKey(e => new { e.GroupID, e.Role });
		builder.HasOne<ChatGroup>().WithMany().HasForeignKey(e => e.GroupID).OnDelete(DeleteBehavior.Cascade);
		builder.HasIndex(e => e.Role).HasDatabaseName("ix_chat_group_roles_role");

		builder.Property(e => e.GroupID).HasColumnName("group_id");

		// No foreign key to roles: user_roles names a role the same way, and a role of the built-in defaults may have no row yet
		builder.Property(e => e.Role).HasColumnName("role").HasMaxLength(RoleCatalog.NameMaxLength);
	}
}

public class ChatGroupInviteConfiguration : IEntityTypeConfiguration<ChatGroupInvite>
{
	public void Configure(EntityTypeBuilder<ChatGroupInvite> builder)
	{
		builder.ToTable("chat_group_invites");

		builder.HasKey(e => new { e.GroupID, e.UserID });
		builder.HasOne<ChatGroup>().WithMany().HasForeignKey(e => e.GroupID).OnDelete(DeleteBehavior.Cascade);
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_chat_group_invites_user_id");
		builder.HasIndex(e => e.ExpiresAt).HasDatabaseName("ix_chat_group_invites_expires_at");

		builder.Property(e => e.GroupID).HasColumnName("group_id");
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.InvitedBy).HasColumnName("invited_by");
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
	}
}

namespace Database
{
	public static class GroupStore
	{
		// shortcut: forwards to one GroupRepository for the role editor, the staff group audience and the clan directory, gone when those take
		// the repository, by phase 11
		private static readonly GroupRepository s_rows = new();

		public const int TagMinLength = 2;
		public const int TagMaxLength = 5;
		public const int TagKeyMaxLength = 16;
		public const int DescriptionMaxLength = 140;

		// The staff group the migration seeds, linked to the roles that exist from the start
		public const string SeededStaffGroupName = "Staff";

		public static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(7);

		// Error is clan.already_member or clan.tag_taken when the unique rows refused the clan, else Group is set
		public sealed record ClanResult(GroupInfo? Group, string? Error);

		public sealed record OpenInvite(ChatGroupInvite Invite, ChatGroup Group);

		public sealed record ClanMembership(long UserID, long GroupID, string Tag);

		public static Task<int> UnlinkRole(AppDbContext db, string role, CancellationToken cancellationToken = default) => s_rows.UnlinkRole(db, role, cancellationToken);

		public static Task<Dictionary<long, StaffGroupState>> LoadStaffGroups(AppDbContext db, CancellationToken cancellationToken = default) => s_rows.LoadStaffGroups(db, cancellationToken);

		public static Task<List<ClanMembership>> LoadClanMemberships(AppDbContext db, CancellationToken cancellationToken = default) => s_rows.LoadClanMemberships(db, cancellationToken);

		// Error is group.full or group.invite_limit with Max the number it was measured against, else Created holds the invites made
		public sealed record InviteResult(List<ChatGroupInvite> Created, string? Error, int Max);

		// The reconcile tick announces and deletes an invite when it runs out, the purge only sweeps what it left after this grace
		public static readonly TimeSpan ExpiredInviteGrace = TimeSpan.FromDays(1);
	}
}
