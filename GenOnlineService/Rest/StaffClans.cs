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
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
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
	public static class StaffClanReads
	{
		public const int MaximumQueryLength = 64;

		private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

		public static string RankName(GroupRank rank) => rank.ToString().ToLowerInvariant();

		private static StaffClanPlayer Player(long id, IReadOnlyDictionary<long, (string Name, int Tag)> names)
			=> names.TryGetValue(id, out (string Name, int Tag) name) ? new StaffClanPlayer { Id = id, Name = name.Name, Tag = PlayerTags.Of(name.Tag) } : new StaffClanPlayer { Id = id };

		// A number matches a clan id or the account id of a member, text matches part of the name or tag or a tag that looks the same
		public static IQueryable<ChatGroup> Search(AppDbContext db, string? query)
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

		public static async Task<(StaffClanList List, int Total)> ListAsync(AppDbContext db, string? query, OffsetPage page, CancellationToken cancellationToken)
		{
			IQueryable<ChatGroup> found = Search(db, query);
			int total = await found.CountAsync(cancellationToken);
			List<ChatGroup> clans = await found.OrderBy(g => g.Name).ThenBy(g => g.ID).Skip(page.Skip).Take(page.PerPage).ToListAsync(cancellationToken);
			long[] ids = clans.Select(g => g.ID).ToArray();
			Dictionary<long, int> counts = await db.ChatGroupMembers.AsNoTracking().Where(m => ids.Contains(m.GroupID)).GroupBy(m => m.GroupID)
				.Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, clans.Select(g => g.OwnerID).Distinct().ToList());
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

		public static async Task<StaffClanDetail?> GetAsync(AppDbContext db, long clanID, bool tagsUnrestricted, CancellationToken cancellationToken)
		{
			ChatGroup? group = await db.ChatGroups.AsNoTracking().FirstOrDefaultAsync(g => g.ID == clanID && g.Kind == GroupKind.Clan, cancellationToken);
			if (group == null)
			{
				return null;
			}
			List<ChatGroupMember> members = await db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == clanID).OrderByDescending(m => m.Rank).ThenBy(m => m.ID).ToListAsync(cancellationToken);
			DateTime now = DateTime.UtcNow;
			List<ChatGroupInvite> invites = await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == clanID && i.ExpiresAt > now).OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db,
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

	[ApiController]
	[AllowSignInCookie]
	[RequirePermission(Permissions.GroupsManage)]
	public sealed class StaffClansController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;
		private readonly ClanService m_clans;

		public StaffClansController(IDbContextFactory<AppDbContext> dbFactory, ClanService clans, IAuthorizationService authorization)
		{
			m_clans = clans;
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		[EndpointSummary("Lists the clans by name, or those a search finds.")]
		[EndpointDescription("query: a number finds the clan with that id and the clan of the account with that id; text finds clans whose name or tag holds it, and a tag that looks the same. Paged (page, per_page up to 100, X-Total).")]
		[ProducesResponseType<StaffClanList>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/clans")]
		public async Task<IActionResult> List([FromQuery] string? query)
		{
			if (query != null && query.Length > StaffClanReads.MaximumQueryLength)
			{
				return RestResults.Invalid("query");
			}
			(OffsetPage page, Failure? bad) = Paging.ReadOffset(Request);
			if (bad != null)
			{
				return RestResults.Fail(bad.Value);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			(StaffClanList list, int total) = await StaffClanReads.ListAsync(db, query, page, HttpContext.RequestAborted);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(list);
		}

		[EndpointSummary("Creates a clan owned by another player.")]
		[EndpointDescription("The same name, tag, description, account age and one clan per player rules as a player founding a clan in the game. A tag kept for staff and official teams needs clans.tags_unrestricted of the caller, and an owner whose account is too new needs clans.age_unrestricted of the caller. The audit row names the caller and the owner.")]
		[ProducesResponseType<CreateGroupResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/clans")]
		public async Task<IActionResult> Create([FromBody] StaffCreateClanRequest? body)
		{
			if (body == null)
			{
				return RestResults.Invalid("owner_id");
			}
			var caller = new GroupCaller(RealtimeClaims.UserID(User), CallerActors.Of(User), Manage: true);
			var request = new CreateGroupRequest { Kind = GroupKind.Clan, Name = body.Name, Tag = body.Tag, Description = String.IsNullOrEmpty(body.Description) ? null : body.Description };
			return ApiResults.Answer(await m_clans.CreateForAsync(caller, body.OwnerId, request));
		}

		[EndpointSummary("Shows a clan with its members and its open invites.")]
		[EndpointDescription("Rename, retag, disband, the member limit and removing a member go through the group routes: PATCH /api/v1/groups/{id}/clan, DELETE /api/v1/groups/{id}, PUT /api/v1/groups/{id}/member_limit and DELETE /api/v1/groups/{id}/members/{user_id}.")]
		[ProducesResponseType<StaffClanDetail>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/clans/{clanID:long}")]
		public async Task<IActionResult> Get(long clanID)
		{
			bool unrestricted = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.ClansTagsUnrestricted))).Succeeded;
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			StaffClanDetail? clan = await StaffClanReads.GetAsync(db, clanID, unrestricted, HttpContext.RequestAborted);
			return clan == null ? RestResults.NotFound("group") : RestResults.Ok(clan);
		}
	}
}
