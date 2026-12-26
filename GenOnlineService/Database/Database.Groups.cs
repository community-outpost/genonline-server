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
		// shortcut: the row queries live on GroupRepository; these forward to one shared instance for the clan and group actions, the account
		// pages and the reloads, which are still static. The methods with a transaction move into the services with those actions
		private static readonly GroupRepository s_rows = new();

		public static Task<long?> ClanOf(AppDbContext db, long userID) => s_rows.ClanOf(db, userID);

		public static Task<List<ChatGroupMember>> MembersOf(AppDbContext db, long groupID) => s_rows.MembersOf(db, groupID);

		public static Task<List<ChatGroupInvite>> OpenInvitesOf(AppDbContext db, long groupID, DateTime now) => s_rows.OpenInvitesOf(db, groupID, now);

		public static Task<int> OpenInviteCountOf(AppDbContext db, long userID, DateTime now) => s_rows.OpenInviteCountOf(db, userID, now);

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

		public static async Task<ClanResult> CreateClan(AppDbContext db, long ownerId, string name, string tag, string description, int memberLimit, CancellationToken cancellationToken = default)
		{
			string tagKey = GenOnlineService.GroupRules.TagKeyOf(tag);
			if (await db.ChatGroupMembers.AnyAsync(m => m.UserID == ownerId && m.ClanSlot == true, cancellationToken))
			{
				return new ClanResult(null, GenOnlineService.ErrorCodes.ClanAlreadyMember);
			}
			if (await db.ChatGroups.AnyAsync(g => g.TagKey == tagKey, cancellationToken))
			{
				return new ClanResult(null, GenOnlineService.ErrorCodes.ClanTagTaken);
			}

			DateTime now = TruncateToMicroseconds(DateTime.UtcNow);
			ChatGroup group = new() { Name = name, OwnerID = ownerId, CreatedAt = now, Kind = GroupKind.Clan, Tag = tag, TagKey = tagKey, Description = description.Length == 0 ? null : description, MemberLimit = memberLimit };
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				db.ChatGroups.Add(group);
				await db.SaveChangesAsync(cancellationToken);
				db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = group.ID, UserID = ownerId, JoinedAt = now, Rank = GroupRank.Owner, ClanSlot = true });
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
			}
			catch (DbUpdateException ex) when (IsUniqueViolation(ex))
			{
				// another request won a unique row between the check and the insert
				db.ChangeTracker.Clear();
				return new ClanResult(null, await IsInAClan(db, ownerId, cancellationToken)
					? GenOnlineService.ErrorCodes.ClanAlreadyMember
					: GenOnlineService.ErrorCodes.ClanTagTaken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			return new ClanResult(await Chat.GetGroup(db, group.ID, cancellationToken), null);
		}

		// Null when added. clan.already_member when the unique clan slot refused the player, group.full when the clan holds its limit: the count is read under
		// a lock on the group row, so two service copies cannot both take the last place.
		public static async Task<string?> AddClanMember(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			if (await IsInAClan(db, userId, cancellationToken))
			{
				return GenOnlineService.ErrorCodes.ClanAlreadyMember;
			}

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				ChatGroup? group = await LockGroup(db, groupId, cancellationToken);
				if (group == null || group.Kind != GroupKind.Clan)
				{
					return GenOnlineService.ErrorCodes.GroupInviteMissing;
				}
				if (await db.ChatGroupMembers.CountAsync(m => m.GroupID == groupId, cancellationToken) >= GenOnlineService.GroupRules.MemberLimitOf(group))
				{
					return GenOnlineService.ErrorCodes.GroupFull;
				}

				db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = groupId, UserID = userId, JoinedAt = TruncateToMicroseconds(DateTime.UtcNow), Rank = GroupRank.Member, ClanSlot = true });
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return null;
			}
			catch (DbUpdateException ex) when (IsUniqueViolation(ex))
			{
				return GenOnlineService.ErrorCodes.ClanAlreadyMember;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		internal static Task<ChatGroup?> LockGroup(AppDbContext db, long groupId, CancellationToken cancellationToken = default) => s_rows.LockGroup(db, groupId, cancellationToken);

		// Walks the inner exceptions for the unique key error
		internal static bool IsUniqueViolation(Exception exception)
		{
			for (Exception? e = exception; e != null; e = e.InnerException)
			{
				if (e is Npgsql.PostgresException { SqlState: "23505" })
				{
					return true;
				}
			}
			return false;
		}

		public static Task<bool> IsInAClan(AppDbContext db, long userId, CancellationToken cancellationToken = default) => s_rows.IsInAClan(db, userId, cancellationToken);

		public static Task<HashSet<long>> UsersInAClan(AppDbContext db, IReadOnlyCollection<long> userIds, CancellationToken cancellationToken = default) => s_rows.UsersInAClan(db, userIds, cancellationToken);

		public static Task<bool> SetRank(AppDbContext db, long groupId, long userId, GroupRank rank, CancellationToken cancellationToken = default) => s_rows.SetRank(db, groupId, userId, rank, cancellationToken);

		// The old owner becomes an officer, owner_id follows the member of rank owner. False when the first is no longer the owner or the second no longer a member,
		// decided under the lock of the group row so an owner leaving at the same time leaves exactly one owner.
		public static async Task<bool> TransferOwnership(AppDbContext db, long groupId, long fromUserId, long toUserId, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await LockGroup(db, groupId, cancellationToken);
			bool ownerStays = await db.ChatGroupMembers.AnyAsync(m => m.GroupID == groupId && m.UserID == fromUserId && m.Rank == GroupRank.Owner, cancellationToken);
			bool targetIsMember = await db.ChatGroupMembers.AnyAsync(m => m.GroupID == groupId && m.UserID == toUserId, cancellationToken);
			if (!ownerStays || !targetIsMember)
			{
				return false;
			}

			await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == fromUserId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Rank, GroupRank.Officer), cancellationToken);
			await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == toUserId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Rank, GroupRank.Owner), cancellationToken);
			await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.OwnerID, toUserId), cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return true;
		}

		// A null name, tag or description keeps the stored one, an empty description clears it. Null when changed, clan.tag_taken when another clan holds the tag key.
		public static async Task<string?> UpdateClan(AppDbContext db, long groupId, string? name, string? tag, string? description, CancellationToken cancellationToken = default)
		{
			string? tagKey = tag == null ? null : GenOnlineService.GroupRules.TagKeyOf(tag);
			if (tagKey != null && await db.ChatGroups.AnyAsync(g => g.TagKey == tagKey && g.ID != groupId, cancellationToken))
			{
				return GenOnlineService.ErrorCodes.ClanTagTaken;
			}

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				if (name != null)
				{
					await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Name, name), cancellationToken);
				}
				if (tag != null)
				{
					await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Tag, tag).SetProperty(g => g.TagKey, tagKey), cancellationToken);
				}
				if (description != null)
				{
					string? stored = description.Length == 0 ? null : description;
					await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Description, stored), cancellationToken);
				}
				await transaction.CommitAsync(cancellationToken);
				return null;
			}
			catch (Exception ex) when (IsUniqueViolation(ex))
			{
				// another clan took the tag key between the check and the update
				return GenOnlineService.ErrorCodes.ClanTagTaken;
			}
		}

		// False when the group is gone or already has more members than the new limit, read under the lock of the group row
		public static async Task<bool> SetMemberLimit(AppDbContext db, long groupId, int limit, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			if (await LockGroup(db, groupId, cancellationToken) == null || await db.ChatGroupMembers.CountAsync(m => m.GroupID == groupId, cancellationToken) > limit)
			{
				return false;
			}

			await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.MemberLimit, (int?)limit), cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return true;
		}

		// Removes the group with its members, read positions, invites and linked roles. The stored messages stay until the retention purge.
		public static async Task Disband(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			string key = Chat.GroupConversationKey(groupId);
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await db.ChatReadMarkers.Where(r => r.Conversation == key).ExecuteDeleteAsync(cancellationToken);
			await db.ChatGroupMembers.Where(m => m.GroupID == groupId).ExecuteDeleteAsync(cancellationToken);
			await db.ChatGroups.Where(g => g.ID == groupId).ExecuteDeleteAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
		}

		// A staff group keeps the id of its creator as owner, who is not a member unless listed
		public static async Task<GroupInfo> CreateStaffGroup(AppDbContext db, long creatorId, string name, IReadOnlyCollection<string> roles, IReadOnlyCollection<long> userIds, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(DateTime.UtcNow);
			ChatGroup group = new() { Name = name, OwnerID = creatorId, CreatedAt = now, Kind = GroupKind.Staff };
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			try
			{
				db.ChatGroups.Add(group);
				await db.SaveChangesAsync(cancellationToken);
				foreach (string role in roles.Distinct(StringComparer.Ordinal))
				{
					db.ChatGroupRoles.Add(new ChatGroupRole { GroupID = group.ID, Role = role });
				}
				await db.SaveChangesAsync(cancellationToken);

				// one save per member keeps the ids in join order
				foreach (long userId in userIds.Distinct())
				{
					db.ChatGroupMembers.Add(new ChatGroupMember { GroupID = group.ID, UserID = userId, JoinedAt = now });
					await db.SaveChangesAsync(cancellationToken);
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			await transaction.CommitAsync(cancellationToken);
			return (await Chat.GetGroup(db, group.ID, cancellationToken))!;
		}

		public static async Task SetRoles(AppDbContext db, long groupId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			try
			{
				await db.ChatGroupRoles.Where(r => r.GroupID == groupId).ExecuteDeleteAsync(cancellationToken);
				foreach (string role in roles.Distinct(StringComparer.Ordinal))
				{
					db.ChatGroupRoles.Add(new ChatGroupRole { GroupID = groupId, Role = role });
				}
				await db.SaveChangesAsync(cancellationToken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			await transaction.CommitAsync(cancellationToken);
		}

		public static Task<int> UnlinkRole(AppDbContext db, string role, CancellationToken cancellationToken = default) => s_rows.UnlinkRole(db, role, cancellationToken);

		public static Task<Dictionary<long, StaffGroupState>> LoadStaffGroups(AppDbContext db, CancellationToken cancellationToken = default) => s_rows.LoadStaffGroups(db, cancellationToken);

		public static Task<List<ClanMembership>> LoadClanMemberships(AppDbContext db, CancellationToken cancellationToken = default) => s_rows.LoadClanMemberships(db, cancellationToken);

		// Error is group.full or group.invite_limit with Max the number it was measured against, else Created holds the invites made
		public sealed record InviteResult(List<ChatGroupInvite> Created, string? Error, int Max);

		// New invites only, a player already invited keeps the invite they have. The member count and the open invite count are read under a lock on the
		// group row, so two service copies cannot both fill the last place or the last invite.
		public static async Task<InviteResult> AddInvites(AppDbContext db, long groupId, long invitedBy, IReadOnlyCollection<long> userIds, DateTime utcNow, int maxOpen, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(utcNow);
			long[] ids = userIds.Distinct().ToArray();
			List<ChatGroupInvite> created = new();
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				ChatGroup? group = await LockGroup(db, groupId, cancellationToken);
				if (group == null || group.Kind != GroupKind.Clan)
				{
					return new InviteResult(created, GenOnlineService.ErrorCodes.GroupNotMember, 0);
				}

				int limit = GenOnlineService.GroupRules.MemberLimitOf(group);
				if (await db.ChatGroupMembers.CountAsync(m => m.GroupID == groupId, cancellationToken) >= limit)
				{
					return new InviteResult(created, GenOnlineService.ErrorCodes.GroupFull, limit);
				}

				// an expired row of the same player is replaced
				await db.ChatGroupInvites.Where(i => i.GroupID == groupId && ids.Contains(i.UserID) && i.ExpiresAt <= utcNow).ExecuteDeleteAsync(cancellationToken);
				HashSet<long> open = await OpenInviteTargets(db, groupId, utcNow, cancellationToken);
				long[] fresh = ids.Where(id => !open.Contains(id)).ToArray();
				if (open.Count + fresh.Length > maxOpen)
				{
					return new InviteResult(created, GenOnlineService.ErrorCodes.GroupInviteLimit, maxOpen);
				}

				foreach (long userId in fresh)
				{
					ChatGroupInvite invite = new() { GroupID = groupId, UserID = userId, InvitedBy = invitedBy, CreatedAt = now, ExpiresAt = now + InviteLifetime };
					db.ChatGroupInvites.Add(invite);
					await db.SaveChangesAsync(cancellationToken);
					created.Add(invite);
				}
				await transaction.CommitAsync(cancellationToken);
				return new InviteResult(created, null, 0);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public static Task<HashSet<long>> OpenInviteTargets(AppDbContext db, long groupId, DateTime utcNow, CancellationToken cancellationToken = default) => s_rows.OpenInviteTargets(db, groupId, utcNow, cancellationToken);

		public static Task<ChatGroupInvite?> GetOpenInvite(AppDbContext db, long groupId, long userId, DateTime utcNow, CancellationToken cancellationToken = default) => s_rows.GetOpenInvite(db, groupId, userId, utcNow, cancellationToken);

		public static Task<bool> RemoveInvite(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default) => s_rows.RemoveInvite(db, groupId, userId, cancellationToken);

		public static Task<List<OpenInvite>> GetInvitesOf(AppDbContext db, long userId, DateTime utcNow, CancellationToken cancellationToken = default) => s_rows.GetInvitesOf(db, userId, utcNow, cancellationToken);

		public static Task<List<ChatGroupInvite>> TakeExpiredInvites(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default) => s_rows.TakeExpiredInvites(db, utcNow, cancellationToken);

		public static Task<List<long>> InviteTargets(AppDbContext db, long groupId, CancellationToken cancellationToken = default) => s_rows.InviteTargets(db, groupId, cancellationToken);

		// PostgreSQL stores microseconds
		private static DateTime TruncateToMicroseconds(DateTime value) => new(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);

		// The reconcile tick announces and deletes an invite when it runs out, the purge only sweeps what it left after this grace
		public static readonly TimeSpan ExpiredInviteGrace = TimeSpan.FromDays(1);

	}
}
