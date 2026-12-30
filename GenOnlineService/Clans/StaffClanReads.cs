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

using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	public sealed record StaffClanPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
	}

	public sealed record StaffClanSummary
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string Tag { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Description { get; init; }
		public StaffClanPlayer Owner { get; init; } = new();
		public int MemberCount { get; init; }
		public int MemberLimit { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	public sealed record StaffClanList
	{
		public IReadOnlyList<StaffClanSummary> Clans { get; init; } = [];
	}

	public sealed record StaffClanMember
	{
		public StaffClanPlayer Player { get; init; } = new();
		// owner, officer or member
		public string Rank { get; init; } = "";
		public DateTime JoinedAt { get; init; }
	}

	public sealed record StaffClanInvite
	{
		public StaffClanPlayer Player { get; init; } = new();
		public StaffClanPlayer InvitedBy { get; init; } = new();
		public DateTime CreatedAt { get; init; }
		public DateTime ExpiresAt { get; init; }
	}

	public sealed record StaffClanDetail
	{
		public StaffClanSummary Clan { get; init; } = new();
		// owner first, then officers and members in join order
		public IReadOnlyList<StaffClanMember> Members { get; init; } = [];
		public IReadOnlyList<StaffClanInvite> Invites { get; init; } = [];
		// the size a clan gets when staff set none
		public int DefaultMemberLimit { get; init; }
		// whether the caller may give a tag that is kept for staff and official teams
		public bool TagsUnrestricted { get; init; }
	}

	public sealed record StaffCreateClanRequest
	{
		public string? Name { get; init; }
		public string? Tag { get; init; }
		public string? Description { get; init; }
		// the player who becomes the owner, who must be in no clan
		[JsonPropertyName("owner_id")]
		public long OwnerId { get; init; }
	}

	// Reads, and the staff pages change clans through /api/v1/groups with groups.manage as players do
	public sealed class StaffClanReads
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly GroupRepository m_groups;
		private readonly Names.DisplayNameRepository m_names;

		public StaffClanReads(IDbContextFactory<AppDbContext> dbFactory, GroupRepository groups, Names.DisplayNameRepository names)
		{
			m_dbFactory = dbFactory;
			m_groups = groups;
			m_names = names;
		}

		public const int MaximumQueryLength = 64;

		private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

		public static string RankName(GroupRank rank) => rank.ToString().ToLowerInvariant();

		private static StaffClanPlayer Player(long id, IReadOnlyDictionary<long, (string Name, int Tag)> names)
			=> names.TryGetValue(id, out (string Name, int Tag) name) ? new StaffClanPlayer { Id = id, Name = name.Name, Tag = PlayerTags.Of(name.Tag) } : new StaffClanPlayer { Id = id };

		public async Task<(StaffClanList List, int Total)> ListAsync(string? query, OffsetPage page, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			(List<ChatGroup> clans, int total) = await m_groups.FindClans(db, query, page.Skip, page.PerPage, cancellationToken);
			Dictionary<long, int> counts = await m_groups.MemberCounts(db, clans.Select(g => g.ID).ToArray(), cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await m_names.GetBulk(db, clans.Select(g => g.OwnerID).Distinct().ToList());
			return (new StaffClanList { Clans = clans.Select(g => Summary(g, counts.GetValueOrDefault(g.ID), names)).ToArray() }, total);
		}

		private static StaffClanSummary Summary(ChatGroup group, int memberCount, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new()
		{
			Id = group.ID,
			Name = group.Name ?? String.Empty,
			Tag = group.Tag ?? String.Empty,
			Description = String.IsNullOrEmpty(group.Description) ? null : group.Description,
			Owner = Player(group.OwnerID, names),
			MemberCount = memberCount,
			MemberLimit = GroupRules.MemberLimitOf(group),
			CreatedAt = Utc(group.CreatedAt)
		};

		public async Task<StaffClanDetail?> GetAsync(long clanID, bool tagsUnrestricted, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			ChatGroup? group = await m_groups.FindClan(db, clanID, cancellationToken);
			if (group == null)
			{
				return null;
			}
			List<ChatGroupMember> members = (await m_groups.MembersOf(db, clanID, cancellationToken)).OrderByDescending(m => m.Rank).ThenBy(m => m.ID).ToList();
			List<ChatGroupInvite> invites = await m_groups.OpenInvitesOf(db, clanID, DateTime.UtcNow, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await m_names.GetBulk(db,
				members.Select(m => m.UserID).Concat(invites.SelectMany(i => new[] { i.UserID, i.InvitedBy })).Append(group.OwnerID).Distinct().ToList());
			return new StaffClanDetail
			{
				Clan = Summary(group, members.Count, names),
				Members = members.Select(m => new StaffClanMember { Player = Player(m.UserID, names), Rank = RankName(m.Rank), JoinedAt = Utc(m.JoinedAt) }).ToArray(),
				Invites = invites.Select(i => new StaffClanInvite { Player = Player(i.UserID, names), InvitedBy = Player(i.InvitedBy, names), CreatedAt = Utc(i.CreatedAt), ExpiresAt = Utc(i.ExpiresAt) }).ToArray(),
				DefaultMemberLimit = GroupRules.ClanMaxMembers,
				TagsUnrestricted = tagsUnrestricted
			};
		}
	}
}
