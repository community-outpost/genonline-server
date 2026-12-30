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
using System.Globalization;

namespace GenOnlineService
{
	// Friend group chats, clans and staff groups with their members, invites and linked roles; every method works on the caller's context
	public sealed class GroupRepository
	{
		public async Task<GroupInfo?> GetGroup(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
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
		public async Task<List<GroupInfo>> GetGroupsOf(AppDbContext db, long userId, IReadOnlyCollection<string>? userRoles = null, CancellationToken cancellationToken = default)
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
		public async Task<bool> IsGroupMember(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupMembers.AnyAsync(m => m.GroupID == groupId && m.UserID == userId, cancellationToken);
		}

		// Chat for a group that does not exist
		public Task<GroupKind> KindOf(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroups.AsNoTracking().Where(g => g.ID == groupId).Select(g => g.Kind).FirstOrDefaultAsync(cancellationToken);

		// Whether one of the roles is linked to the staff group
		public Task<bool> IsLinkedToAny(AppDbContext db, long groupId, IReadOnlyCollection<string> roles) =>
			db.ChatGroupRoles.AnyAsync(r => r.GroupID == groupId && roles.Contains(r.Role));

		// Skips current members; the caller checks the size limit.
		public async Task AddGroupMembers(AppDbContext db, long groupId, IReadOnlyList<long> userIds, CancellationToken cancellationToken = default)
		{
			DateTime now = Chat.TruncateToMicroseconds(DateTime.UtcNow);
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

		public async Task<bool> RenameGroup(AppDbContext db, long groupId, string? name, CancellationToken cancellationToken = default)
		{
			if (name != null && (name.Length == 0 || name.Length > Chat.MaximumGroupNameLength))
			{
				throw new ArgumentOutOfRangeException(nameof(name));
			}

			return await db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Name, name), cancellationToken) > 0;
		}

		// The group of the player's clan slot, null when they are in no clan
		public Task<long?> ClanOf(AppDbContext db, long userID) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userID && m.ClanSlot == true).Select(m => (long?)m.GroupID).FirstOrDefaultAsync();

		public Task<List<ChatGroupMember>> MembersOf(AppDbContext db, long groupID, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == groupID).OrderBy(m => m.ID).ToListAsync(cancellationToken);

