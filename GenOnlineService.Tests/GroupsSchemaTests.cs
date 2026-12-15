using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GenOnlineService.Tests;

// the SQL text of the pre-migration rows is built from constants of this test
#pragma warning disable EF1002
public class GroupsSchemaTests
{
	private static IModel Model() =>
		new PostgresAppDbContext(new DbContextOptionsBuilder<PostgresAppDbContext>().UseNpgsql("Host=unused;Database=unused").Options).GetService<IDesignTimeModel>().Model;

	[Fact]
	public void AClanSlotIsUniquePerUserAndATagKeyIsUnique()
	{
		IModel model = Model();
		IEntityType members = model.FindEntityType(typeof(ChatGroupMember))!;
		IIndex slot = Assert.Single(members.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["UserID", "ClanSlot"]));
		Assert.True(members.FindProperty(nameof(ChatGroupMember.ClanSlot))!.IsNullable);
		Assert.Equal("ux_chat_group_members_user_clan_slot", slot.GetDatabaseName());

		IEntityType groups = model.FindEntityType(typeof(ChatGroup))!;
		Assert.Single(groups.GetIndexes(), i => i.IsUnique && i.Properties.Single().Name == nameof(ChatGroup.TagKey));
		Assert.True(groups.FindProperty(nameof(ChatGroup.TagKey))!.IsNullable);
	}

	[Fact]
	public void ExistingGroupRowsReadAsFriendChatsWithMemberRank()
	{
		IModel model = Model();
		Assert.Equal(GroupKind.Chat, model.FindEntityType(typeof(ChatGroup))!.FindProperty(nameof(ChatGroup.Kind))!.GetDefaultValue());
		Assert.Equal(GroupRank.Member, model.FindEntityType(typeof(ChatGroupMember))!.FindProperty(nameof(ChatGroupMember.Rank))!.GetDefaultValue());
	}

	[Fact]
	public void TheNewPermissionsBelongToAdminAndOwnerButNotModerator()
	{
		RoleCatalog catalog = RoleCatalog.Defaults;
		foreach (string permission in new[] { Permissions.GroupsManage, Permissions.ClansTagsUnrestricted })
		{
			Assert.Contains(permission, Permissions.Human);
			Assert.Contains(permission, catalog.Roles["admin"].Permissions);
			Assert.Contains(permission, catalog.Roles["owner"].Permissions);
			Assert.DoesNotContain(permission, catalog.Roles["moderator"].Permissions);
			Assert.Contains(PermissionCatalog.Entries, e => e.Name == permission);
		}
		Assert.Equal("groups.manage", Permissions.GroupsManage);
		Assert.Equal("clans.tags_unrestricted", Permissions.ClansTagsUnrestricted);
	}
}
