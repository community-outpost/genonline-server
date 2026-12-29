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
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	// A player linked to an integration: the player manages the integration's tokens and sign-in apps under /profile/integrations
	public sealed record IntegrationMemberInfo
	{
		public long UserId { get; init; }
		public string Name { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Tag { get; init; }
		public string AddedBy { get; init; } = "";
		public DateTime AddedAt { get; init; }
	}

	[ApiFixture("get-service_accounts-members.response")]
	public sealed record IntegrationMembersResponse
	{
		public IReadOnlyList<IntegrationMemberInfo> Members { get; init; } = [];
	}

	// player is a player id or Name#tag
	[ApiFixture("post-service_accounts-members.request")]
	public sealed record AddIntegrationMemberRequest
	{
		public string? Player { get; init; }
	}

	public sealed class IntegrationMemberService(IDbContextFactory<AppDbContext> dbFactory, IntegrationRepository integrations, Identity.UserRepository users, Names.DisplayNameRepository playerNames)
	{
		public const int MaxMembers = 20;

		// The sign-in apps an integration's own people may register; staff register more from the staff pages
		public const int MaxMemberApps = 10;

		private static ApiTokenAdminException Refused(string field, string message) => new ApiTokenAdminException(message, Result.Invalid(field));

		private static ApiTokenAdminException NotFound(string what) => new ApiTokenAdminException(what, Result.NotFound(what));

		public async Task<List<IntegrationMemberInfo>> ListAsync(AppDbContext db, long integrationID)
		{
			List<ServiceAccountMember> rows = await integrations.MembersOf(db, integrationID);
			Dictionary<long, (string Name, int Tag)> names = await playerNames.GetBulk(db, rows.Select(m => m.UserID).ToList());
			return rows.Select(m => InfoOf(m, names.GetValueOrDefault(m.UserID))).ToList();
		}

		private static IntegrationMemberInfo InfoOf(ServiceAccountMember member, (string Name, int Tag) name) => new IntegrationMemberInfo
		{
			UserId = member.UserID,
			Name = name.Name ?? "",
			Tag = PlayerTags.Of(name.Tag),
			AddedBy = member.AddedBy,
			AddedAt = DateTime.SpecifyKind(member.AddedAt, DateTimeKind.Utc)
		};

		public Task<bool> IsMemberAsync(AppDbContext db, long integrationID, long userID) =>
			integrations.IsMemberOf(db, integrationID, userID);

		public Task<List<ServiceAccount>> IntegrationsOfAsync(AppDbContext db, long userID) =>
			integrations.OfMember(db, userID);

		public async Task<List<ServiceAccount>> IntegrationsOfAsync(long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await IntegrationsOfAsync(db, userID);
		}

		public async Task<IntegrationMemberInfo> AddAsync(AppDbContext db, ApiTokenActor actor, ServiceAccount account, string? player)
		{
			long userID = await SocialPlayers.FindAsync(db, player) ?? throw NotFound("user");
			string? name = await users.UsernameOrNull(db, userID);
			if (name == null)
			{
				throw NotFound("user");
			}
			if (await IsMemberAsync(db, account.ID, userID))
			{
				throw new ApiTokenAdminException($"Player {userID} is already linked to {account.Name}.", Result.Fail(RestCodes.Conflict));
			}
			if (await integrations.MemberCount(db, account.ID) >= MaxMembers)
			{
				throw Refused("player", $"An integration has at most {MaxMembers} linked players.");
			}

			var member = new ServiceAccountMember { ServiceAccountID = account.ID, UserID = userID, AddedBy = actor.Label, AddedAt = DateTime.UtcNow };
			integrations.AddMember(db, member);
			Database.Moderation.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_member_add", AuditTargetKinds.ServiceAccount, account.ID, new { user_id = userID, name }));
			await db.SaveChangesAsync();
			return InfoOf(member, (await playerNames.GetBulk(db, [userID])).GetValueOrDefault(userID));
		}

		// False when the player was not linked
		public async Task<bool> RemoveAsync(AppDbContext db, ApiTokenActor actor, ServiceAccount account, long userID)
		{
			ServiceAccountMember? member = await integrations.GetMemberTracked(db, account.ID, userID);
			if (member == null)
			{
				return false;
			}

			integrations.RemoveMember(db, member);
			Database.Moderation.AddAuditRow(db, ApiTokenAdmin.Audit(actor, "sa_member_remove", AuditTargetKinds.ServiceAccount, account.ID, new { user_id = userID }));
			await db.SaveChangesAsync();
			return true;
		}

		// Whether the player is linked to any integration, for the profile pages' menu
		public async Task<bool> IsLinkedAsync(long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await integrations.IsMember(db, userID);
		}

		// Null when there is no such integration
		public async Task<List<IntegrationMemberInfo>?> List(long integrationID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await integrations.Exists(db, integrationID) ? await ListAsync(db, integrationID) : null;
		}

		// Null when there is no such integration
		public async Task<IntegrationMemberInfo?> Add(ApiTokenActor actor, long integrationID, string? player)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ServiceAccount? account = await integrations.Get(db, integrationID);
			return account == null ? null : await AddAsync(db, actor, account, player);
		}

		// Null when there is no such integration, false when the player was not linked
		public async Task<bool?> Remove(ApiTokenActor actor, long integrationID, long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			ServiceAccount? account = await integrations.Get(db, integrationID);
			return account == null ? null : await RemoveAsync(db, actor, account, userID);
		}
	}
}