		public Task<List<ChatGroupInvite>> OpenInvitesOf(AppDbContext db, long groupID, DateTime now, CancellationToken cancellationToken = default) =>
			db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupID && i.ExpiresAt > now).OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken);

		public Task<int> OpenInviteCountOf(AppDbContext db, long userID, DateTime now) =>
			db.ChatGroupInvites.AsNoTracking().CountAsync(i => i.UserID == userID && i.ExpiresAt > now);

		// Locks the group row until the transaction ends, so changes of its members and owner from every service copy run one at a time
		internal async Task<ChatGroup?> LockGroup(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			List<ChatGroup> rows = await db.ChatGroups.FromSqlRaw("SELECT * FROM chat_groups WHERE id = {0} FOR UPDATE", groupId).AsNoTracking().ToListAsync(cancellationToken);
			return rows.FirstOrDefault();
		}

		public Task<bool> IsInAClan(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AnyAsync(m => m.UserID == userId && m.ClanSlot == true, cancellationToken);

		public async Task<HashSet<long>> UsersInAClan(AppDbContext db, IReadOnlyCollection<long> userIds, CancellationToken cancellationToken = default)
		{
			long[] ids = userIds.ToArray();
			return (await db.ChatGroupMembers.AsNoTracking().Where(m => m.ClanSlot == true && ids.Contains(m.UserID)).Select(m => m.UserID).ToListAsync(cancellationToken)).ToHashSet();
		}

		public async Task<bool> SetRank(AppDbContext db, long groupId, long userId, GroupRank rank, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == userId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Rank, rank), cancellationToken) > 0;
		}

		// A role that is deleted leaves every staff group it was linked to
		public Task<int> UnlinkRole(AppDbContext db, string role, CancellationToken cancellationToken = default) =>
			db.ChatGroupRoles.Where(r => r.Role == role).ExecuteDeleteAsync(cancellationToken);

		// Every staff group with its explicit members and linked roles
		public async Task<Dictionary<long, StaffGroupState>> LoadStaffGroups(AppDbContext db, CancellationToken cancellationToken = default)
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

		public async Task<List<GroupStore.ClanMembership>> LoadClanMemberships(AppDbContext db, CancellationToken cancellationToken = default)
		{
			return await (from m in db.ChatGroupMembers.AsNoTracking()
				join g in db.ChatGroups.AsNoTracking() on m.GroupID equals g.ID
				where m.ClanSlot == true && g.Tag != null
				select new GroupStore.ClanMembership(m.UserID, g.ID, g.Tag!)).ToListAsync(cancellationToken);
		}

		public async Task<HashSet<long>> OpenInviteTargets(AppDbContext db, long groupId, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			return (await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupId && i.ExpiresAt > utcNow).Select(i => i.UserID).ToListAsync(cancellationToken)).ToHashSet();
		}

		public Task<ChatGroupInvite?> GetOpenInvite(AppDbContext db, long groupId, long userId, DateTime utcNow, CancellationToken cancellationToken = default) =>
			db.ChatGroupInvites.AsNoTracking().FirstOrDefaultAsync(i => i.GroupID == groupId && i.UserID == userId && i.ExpiresAt > utcNow, cancellationToken);

		public async Task<bool> RemoveInvite(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupInvites.Where(i => i.GroupID == groupId && i.UserID == userId).ExecuteDeleteAsync(cancellationToken) > 0;
		}

		public async Task<List<GroupStore.OpenInvite>> GetInvitesOf(AppDbContext db, long userId, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			var rows = await (from i in db.ChatGroupInvites.AsNoTracking()
				join g in db.ChatGroups.AsNoTracking() on i.GroupID equals g.ID
				where i.UserID == userId && i.ExpiresAt > utcNow
				orderby i.CreatedAt
				select new { Invite = i, Group = g }).ToListAsync(cancellationToken);
			return rows.Select(r => new GroupStore.OpenInvite(r.Invite, r.Group)).ToList();
		}

		// Deletes the invites that ran out and returns the ones this call deleted, so with several service copies each invite is announced by exactly one
		public async Task<List<ChatGroupInvite>> TakeExpiredInvites(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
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
		public async Task<List<long>> InviteTargets(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			return await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == groupId).Select(i => i.UserID).ToListAsync(cancellationToken);
		}

		public async Task<int> PurgeExpiredInvites(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime cutoff = utcNow - GroupStore.ExpiredInviteGrace;
			return await db.ChatGroupInvites.Where(i => i.ExpiresAt < cutoff).ExecuteDeleteAsync(cancellationToken);
		}

		// Whether a group other than the given one holds the tag key
		public Task<bool> IsTagTaken(AppDbContext db, string tagKey, long exceptGroupId, CancellationToken cancellationToken = default) =>
			db.ChatGroups.AnyAsync(g => g.TagKey == tagKey && g.ID != exceptGroupId, cancellationToken);

		public Task<int> MemberCount(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.CountAsync(m => m.GroupID == groupId, cancellationToken);

		public Task<bool> HoldsRank(AppDbContext db, long groupId, long userId, GroupRank rank, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AnyAsync(m => m.GroupID == groupId && m.UserID == userId && m.Rank == rank, cancellationToken);

		// The stored rows below stay tracked until the caller clears its context
		public async Task Add(AppDbContext db, ChatGroup group, CancellationToken cancellationToken = default)
		{
			db.ChatGroups.Add(group);
			await db.SaveChangesAsync(cancellationToken);
		}

		public async Task AddMember(AppDbContext db, ChatGroupMember member, CancellationToken cancellationToken = default)
		{
			db.ChatGroupMembers.Add(member);
			await db.SaveChangesAsync(cancellationToken);
		}

		public async Task AddRoles(AppDbContext db, long groupId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
		{
			foreach (string role in roles.Distinct(StringComparer.Ordinal))
			{
				db.ChatGroupRoles.Add(new ChatGroupRole { GroupID = groupId, Role = role });
			}
			await db.SaveChangesAsync(cancellationToken);
		}

		public async Task AddInvite(AppDbContext db, ChatGroupInvite invite, CancellationToken cancellationToken = default)
		{
			db.ChatGroupInvites.Add(invite);
			await db.SaveChangesAsync(cancellationToken);
		}

		// The owner named on the group; the rank of the member is set beside it
		public Task SetOwner(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default) =>
			db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.OwnerID, userId), cancellationToken);

		public Task SetTag(AppDbContext db, long groupId, string tag, string tagKey, CancellationToken cancellationToken = default) =>
			db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Tag, tag).SetProperty(g => g.TagKey, tagKey), cancellationToken);

		public Task SetDescription(AppDbContext db, long groupId, string? description, CancellationToken cancellationToken = default) =>
			db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.Description, description), cancellationToken);

		public Task SetMemberLimit(AppDbContext db, long groupId, int limit, CancellationToken cancellationToken = default) =>
			db.ChatGroups.Where(g => g.ID == groupId).ExecuteUpdateAsync(s => s.SetProperty(g => g.MemberLimit, (int?)limit), cancellationToken);

		// The invites and linked roles go with the group row
		public Task Delete(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroups.Where(g => g.ID == groupId).ExecuteDeleteAsync(cancellationToken);

		public async Task<bool> RemoveMember(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default) =>
			await db.ChatGroupMembers.Where(m => m.GroupID == groupId && m.UserID == userId).ExecuteDeleteAsync(cancellationToken) > 0;

		public Task RemoveMembers(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.Where(m => m.GroupID == groupId).ExecuteDeleteAsync(cancellationToken);

		public Task RemoveRoles(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroupRoles.Where(r => r.GroupID == groupId).ExecuteDeleteAsync(cancellationToken);

		public Task RemoveReadPosition(AppDbContext db, long groupId, long userId, CancellationToken cancellationToken = default)
		{
			string key = Chat.GroupConversationKey(groupId);
			return db.ChatReadMarkers.Where(r => r.UserID == userId && r.Conversation == key).ExecuteDeleteAsync(cancellationToken);
		}

		public Task RemoveReadPositions(AppDbContext db, long groupId, CancellationToken cancellationToken = default)
		{
			string key = Chat.GroupConversationKey(groupId);
			return db.ChatReadMarkers.Where(r => r.Conversation == key).ExecuteDeleteAsync(cancellationToken);
		}

		public Task RemoveExpiredInvites(AppDbContext db, long groupId, long[] userIds, DateTime utcNow, CancellationToken cancellationToken = default) =>
			db.ChatGroupInvites.Where(i => i.GroupID == groupId && userIds.Contains(i.UserID) && i.ExpiresAt <= utcNow).ExecuteDeleteAsync(cancellationToken);

		// A number matches a clan id or the account id of a member, text matches part of the name or tag or a tag that looks the same
		private static IQueryable<ChatGroup> Search(AppDbContext db, string? query)
		{
			IQueryable<ChatGroup> clans = db.ChatGroups.AsNoTracking().Where(g => g.Kind == GroupKind.Clan);
			string text = (query ?? String.Empty).Trim();
			if (text.Length == 0)
			{
				return clans;
			}
			if (Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
			{
				return clans.Where(g => g.ID == id || db.ChatGroupMembers.Any(m => m.GroupID == g.ID && m.UserID == id && m.ClanSlot == true));
			}
			string lower = text.ToLowerInvariant();
			string key = GroupRules.TagKeyOf(text);
			return clans.Where(g => g.Name!.ToLower().Contains(lower) || g.Tag!.ToLower().Contains(lower) || g.TagKey == key);
		}

		// One page of the clans by name with the number a search finds in all
		public async Task<(List<ChatGroup> Clans, int Total)> FindClans(AppDbContext db, string? query, int skip, int take, CancellationToken cancellationToken = default)
		{
			IQueryable<ChatGroup> found = Search(db, query);
			int total = await found.CountAsync(cancellationToken);
			return (await found.OrderBy(g => g.Name).ThenBy(g => g.ID).Skip(skip).Take(take).ToListAsync(cancellationToken), total);
		}

		public Task<ChatGroup?> FindClan(AppDbContext db, long groupId, CancellationToken cancellationToken = default) =>
			db.ChatGroups.AsNoTracking().FirstOrDefaultAsync(g => g.ID == groupId && g.Kind == GroupKind.Clan, cancellationToken);

		public Task<Dictionary<long, int>> MemberCounts(AppDbContext db, long[] groupIds, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => groupIds.Contains(m.GroupID)).GroupBy(m => m.GroupID)
				.Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

		// Invites to the user and those the user sent
		public Task<int> DeleteInvitesOf(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.ChatGroupInvites.Where(i => i.UserID == userId || i.InvitedBy == userId).ExecuteDeleteAsync(cancellationToken);

		public Task<List<long>> GroupIDsOf(AppDbContext db, long userId, CancellationToken cancellationToken = default) =>
			db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userId).Select(m => m.GroupID).ToListAsync(cancellationToken);
	}
}
