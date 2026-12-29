using GenOnlineService.Identity;
using System.Security.Claims;
using Xunit;

namespace GenOnlineService.Tests;

public class ClientRegistryTests
{
	private static ClaimsPrincipal CallerOf(string clientID) => new(new ClaimsIdentity([new Claim(SessionTokenHandler.ClientIDClaim, clientID)], "test"));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ADisabledClientStaysKnownButNoLongerCalls(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var row = new Client { ClientID = "zh_test", Kind = ClientKinds.Game, Game = ClientGames.ZeroHour };
		db.Add(row);
		await db.SaveChangesAsync();
		var registry = new ClientRegistry(null);
		Assert.Equal("", registry.CallerID(CallerOf("zh_test")));

		await registry.Reload(db);
		Assert.Equal("zh_test", registry.CallerID(CallerOf("zh_test")));

		db.Update(row);
		row.Enabled = false;
		await db.SaveChangesAsync();
		await registry.Reload(db);
		Assert.Equal("", registry.CallerID(CallerOf("zh_test")));
		Assert.Null(registry.FindEnabled("zh_test"));
		Assert.False(registry.Find("zh_test")!.Enabled);
	}
}
