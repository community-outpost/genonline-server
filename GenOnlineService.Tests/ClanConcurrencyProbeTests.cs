using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// Changes that two service copies make at the same moment, each with a context of its own
public class ClanConcurrencyProbeTests
{
	private static async Task<long> ClanOf(ProbeDatabase probe, long owner, string tag, int limit = 25)
	{
		await using AppDbContext db = probe.Open();
		Database.GroupStore.ClanResult created = await ProbeServices.GroupChanges.CreateClan(db, owner, "Clan", tag, "", limit);
		Assert.Null(created.Error);
		return created.Group!.Group.ID;
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheMemberLimitHoldsWhenSeveralPlayersAcceptAtOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC", limit: 3);

		string?[] results = await Task.WhenAll(new long[] { 2, 3, 4, 5 }.Select(async user =>
		{
			await using AppDbContext db = probe.Open();
			return await ProbeServices.GroupChanges.AddClanMember(db, clan, user);
		}));

		Assert.Equal(2, results.Count(r => r == null));
		Assert.Equal(2, results.Count(r => r == "group.full"));
		await using AppDbContext check = probe.Open();
		Assert.Equal(3, await check.ChatGroupMembers.CountAsync(m => m.GroupID == clan));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheOpenInviteCapHoldsWhenSeveralOfficersInviteAtOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC");

		Database.GroupStore.InviteResult[] results = await Task.WhenAll(new long[] { 7, 8, 9 }.Select(async user =>
		{
			await using AppDbContext db = probe.Open();
			return await ProbeServices.GroupChanges.AddInvites(db, clan, 1, [user], DateTime.UtcNow, maxOpen: 2);
		}));

		Assert.Equal(2, results.Count(r => r.Error == null));
		Assert.Equal(["group.invite_limit"], results.Where(r => r.Error != null).Select(r => r.Error!).ToArray());
		await using AppDbContext check = probe.Open();
		Assert.Equal(2, await check.ChatGroupInvites.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnOwnerLeavingWhileTheOwnerTransfersLeavesExactlyOneOwner(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC");
		await using (AppDbContext setup = probe.Open())
		{
			Assert.Null(await ProbeServices.GroupChanges.AddClanMember(setup, clan, 2));
			Assert.Null(await ProbeServices.GroupChanges.AddClanMember(setup, clan, 3));
		}

		await Task.WhenAll(
			Task.Run(async () =>
			{
				await using AppDbContext db = probe.Open();
				await ProbeServices.GroupChanges.LeaveGroup(db, clan, 1);
			}),
			Task.Run(async () =>
			{
				await using AppDbContext db = probe.Open();
				await ProbeServices.GroupChanges.TransferOwnership(db, clan, 1, 3);
			}));

		await using AppDbContext check = probe.Open();
		List<ChatGroupMember> owners = await check.ChatGroupMembers.Where(m => m.GroupID == clan && m.Rank == GroupRank.Owner).ToListAsync();
		ChatGroupMember owner = Assert.Single(owners);
		Assert.Equal(owner.UserID, (await check.ChatGroups.SingleAsync(g => g.ID == clan)).OwnerID);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATransferNeedsTheCurrentOwnerAndAMemberAndTheLimitNeverDropsUnderTheMembers(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC");
		await using AppDbContext db = probe.Open();
		await ProbeServices.GroupChanges.AddClanMember(db, clan, 2);
		await ProbeServices.GroupChanges.AddClanMember(db, clan, 3);

		Assert.False(await ProbeServices.GroupChanges.TransferOwnership(db, clan, 2, 3));
		Assert.False(await ProbeServices.GroupChanges.TransferOwnership(db, clan, 1, 99));
		Assert.True(await ProbeServices.GroupChanges.TransferOwnership(db, clan, 1, 3));

		Assert.False(await ProbeServices.GroupChanges.SetMemberLimit(db, clan, 2));
		Assert.True(await ProbeServices.GroupChanges.SetMemberLimit(db, clan, 3));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ATagRaceAnswersTagTakenAndNotAnError(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long first = await ClanOf(probe, 1, "AAA");
		long second = await ClanOf(probe, 2, "BBB");

		// the first clan holds the new tag in an open transaction while the second asks for it, so the check passes and the unique key refuses
		await using AppDbContext holder = probe.Open();
		await using var transaction = await holder.Database.BeginTransactionAsync();
		await holder.ChatGroups.Where(g => g.ID == first).ExecuteUpdateAsync(s => s.SetProperty(g => g.Tag, "XYZ").SetProperty(g => g.TagKey, "xyz"));

		Task<string?> racing = Task.Run(async () =>
		{
			await using AppDbContext db = probe.Open();
			return await ProbeServices.GroupChanges.UpdateClan(db, second, null, "XYZ", null);
		});
		await Task.Delay(1500);
		await transaction.CommitAsync();

		Assert.Equal("clan.tag_taken", await racing);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnExpiredInviteIsTakenByExactlyOneCaller(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC");
		DateTime now = DateTime.UtcNow;
		await using (AppDbContext setup = probe.Open())
		{
			Assert.Null((await ProbeServices.GroupChanges.AddInvites(setup, clan, 1, [7], now, 25)).Error);
		}

		List<ChatGroupInvite>[] taken = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
		{
			await using AppDbContext db = probe.Open();
			return await ProbeServices.GroupRows.TakeExpiredInvites(db, now.AddDays(8));
		}));

		Assert.Equal(1, taken.Sum(t => t.Count));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ThePurgeLeavesAFreshlyExpiredInviteForTheTickToAnnounce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long clan = await ClanOf(probe, 1, "ABC");
		DateTime now = DateTime.UtcNow;
		await using AppDbContext db = probe.Open();
		await ProbeServices.GroupChanges.AddInvites(db, clan, 1, [7], now, 25);

		Assert.Equal(0, await new GroupRepository().PurgeExpiredInvites(db, now.AddDays(7).AddHours(1)));
		Assert.Equal(1, await new GroupRepository().PurgeExpiredInvites(db, now.AddDays(7).AddDays(2)));
	}
}
