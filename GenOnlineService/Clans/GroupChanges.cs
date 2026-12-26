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
	// The changes of a group that must be stored together: each opens its transaction, takes the lock of the group row where two service copies
	// could race, and stores through the repository. Who may ask for a change is decided by the services
	public sealed class GroupChanges
	{
		private readonly GroupRepository m_rows;

		public GroupChanges(GroupRepository rows) => m_rows = rows;

		public async Task<GroupInfo> CreateGroup(AppDbContext db, long ownerId, string? name, IReadOnlyList<long> memberIds, CancellationToken cancellationToken = default)
		{
			if (name != null && (name.Length == 0 || name.Length > Chat.MaximumGroupNameLength))
			{
				throw new ArgumentOutOfRangeException(nameof(name));
			}

			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			List<long> members = new() { ownerId };
			members.AddRange(memberIds.Where(id => id != ownerId).Distinct());

			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			ChatGroup group = new() { Name = name, OwnerID = ownerId, CreatedAt = now };
			try
			{
				await m_rows.Add(db, group, cancellationToken);

				// one save per member keeps the ids in join order
				foreach (long userId in members)
				{
					await m_rows.AddMember(db, new ChatGroupMember { GroupID = group.ID, UserID = userId, JoinedAt = now, Rank = userId == ownerId ? GroupRank.Owner : GroupRank.Member }, cancellationToken);
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			await transaction.CommitAsync(cancellationToken);
			return new GroupInfo(group, members, members.ToDictionary(id => id, id => id == ownerId ? GroupRank.Owner : GroupRank.Member));
		}

		// Passes ownership on and deletes the group when nobody is left. A staff group is never deleted and never changes owner, its audience is its roles too.
		public async Task<GroupLeaveResult> LeaveGroup(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			GroupLeaveResult result = await LeaveWithin(db, groupId, userId, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return result;
		}

		// The same inside the transaction of the caller, for the account erasure
		internal async Task<GroupLeaveResult> LeaveWithin(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken)
		{
			// one change of the members and owner of the group at a time across service copies
			await m_rows.LockGroup(db, groupId, cancellationToken);
			if (!await m_rows.RemoveMember(db, groupId, userId, cancellationToken))
			{
				return new GroupLeaveResult(false, await m_rows.GetGroup(db, groupId, cancellationToken));
			}

			// a member who left keeps no read position, the history is theirs again only when added back
			await m_rows.RemoveReadPosition(db, groupId, userId, cancellationToken);

			if (await m_rows.KindOf(db, groupId, cancellationToken) == GroupKind.Staff)
			{
				return new GroupLeaveResult(true, await m_rows.GetGroup(db, groupId, cancellationToken));
			}

			List<ChatGroupMember> remaining = await m_rows.MembersOf(db, groupId, cancellationToken);
			if (remaining.Count == 0)
			{
				// the stored messages stay until the normal retention purge, the invites and linked roles go with the group row
				await m_rows.Delete(db, groupId, cancellationToken);
				return new GroupLeaveResult(true, null);
			}

			if (!remaining.Any(m => m.Rank == GroupRank.Owner))
			{
				// the oldest officer, else the oldest member
				long newOwner = GroupRules.NextOwner(remaining.Select(m => (m.UserID, m.Rank, m.ID))) ?? remaining[0].UserID;
				await m_rows.SetRank(db, groupId, newOwner, GroupRank.Owner, cancellationToken);
				await m_rows.SetOwner(db, groupId, newOwner, cancellationToken);
			}
			return new GroupLeaveResult(true, await m_rows.GetGroup(db, groupId, cancellationToken));
		}

		public async Task<GroupStore.ClanResult> CreateClan(AppDbContext db, long ownerId, string name, string tag, string description, int memberLimit, CancellationToken cancellationToken = default)
		{
			string tagKey = GroupRules.TagKeyOf(tag);
			if (await m_rows.IsInAClan(db, ownerId, cancellationToken))
			{
				return new GroupStore.ClanResult(null, ErrorCodes.ClanAlreadyMember);
			}
			if (await m_rows.IsTagTaken(db, tagKey, 0, cancellationToken))
			{
				return new GroupStore.ClanResult(null, ErrorCodes.ClanTagTaken);
			}

			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			ChatGroup group = new() { Name = name, OwnerID = ownerId, CreatedAt = now, Kind = GroupKind.Clan, Tag = tag, TagKey = tagKey, Description = description.Length == 0 ? null : description, MemberLimit = memberLimit };
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				await m_rows.Add(db, group, cancellationToken);
				await m_rows.AddMember(db, new ChatGroupMember { GroupID = group.ID, UserID = ownerId, JoinedAt = now, Rank = GroupRank.Owner, ClanSlot = true }, cancellationToken);
				await transaction.CommitAsync(cancellationToken);
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another request won a unique row between the check and the insert
				db.ChangeTracker.Clear();
				return new GroupStore.ClanResult(null, await m_rows.IsInAClan(db, ownerId, cancellationToken)
					? ErrorCodes.ClanAlreadyMember
					: ErrorCodes.ClanTagTaken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			return new GroupStore.ClanResult(await m_rows.GetGroup(db, group.ID, cancellationToken), null);
		}

		// Null when added. clan.already_member when the unique clan slot refused the player, group.full when the clan holds its limit: the count is read under
		// a lock on the group row, so two service copies cannot both take the last place.
		public async Task<string?> AddClanMember(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			if (await m_rows.IsInAClan(db, userId, cancellationToken))
			{
				return ErrorCodes.ClanAlreadyMember;
			}

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				ChatGroup? group = await m_rows.LockGroup(db, groupId, cancellationToken);
				if (group == null || group.Kind != GroupKind.Clan)
				{
					return ErrorCodes.GroupInviteMissing;
				}
				if (await m_rows.MemberCount(db, groupId, cancellationToken) >= GroupRules.MemberLimitOf(group))
				{
					return ErrorCodes.GroupFull;
				}

				await m_rows.AddMember(db, new ChatGroupMember { GroupID = groupId, UserID = userId, JoinedAt = Chat.TruncateToMicroseconds(DateTime.UtcNow), Rank = GroupRank.Member, ClanSlot = true }, cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return null;
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				return ErrorCodes.ClanAlreadyMember;
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// The old owner becomes an officer, owner_id follows the member of rank owner. False when the first is no longer the owner or the second no longer a member,
		// decided under the lock of the group row so an owner leaving at the same time leaves exactly one owner.
		public async Task<bool> TransferOwnership(AppDbContext db, long groupId, long fromUserId, long toUserId, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await m_rows.LockGroup(db, groupId, cancellationToken);
			bool ownerStays = await m_rows.HoldsRank(db, groupId, fromUserId, GroupRank.Owner, cancellationToken);
			bool targetIsMember = await m_rows.IsGroupMember(db, groupId, toUserId, cancellationToken);
			if (!ownerStays || !targetIsMember)
			{
				return false;
			}

			await m_rows.SetRank(db, groupId, fromUserId, GroupRank.Officer, cancellationToken);
			await m_rows.SetRank(db, groupId, toUserId, GroupRank.Owner, cancellationToken);
			await m_rows.SetOwner(db, groupId, toUserId, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return true;
		}

		// A null name, tag or description keeps the stored one, an empty description clears it. Null when changed, clan.tag_taken when another clan holds the tag key.
		public async Task<string?> UpdateClan(AppDbContext db, long groupId, string? name, string? tag, string? description, CancellationToken cancellationToken = default)
		{
			string? tagKey = tag == null ? null : GroupRules.TagKeyOf(tag);
			if (tagKey != null && await m_rows.IsTagTaken(db, tagKey, groupId, cancellationToken))
			{
				return ErrorCodes.ClanTagTaken;
			}

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				if (name != null)
				{
					await m_rows.RenameGroup(db, groupId, name, cancellationToken);
				}
				if (tag != null)
				{
					await m_rows.SetTag(db, groupId, tag, tagKey!, cancellationToken);
				}
				if (description != null)
				{
					string? stored = description.Length == 0 ? null : description;
					await m_rows.SetDescription(db, groupId, stored, cancellationToken);
				}
				await transaction.CommitAsync(cancellationToken);
				return null;
			}
			catch (Exception ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another clan took the tag key between the check and the update
				return ErrorCodes.ClanTagTaken;
			}
		}

		// False when the group is gone or already has more members than the new limit, read under the lock of the group row
		public async Task<bool> SetMemberLimit(AppDbContext db, long groupId, int limit, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			if (await m_rows.LockGroup(db, groupId, cancellationToken) == null || await m_rows.MemberCount(db, groupId, cancellationToken) > limit)
			{
				return false;
			}

			await m_rows.SetMemberLimit(db, groupId, limit, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return true;
		}

		// Removes the group with its members, read positions, invites and linked roles. The stored messages stay until the retention purge.
		public async Task Disband(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await m_rows.RemoveReadPositions(db, groupId, cancellationToken);
			await m_rows.RemoveMembers(db, groupId, cancellationToken);
			await m_rows.Delete(db, groupId, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
		}

		// A staff group keeps the id of its creator as owner, who is not a member unless listed
		public async Task<GroupInfo> CreateStaffGroup(AppDbContext db, long creatorId, string name, IReadOnlyCollection<string> roles, IReadOnlyCollection<long> userIds, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
			ChatGroup group = new() { Name = name, OwnerID = creatorId, CreatedAt = now, Kind = GroupKind.Staff };
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			try
			{
				await m_rows.Add(db, group, cancellationToken);
				await m_rows.AddRoles(db, group.ID, roles, cancellationToken);

				// one save per member keeps the ids in join order
				foreach (long userId in userIds.Distinct())
				{
					await m_rows.AddMember(db, new ChatGroupMember { GroupID = group.ID, UserID = userId, JoinedAt = now }, cancellationToken);
				}
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			await transaction.CommitAsync(cancellationToken);
			return (await m_rows.GetGroup(db, group.ID, cancellationToken))!;
		}

		public async Task SetRoles(AppDbContext db, long groupId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			try
			{
				await m_rows.RemoveRoles(db, groupId, cancellationToken);
				await m_rows.AddRoles(db, groupId, roles, cancellationToken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			await transaction.CommitAsync(cancellationToken);
		}

		// New invites only, a player already invited keeps the invite they have. The member count and the open invite count are read under a lock on the
		// group row, so two service copies cannot both fill the last place or the last invite.
		public async Task<GroupStore.InviteResult> AddInvites(AppDbContext db, long groupId, long invitedBy, IReadOnlyCollection<long> userIds, DateTime utcNow, int maxOpen, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(utcNow);
			long[] ids = userIds.Distinct().ToArray();
			List<ChatGroupInvite> created = new();
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				ChatGroup? group = await m_rows.LockGroup(db, groupId, cancellationToken);
				if (group == null || group.Kind != GroupKind.Clan)
				{
					return new GroupStore.InviteResult(created, ErrorCodes.GroupNotMember, 0);
				}

				int limit = GroupRules.MemberLimitOf(group);
				if (await m_rows.MemberCount(db, groupId, cancellationToken) >= limit)
				{
					return new GroupStore.InviteResult(created, ErrorCodes.GroupFull, limit);
				}

				// an expired row of the same player is replaced
				await m_rows.RemoveExpiredInvites(db, groupId, ids, utcNow, cancellationToken);
				HashSet<long> open = await m_rows.OpenInviteTargets(db, groupId, utcNow, cancellationToken);
				long[] fresh = ids.Where(id => !open.Contains(id)).ToArray();
				if (open.Count + fresh.Length > maxOpen)
				{
					return new GroupStore.InviteResult(created, ErrorCodes.GroupInviteLimit, maxOpen);
				}

				foreach (long userId in fresh)
				{
					ChatGroupInvite invite = new() { GroupID = groupId, UserID = userId, InvitedBy = invitedBy, CreatedAt = now, ExpiresAt = now + GroupStore.InviteLifetime };
					await m_rows.AddInvite(db, invite, cancellationToken);
					created.Add(invite);
				}
				await transaction.CommitAsync(cancellationToken);
				return new GroupStore.InviteResult(created, null, 0);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}
	}
}
