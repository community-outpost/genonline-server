using GenOnlineService.Identity;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class DiscoveryDocumentTests
{
	// the game shows this name on the page its loopback callback answers with
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheDiscoveryDocumentNamesTheService(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		AccountsBrowser browser = await EmailConfirmationTests.Browser(probe, null);

		PageResponse page = await browser.Get("/.well-known/openid-configuration");

		Assert.Equal(200, page.Status);
		using JsonDocument document = JsonDocument.Parse(page.Body);
		Assert.Equal("Generals Online", document.RootElement.GetProperty(AccountsSetup.ServiceNameMetadata).GetString());
	}
}
