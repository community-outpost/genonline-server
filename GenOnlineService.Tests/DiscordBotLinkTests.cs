using Database;
using GenOnlineService.Identity;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class DiscordBotLinkTests
{
	private static readonly ModerationActor Staff = new ModerationActor { Kind = AuditActorKinds.User, UserID = 1, Name = "user:1", Source = ModerationSources.Api };

	private static readonly DiscordLinkRepository Links = new();

	[Theory]
	[InlineData("123456789012345678", 123456789012345678L)]
	[InlineData("  123456789012345678 ", 123456789012345678L)]
	[InlineData("9223372036854775807", Int64.MaxValue)]
	public void ASnowflakeIsADiscordUserID(string text, long expected)
	{
		Assert.True(DiscordLinkService.TryParse(text, out long discordUserID));
		Assert.Equal(expected, discordUserID);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("12345")]
	[InlineData("12345678901234567a")]
	[InlineData("-123456789012345678")]
	[InlineData("99999999999999999999")]
	[InlineData("@someone")]
	public void AnythingElseIsRefused(string? text)
	{
		Assert.False(DiscordLinkService.TryParse(text, out _));
	}

	private static async Task<long> AddUser(AppDbContext db, string name, int tag)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		return user.ID;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OneDiscordUserActsForOneAccountAndEveryChangeIsAudited(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long moderator = await AddUser(db, "Moderator", 1001);
		long other = await AddUser(db, "Other", 1002);

		Assert.Equal((DiscordBotLinkOutcome.Linked, (long?)null), await Links.Set(db, moderator, 111111111111111111, Staff));
		Assert.Equal(moderator, await Links.UserOf(db, 111111111111111111));
		Assert.Equal((DiscordBotLinkOutcome.Unchanged, (long?)null), await Links.Set(db, moderator, 111111111111111111, Staff));
		Assert.Equal((DiscordBotLinkOutcome.InUse, (long?)moderator), await Links.Set(db, other, 111111111111111111, Staff));
		Assert.Null(await Links.Get(db, other));

		Assert.Equal(DiscordBotLinkOutcome.Linked, (await Links.Set(db, moderator, 222222222222222222, Staff)).Outcome);
		Assert.Equal(222222222222222222, await Links.Get(db, moderator));
		Assert.Null(await Links.UserOf(db, 111111111111111111));

		Assert.True(await Links.Clear(db, moderator, Staff));
		Assert.False(await Links.Clear(db, moderator, Staff));
		Assert.Null(await Links.Get(db, moderator));

		List<AuditLogEntry> audit = await db.AuditLog.Where(e => e.TargetID == moderator).OrderBy(e => e.ID).ToListAsync();
		Assert.Equal([ModerationActions.DiscordBotLink, ModerationActions.DiscordBotLink, ModerationActions.DiscordBotUnlink], audit.Select(e => e.Action));
		Assert.Equal("111111111111111111", System.Text.Json.JsonDocument.Parse(audit[1].Details!).RootElement.GetProperty("previous").GetString());
		Assert.All(audit, e => Assert.Equal("user:1", e.Actor));
		Assert.Equal(0, await db.AuditLog.CountAsync(e => e.TargetID == other));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADiscordUserActsForTheAccountsSigningInWithItAndTheLinkedOne(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long signsIn = await AddUser(db, "SignsIn", 1001);
		long linked = await AddUser(db, "Linked", 1002);
		const ulong Discord = 111111111111111111;
		db.Identities.Add(new UserIdentity { UserID = signsIn, Provider = IdentityProviders.Discord, ExternUid = Discord.ToString() });
		await db.SaveChangesAsync();

		Assert.Equal([signsIn], await Links.AccountsOf(db, Discord));
		await Links.Set(db, linked, (long)Discord, Staff);
		Assert.Equal([signsIn, linked], await Links.AccountsOf(db, Discord));
		await Links.Clear(db, linked, Staff);
		await Links.Set(db, signsIn, (long)Discord, Staff);
		Assert.Equal([signsIn], await Links.AccountsOf(db, Discord));
		Assert.Empty(await Links.AccountsOf(db, UInt64.MaxValue));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlySomeoneWhoOutranksThePlayerLinksThem(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long player = await AddUser(db, "Player", 1001);
		long peer = await AddUser(db, "Peer", 1002);
		var links = new DiscordLinkService(new ProbeFactory(probe), ProbeServices.StaffRoleMap, Links, ProbeServices.UserRows, ProbeServices.RoleRows);
		var staff = new ModerationActor { Kind = AuditActorKinds.Cli, Name = "cli:test", Source = ModerationSources.Cli };
		var unranked = new ModerationActor { Kind = AuditActorKinds.User, UserID = peer, Name = "user:" + peer, Source = ModerationSources.Api };

		Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await links.SetAsync(unranked, player, "111111111111111111")).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await links.SetAsync(staff, player, "nobody")).Code);
		Assert.Equal(ErrorCodes.NotFound, (await links.SetAsync(staff, 999999, "111111111111111111")).Code);
		Assert.Null((await links.GetAsync(player)).Data!.DiscordUserId);
		Assert.Empty(await db.AuditLog.ToListAsync());

		Assert.Equal("111111111111111111", (await links.SetAsync(staff, player, " 111111111111111111 ")).Data!.DiscordUserId);
		Assert.Equal("111111111111111111", (await links.GetAsync(player)).Data!.DiscordUserId);
		Assert.Equal(GenOnlineService.Rest.RestCodes.DiscordBotInUse, (await links.SetAsync(staff, peer, "111111111111111111")).Code);
		Assert.Equal(409, GenOnlineService.Rest.RestResults.StatusOf(GenOnlineService.Rest.RestCodes.DiscordBotInUse));
		Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await links.ClearAsync(unranked, player)).Code);
		Assert.True((await links.ClearAsync(staff, player)).Ok);
		Assert.Equal(ErrorCodes.NotFound, (await links.ClearAsync(staff, player)).Code);
	}
}
