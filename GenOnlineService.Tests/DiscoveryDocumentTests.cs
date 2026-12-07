using GenOnlineService.Identity;
using Microsoft.Extensions.Configuration;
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
		AccountsBrowser browser = await EmailConfirmationTests.Browser(probe, null, null, ("Accounts:service_name", "Generals Online (Test)"));

		PageResponse page = await browser.Get("/.well-known/openid-configuration");

		Assert.Equal(200, page.Status);
		using JsonDocument document = JsonDocument.Parse(page.Body);
		Assert.Equal("Generals Online (Test)", document.RootElement.GetProperty(AccountsSetup.ServiceNameMetadata).GetString());
	}

	private static string NameFrom(string? configured)
	{
		Dictionary<string, string?> values = new() { ["Accounts:service_name"] = configured };
		return AccountsSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build()).ServiceName;
	}

	[Fact]
	public void EachEnvironmentNamesItself()
	{
		Assert.Equal("Generals Online (Test)", NameFrom("  Generals Online (Test) "));
		Assert.Equal(AccountsSettings.DefaultServiceName, NameFrom(null));
		Assert.Equal(AccountsSettings.DefaultServiceName, NameFrom(" "));
	}

	// the game drops a name it cannot show, so the service refuses to start with one
	[Theory]
	[InlineData("line\nbreak")]
	[InlineData("tab\there")]
	public void ANameTheGameCannotShowIsRefused(string name)
	{
		Assert.Throws<InvalidOperationException>(() => NameFrom(name));
	}

	[Fact]
	public void TheLimitCountsBytesNotCharacters()
	{
		Assert.Equal(new string('x', AccountsSettings.ServiceNameMaxBytes), NameFrom(new string('x', AccountsSettings.ServiceNameMaxBytes)));
		// 33 two-byte characters are 66 bytes
		Assert.Throws<InvalidOperationException>(() => NameFrom(new string('é', 33)));
	}
}
