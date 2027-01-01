using GenOnlineService.Realtime;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

// The directories are process-wide, so every test uses user ids only this class uses
public class UndercoverTests
{
	private static ClanRef Clan(long id) => new ClanRef { Id = id, Tag = "ABC" };

	[Fact]
	public void AnUndercoverPlayerShowsNoClanToPlayersThemselfIncluded()
	{
		ClanDirectory.Set(9_100_001, Clan(1));
		UndercoverDirectory.Set(9_100_001, true);
		try
		{
			Assert.Null(RealtimeMembers.Of(9_100_001, "A", null, 1).Clan);
			Assert.Empty(RealtimeMembers.Of(9_100_001, "A", null, 1).Badges);
			Assert.Null(RealtimeMembers.DisplayTagsOf(9_100_001).Clan);
			// Ready sends the own member through the same builder
			Assert.Null(RealtimeMembers.Of(ProbeServices.Sessions, 9_100_001).Clan);
		}
		finally
		{
			UndercoverDirectory.Set(9_100_001, false);
			ClanDirectory.Set(9_100_001, null);
		}
	}

	[Fact]
	public void TurningItOffShowsTheClanAgain()
	{
		ClanDirectory.Set(9_100_002, Clan(2));
		UndercoverDirectory.Set(9_100_002, true);
		UndercoverDirectory.Set(9_100_002, false);
		try
		{
			Assert.Equal("ABC", RealtimeMembers.Of(9_100_002, "A", null, 1).Clan?.Tag);
		}
		finally
		{
			ClanDirectory.Set(9_100_002, null);
		}
	}

	[Fact]
	public void StaffToolsKeepTheRealClan()
	{
		ClanDirectory.Set(9_100_003, Clan(3));
		UndercoverDirectory.Set(9_100_003, true);
		try
		{
			Dictionary<long, (string Name, int Tag)> names = new() { [9_100_003] = ("A", 1) };
			Assert.Equal("ABC", RealtimeMembers.StaffOf(9_100_003, names).Clan?.Tag);
			Assert.Equal("ABC", RealtimeMembers.DisplayTagsOf(9_100_003, real: true).Clan?.Tag);
			Assert.Null(RealtimeMembers.Of(9_100_003, names).Clan);
		}
		finally
		{
			UndercoverDirectory.Set(9_100_003, false);
			ClanDirectory.Set(9_100_003, null);
		}
	}

	[Fact]
	public void AReloadReportsOnlyTheUsersWhoseChoiceChanged()
	{
		UndercoverDirectory.Set(9_100_004, true);
		UndercoverDirectory.Set(9_100_005, true);
		try
		{
			IReadOnlyList<long> changed = UndercoverDirectory.Replace(UndercoverDirectory.Is(9_100_004) ? new long[] { 9_100_004, 9_100_006 } : []);
			Assert.Contains(9_100_005L, changed);
			Assert.Contains(9_100_006L, changed);
			Assert.DoesNotContain(9_100_004L, changed);
			Assert.False(UndercoverDirectory.Is(9_100_005));
			Assert.True(UndercoverDirectory.Is(9_100_006));
		}
		finally
		{
			UndercoverDirectory.Replace([]);
		}
	}

	[Fact]
	public void TheSixthChangeWithinAMinuteIsRefusedWithARetryDelay()
	{
		UserSocialContainer social = new() { Friends = new HashSet<long>(), PendingRequests = new HashSet<long>(), Blocked = new HashSet<long>() };
		SharedUserData user = new(9_100_020, social, "A", 1, new PlayerStats(9_100_020, 1500, 0, 1500));
		for (int i = 0; i < 5; i++)
		{
			Assert.True(RealtimeHub.UndercoverLimiter.TryConsume(user, out _));
		}
		Assert.False(RealtimeHub.UndercoverLimiter.TryConsume(user, out long retryAfterMs));
		Assert.InRange(retryAfterMs, 1, 60_000);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheChoiceIsStoredAndLoadedAgain(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		Assert.True(await ProbeServices.UserRows.SetUndercover(db, 9_100_010, true));
		Assert.True(await ProbeServices.UserRows.SetUndercover(db, 9_100_011, false));
		Assert.Equal([9_100_010L], await ProbeServices.UserRows.UndercoverUsers(db));
		Assert.True(await ProbeServices.UserRows.SetUndercover(db, 9_100_010, false));
		Assert.Empty(await ProbeServices.UserRows.UndercoverUsers(db));
	}
}
