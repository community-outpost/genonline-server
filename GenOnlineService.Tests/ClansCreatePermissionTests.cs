using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GenOnlineService.Tests;

public class ClansCreatePermissionTests
{
	// the probe tests load the role cache from databases where low user ids hold staff roles
	private const long NonHolder = 9_000_000_002;

	[Fact]
	public void APlayerWithoutThePermissionIsRefusedBeforeAnythingIsStored()
	{
		Result<CreateGroupResponse> result = ClanActions.CreateAsync(null!, new GroupCaller(NonHolder, new Database.ModerationActor(), false),
			new CreateGroupRequest { Kind = GroupKind.Clan, Name = "Night Raiders", Tag = "NR" }).GetAwaiter().GetResult();

		Assert.Equal(ErrorCodes.Forbidden, result.Code);
	}

	[Fact]
	public void TheStaffRolesHoldItAndTheCasterAndEveryoneDoNot()
	{
		RoleCatalog catalog = RoleCatalog.Defaults;

		Assert.Contains(Permissions.ClansCreate, catalog.Roles[RoleCatalog.Moderator].Permissions);
		Assert.Contains(Permissions.ClansCreate, catalog.Roles[RoleCatalog.Admin].Permissions);
		Assert.Contains(Permissions.ClansCreate, catalog.Roles[RoleCatalog.Owner].Permissions);
		Assert.DoesNotContain(Permissions.ClansCreate, catalog.Roles[RoleCatalog.Caster].Permissions);
		Assert.DoesNotContain(Permissions.ClansCreate, catalog.Roles[RoleCatalog.Everyone].Permissions);
	}

	[Fact]
	public void ThePermissionAloneNeedsNoSecondFactorSoEveryoneCanHoldIt()
	{
		Assert.False(Permissions.AnyNeedsTwoFactor([Permissions.ClansCreate]));
		Assert.True(Permissions.AnyNeedsTwoFactor([Permissions.ClansCreate, Permissions.ChatDeleteAny]));
	}
}
