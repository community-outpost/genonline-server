using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The badges and the clan on a player's card, with roles and an erasure from the database
[Collection(AdminAreaCollection.Name)]
public class PlayerCardProbeTests
{
	private static readonly Database.ModerationActor s_operator = new() { Kind = AuditActorKinds.Cli, Name = "cli:operator", Source = ModerationSources.Cli };

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AHiddenProfileHidesTheRoleBadgeFromPlayersAndNotFromStaff(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		db.StoredRoles.Add(new StoredRole { Name = "herald", DisplayName = "Herald", Position = 110, Tag = "HER" });
		await db.SaveChangesAsync();
		long player = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 4001, "herald");
		await ProbeServices.Roles.RunAsync(db);
		Dictionary<long, (string Name, int Tag)> names = new() { [player] = ("Warden", 4001) };
		ProbeServices.ClanTags.Set(player, new ClanRef { Id = 7, Tag = "ABC" });
		try
		{
			Member open = ProbeServices.Cards.Of(player, names);
			Assert.Equal(["herald"], open.Badges);
			Assert.Equal("ABC", open.Clan?.Tag);
			Assert.Equal(("Warden", "4001"), (open.Name, open.Tag));

			ProbeServices.Undercover.Set(player, true);
			Member hidden = ProbeServices.Cards.Of(player, names);
			Assert.Empty(hidden.Badges);
			Assert.Null(hidden.Clan);
			Assert.Equal("Warden", hidden.Name);
			Member staff = ProbeServices.Cards.StaffOf(player, names);
			Assert.Equal(["herald"], staff.Badges);
			Assert.Equal("ABC", staff.Clan?.Tag);

			// a role taken away leaves the card at the next reload
			await db.UserRoles.Where(r => r.UserID == player).ExecuteDeleteAsync();
			await ProbeServices.Roles.RunAsync(db);
			Assert.Empty(ProbeServices.Cards.StaffOf(player, names).Badges);

			// a user who no longer exists has a card without a name
			Member gone = ProbeServices.Cards.StaffOf(player, new Dictionary<long, (string Name, int Tag)>());
			Assert.Equal("", gone.Name);
			Assert.Null(gone.Tag);
		}
		finally
		{
			ProbeServices.Undercover.Set(player, false);
			ProbeServices.ClanTags.Set(player, null);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnErasedAccountLosesItsClanTagAndHiddenProfile(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long player = await LiveControlsRoomProbeTests.AddUser(db, "Raider", 4001, null);
		ProbeServices.ClanTags.Set(player, new ClanRef { Id = 7, Tag = "ABC" });
		ProbeServices.Undercover.Set(player, true);
		try
		{
			Assert.True((await ProbeServices.AccountSupport(probe).Erase(db, player, s_operator, "request", live: false, caseMediaStore: null)).Found);
			Assert.Null(ProbeServices.ClanTags.Of(player));
			Assert.False(ProbeServices.Undercover.Is(player));
		}
		finally
		{
			ProbeServices.Undercover.Set(player, false);
			ProbeServices.ClanTags.Set(player, null);
		}
	}
}
