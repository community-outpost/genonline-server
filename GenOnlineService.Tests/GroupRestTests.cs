using System.Reflection;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The REST contract of groups: the routes, their verbs and the audit of every clan and staff group change
public class GroupRestTests
{
	private static IEnumerable<(string Verb, string Template, string Action)> Routes() =>
		typeof(GroupsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>().Select(a => (a.HttpMethods.Single(), a.Template!, m.Name)));

	[Fact]
	public void TheControllerServesExactlyTheDocumentedRoutes()
	{
		string[] expected =
		[
			"DELETE ~/api/v1/groups/{groupID:long}",
			"DELETE ~/api/v1/groups/{groupID:long}/invites/{userID:long}",
			"DELETE ~/api/v1/groups/{groupID:long}/members/{userID:long}",
			"DELETE ~/api/v1/me/group_invites/{groupID:long}",
			"PATCH ~/api/v1/groups/{groupID:long}",
			"PATCH ~/api/v1/groups/{groupID:long}/clan",
			"POST ~/api/v1/groups",
			"POST ~/api/v1/groups/{groupID:long}/invites",
			"POST ~/api/v1/groups/{groupID:long}/members",
			"POST ~/api/v1/me/group_invites/{groupID:long}/accept",
			"PUT ~/api/v1/groups/{groupID:long}/member_limit",
			"PUT ~/api/v1/groups/{groupID:long}/members/{userID:long}/rank",
			"PUT ~/api/v1/groups/{groupID:long}/owner",
			"PUT ~/api/v1/groups/{groupID:long}/roles"
		];

		Assert.Equal(expected, Routes().Select(r => r.Verb + " " + r.Template).Order(StringComparer.Ordinal).ToArray());
	}

	[Fact]
	public void TheManageOnlyRoutesNameTheirPermissionForTheDocument()
	{
		foreach (string action in new[] { "SetMemberLimit", "SetRoles" })
		{
			RequirePermissionAttribute attribute = typeof(GroupsController).GetMethod(action)!.GetCustomAttribute<RequirePermissionAttribute>()!;
			Assert.Equal([Permissions.GroupsManage], attribute.AnyOf);
		}
	}

	[Fact]
	public void TheNewFailureCodesHaveTheDocumentedNames()
	{
		Assert.Equal(
			["group.not_officer", "group.invite_limit", "group.invite_missing", "clan.already_member", "clan.account_too_new", "clan.tag_invalid", "clan.tag_taken", "clan.tag_reserved"],
			new[] { ErrorCodes.GroupNotOfficer, ErrorCodes.GroupInviteLimit, ErrorCodes.GroupInviteMissing, ErrorCodes.ClanAlreadyMember, ErrorCodes.ClanAccountTooNew, ErrorCodes.ClanTagInvalid, ErrorCodes.ClanTagTaken, ErrorCodes.ClanTagReserved });
		Assert.Equal(["group.full", "group.not_owner", "group.not_member", "social.blocked"], new[] { ErrorCodes.GroupFull, ErrorCodes.GroupNotOwner, ErrorCodes.GroupNotMember, ErrorCodes.SocialBlocked });
	}

	[Fact]
	public void TheFailuresOfAGroupActionAnswerLikeTheOtherGroupFailures()
	{
		foreach (string code in new[] { ErrorCodes.GroupNotOfficer, ErrorCodes.GroupInviteLimit, ErrorCodes.GroupInviteMissing, ErrorCodes.ClanAlreadyMember, ErrorCodes.ClanAccountTooNew, ErrorCodes.ClanTagInvalid, ErrorCodes.ClanTagTaken, ErrorCodes.ClanTagReserved })
		{
			Assert.Equal(ApiResults.StatusOf(ErrorCodes.GroupNotOwner), ApiResults.StatusOf(code));
		}
	}

	[Fact]
	public void TheGroupAuditTargetAndActionsAreStable()
	{
		Assert.Equal("group", AuditTargetKinds.Group);
		string[] actions = [ModerationActions.GroupCreate, ModerationActions.GroupUpdate, ModerationActions.GroupDisband, ModerationActions.GroupMemberAdd, ModerationActions.GroupMemberRemove,
			ModerationActions.GroupRank, ModerationActions.GroupTransfer, ModerationActions.GroupInvite, ModerationActions.GroupInviteRevoke];
		Assert.Equal(actions.Length, actions.Distinct().Count());
		Assert.All(actions, a => Assert.StartsWith("group_", a));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AClanChangeWritesAnAuditRowWithTheGroupAsTarget(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		Database.ModerationActor actor = new() { Kind = AuditActorKinds.User, UserID = 1, Name = "user:1", Source = ModerationSources.Api };
		await GroupAudit.LogAsync(db, actor, ModerationActions.GroupRank, 42, new { user_id = 2, rank = "officer" });

		AuditLogEntry row = await db.AuditLog.AsNoTracking().SingleAsync();
		Assert.Equal((AuditTargetKinds.Group, (long?)42, ModerationActions.GroupRank), (row.TargetKind, row.TargetID, row.Action));
	}
}
