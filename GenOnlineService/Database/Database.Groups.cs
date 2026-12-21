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
		// The group of the player's clan slot, null when they are in no clan
		public static Task<long?> ClanOf(AppDbContext db, long userID) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userID && m.ClanSlot == true).Select(m => (long?)m.GroupID).FirstOrDefaultAsync();

		public static Task<List<ChatGroupMember>> MembersOf(AppDbContext db, long groupID) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == groupID).OrderBy(m => m.ID).ToListAsync();

		public static Task<List<ChatGroupInvite>> OpenInvitesOf(AppDbContext db, long groupID, DateTime now) =>
			db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupID && i.ExpiresAt > now).OrderBy(i => i.CreatedAt).ToListAsync();

		public static Task<int> OpenInviteCountOf(AppDbContext db, long userID, DateTime now) =>
			db.ChatGroupInvites.AsNoTracking().CountAsync(i => i.UserID == userID && i.ExpiresAt > now);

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

		// Locks the group row until the transaction ends, so changes of its members and owner from every service copy run one at a time
		internal static async Task<ChatGroup?> LockGroup(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			List<ChatGroup> rows = await db.ChatGroups.FromSqlRaw("SELECT * FROM chat_groups WHERE id = {0} FOR UPDATE", groupId).AsNoTracking().ToListAsync(cancellationToken);
			return rows.FirstOrDefault();
		}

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

		public static Task<bool> IsInAClan(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AnyAsync(m => m.UserID == userId && m.ClanSlot == true, cancellationToken);

		public static async Task<HashSet<long>> UsersInAClan(AppDbContext db, IReadOnlyCollection<long> userIds, CancellationToken cancellationToken = default)
		{
			long[] ids = userIds.ToArray();
			return (await db.ChatGroupMembers.AsNoTracking().Where(m => m.ClanSlot == true && ids.Contains(m.UserID)).Select(m => m.UserID).ToListAsync(cancellationToken)).ToHashSet();
		}

		public static async Task<bool> SetRank(AppDbContext db, long groupId, long userId, GroupRank rank, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == userId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Rank, rank), cancellationToken) > 0;
		}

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

		// A role that is deleted leaves every staff group it was linked to
		public static Task<int> UnlinkRole(AppDbContext db, string role, CancellationToken cancellationToken = default) =>
			db.ChatGroupRoles.Where(r => r.Role == role).ExecuteDeleteAsync(cancellationToken);

		public static async Task<Dictionary<long, HashSet<string>>> LoadLinkedRoles(AppDbContext db, CancellationToken cancellationToken = default)
		{
			var rows = await db.ChatGroupRoles.AsNoTracking().Select(r => new { r.GroupID, r.Role }).ToListAsync(cancellationToken);
			return rows.GroupBy(r => r.GroupID).ToDictionary(g => g.Key, g => g.Select(r => r.Role).ToHashSet(StringComparer.Ordinal));
		}

		// Every staff group with its explicit members and linked roles
		public static async Task<Dictionary<long, StaffGroupState>> LoadStaffGroups(AppDbContext db, CancellationToken cancellationToken = default)
		{
			List<long> ids = await db.ChatGroups.AsNoTracking().Where(g => g.Kind == GroupKind.Staff).Select(g => g.ID).ToListAsync(cancellationToken);
			if (ids.Count == 0)
			{
				return new Dictionary<long, StaffGroupState>();
			}

			var members = await db.ChatGroupMembers.AsNoTracking().Where(m => ids.Contains(m.GroupID)).Select(m => new { m.GroupID, m.UserID }).ToListAsync(cancellationToken);
			var roles = await db.ChatGroupRoles.AsNoTracking().Where(r => ids.Contains(r.GroupID)).Select(r => new { r.GroupID, r.Role }).ToListAsync(cancellationToken);
			return ids.ToDictionary(id => id, id => new StaffGroupState(
				members.Where(m => m.GroupID == id).Select(m => m.UserID).ToHashSet(),
				roles.Where(r => r.GroupID == id).Select(r => r.Role).ToHashSet(StringComparer.Ordinal)));
		}

		public static async Task<List<ClanMembership>> LoadClanMemberships(AppDbContext db, CancellationToken cancellationToken = default)
		{
			return await (from m in db.ChatGroupMembers.AsNoTracking()
				join g in db.ChatGroups.AsNoTracking() on m.GroupID equals g.ID
				where m.ClanSlot == true && g.Tag != null
				select new ClanMembership(m.UserID, g.ID, g.Tag!)).ToListAsync(cancellationToken);
		}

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

		public static async Task<HashSet<long>> OpenInviteTargets(AppDbContext db, long groupId, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			return (await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupId && i.ExpiresAt > utcNow).Select(i => i.UserID).ToListAsync(cancellationToken)).ToHashSet();
		}

		public static Task<ChatGroupInvite?> GetOpenInvite(AppDbContext db, long groupId, long userId, DateTime utcNow, CancellationToken cancellationToken = default) =>
			db.ChatGroupInvites.AsNoTracking().FirstOrDefaultAsync(i => i.GroupID == groupId && i.UserID == userId && i.ExpiresAt > utcNow, cancellationToken);

		public static async Task<bool> RemoveInvite(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupInvites.Where(i => i.GroupID == groupId && i.UserID == userId).ExecuteDeleteAsync(cancellationToken) > 0;
		}

		public static async Task<List<OpenInvite>> GetInvitesOf(AppDbContext db, long userId, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			var rows = await (from i in db.ChatGroupInvites.AsNoTracking()
				join g in db.ChatGroups.AsNoTracking() on i.GroupID equals g.ID
				where i.UserID == userId && i.ExpiresAt > utcNow
				orderby i.CreatedAt
				select new { Invite = i, Group = g }).ToListAsync(cancellationToken);
			return rows.Select(r => new OpenInvite(r.Invite, r.Group)).ToList();
		}

		// Deletes the invites that ran out and returns the ones this call deleted, so with several service copies each invite is announced by exactly one
		public static async Task<List<ChatGroupInvite>> TakeExpiredInvites(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			List<ChatGroupInvite> expired = await db.ChatGroupInvites.AsNoTracking().Where(i => i.ExpiresAt <= utcNow).ToListAsync(cancellationToken);
			List<ChatGroupInvite> taken = new();
			foreach (ChatGroupInvite invite in expired)
			{
				if (await db.ChatGroupInvites.Where(i => i.GroupID == invite.GroupID && i.UserID == invite.UserID && i.ExpiresAt == invite.ExpiresAt).ExecuteDeleteAsync(cancellationToken) > 0)
				{
					taken.Add(invite);
				}
			}
			return taken;
		}

		// The open invites of a clan, for telling the invitees when the clan goes
		public static async Task<List<long>> InviteTargets(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupId).Select(i => i.UserID).ToListAsync(cancellationToken);
		}

		// PostgreSQL stores microseconds
		private static DateTime TruncateToMicroseconds(DateTime value) => new(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);

		// The reconcile tick announces and deletes an invite when it runs out, the purge only sweeps what it left after this grace
		public static readonly TimeSpan ExpiredInviteGrace = TimeSpan.FromDays(1);

		public static async Task<int> PurgeExpiredInvites(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - ExpiredInviteGrace;
			return await db.ChatGroupInvites.Where(i => i.ExpiresAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}
	}
}
