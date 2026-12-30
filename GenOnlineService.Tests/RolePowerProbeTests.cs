using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The powers a role gives outside the staff area, each with the player who has it and one who does not
[Collection(AdminAreaCollection.Name)]
public class RolePowerProbeTests
{
	private static Task<long> User(AppDbContext db, string name, string? role = null) => LiveControlsRoomProbeTests.AddUser(db, name, 4001, role);

	// A role of its own per power, so no other permission can be what lets it through
	private static async Task Role(AppDbContext db, string name, int position, string permission)
	{
		db.StoredRoles.Add(new StoredRole { Name = name, DisplayName = name, Position = position });
		await db.SaveChangesAsync();
		db.StoredRolePermissions.Add(new StoredRolePermission { Role = name, Permission = permission });
		await db.SaveChangesAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StaffWriteToAnyoneAndPlayersAnswerThemUntilTheRoleIsGone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Role(db, "writer", 110, Permissions.ChatMessageAnyone);
		long staff = await User(db, "Warden", "writer");
		long player = await User(db, "Raider");
		await ProbeServices.Roles.RunAsync(db);
		ChatSending sending = ProbeServices.Sending(new ProbeFactory(probe), null!);
		async Task<string?> Route(long from, long to) => (await sending.DirectAsync(to, from, "chat", "hi", null,
			permission => Task.FromResult<Failure?>(ProbeServices.StaffRoleMap.HasPermission(from, permission) ? null : Result.Forbidden(permission)))).Failure?.Code;

		Assert.Equal(ErrorCodes.ChatNotFriends, await Route(player, staff));
		Assert.Null(await Route(staff, player));
		Assert.Equal(ErrorCodes.NotFound, await Route(staff, 999_999_999));
		Assert.True(ProbeServices.StaffRoleMap.IsStaffConversation(player, staff));

		await new ChatRepository().InsertDirectMessage(db, staff, player, "chat", "hello");
		Assert.Null(await Route(player, staff));

		// staff still reach a player who blocked them, who can no longer answer
		db.Blocks.Add(new UserBlock { UserId = player, BlockedUserId = staff });
		await db.SaveChangesAsync();
		Assert.Null(await Route(staff, player));
		Assert.Equal(ErrorCodes.ChatNotFriends, await Route(player, staff));
		await db.Blocks.ExecuteDeleteAsync();

		await db.UserRoles.Where(r => r.UserID == staff).ExecuteDeleteAsync();
		await ProbeServices.Roles.RunAsync(db);
		Assert.Equal(ErrorCodes.ChatNotFriends, await Route(player, staff));
		Assert.Equal(ErrorCodes.ChatNotFriends, await Route(staff, player));
		Assert.False(ProbeServices.StaffRoleMap.IsStaffConversation(player, staff));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ReservedWordsAreAllowedByTheOwnersProtectionOrTheChoosersPower(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Role(db, "herald", 110, Permissions.NamesProtected);
		await Role(db, "registrar", 120, Permissions.NamesUnrestricted);
		long herald = await User(db, "Herald", "herald");
		long registrar = await User(db, "Registrar", "registrar");
		long player = await User(db, "Raider");
		await ProbeServices.Roles.RunAsync(db);
		GenOnlineService.TextRules.TextRuleService rules = ProbeServices.TextRules(new ProbeFactory(probe));
		await rules.SeedAsync();
		await rules.ReloadAsync();
		var console = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = "console" };
		foreach (string word in new[] { "zorblax", "quuxor", "vlimpet" })
		{
			Assert.True((await rules.AddTermAsync(console, new GenOnlineService.Rest.TextTermRequest { Term = word, Language = "en", Category = "insult", Severity = "block", Match = "word" })).Ok);
		}
		PlayerNames names = NameNoticeProbeTests.Names(probe, rules);

		Assert.Equal(ErrorCodes.NameReserved, (await names.RenameSelfAsync(player, "Zorblax")).Code);
		Assert.Equal(ErrorCodes.NameReserved, (await names.RenameByStaffAsync(console, player, "Zorblax", null)).Code);
		Assert.Equal(ErrorCodes.NameReserved, (await names.RenameByStaffAsync(SanctionActions.ApiActorOf(herald), player, "Zorblax", null)).Code);

		Assert.True((await names.RenameSelfAsync(herald, "Zorblax")).Ok);
		Assert.True((await names.RenameSelfAsync(registrar, "Quuxor")).Ok);
		Assert.True((await names.RenameByStaffAsync(SanctionActions.ApiActorOf(registrar), player, "Vlimpet", null)).Ok);

		// the name of an erased account stays closed to the unrestricted chooser, and rank decides before the name does
		string erased = "Deleted123456";
		Assert.True(AccountErasure.IsTombstoneShaped(erased));
		Assert.Equal(ErrorCodes.NameReserved, (await names.RenameSelfAsync(registrar, erased)).Code);
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await names.RenameByStaffAsync(SanctionActions.ApiActorOf(herald), registrar, "Clerk", null)).Code);
		Assert.Equal(["Zorblax", "Quuxor", "Vlimpet"], await db.Users.AsNoTracking().OrderBy(u => u.ID).Select(u => u.Username).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnUnblockableAccountCannotBeBlockedAndAnyOtherCan(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		await Role(db, "herald", 110, Permissions.SocialUnblockable);
		long herald = await User(db, "Herald", "herald");
		long player = await User(db, "Raider");
		await ProbeServices.Roles.RunAsync(db);
		SocialService social = SocialServiceTests.Social(probe);

		Assert.Equal(ErrorCodes.Forbidden, (await social.BlockAsync(player, herald)).Code);
		Assert.False(await db.Blocks.AnyAsync());
		async Task<(long, long)> Blocked() { UserBlock block = await db.Blocks.AsNoTracking().SingleAsync(); return (block.UserId, block.BlockedUserId); }
		Assert.True((await social.BlockAsync(herald, player)).Ok);
		Assert.Equal((herald, player), await Blocked());
	}
}
