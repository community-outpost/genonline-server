using GenOnlineService.Catalog;
using GenOnlineService.Flags;
using System.Text.Json.Nodes;
using Xunit;

namespace GenOnlineService.Tests;

public class CatalogSignalsTests
{
	[Fact]
	public async Task AChangeReloadsItsOwnCatalogAndTheTickReloadsAll()
	{
		List<string> reloaded = [];
		var signals = new CatalogSignals(null!);
		signals.Register(CatalogResources.Flags, _ => { reloaded.Add("flags"); return Task.CompletedTask; });
		signals.Register(CatalogResources.Motd, _ => { reloaded.Add("motd"); return Task.CompletedTask; });

		await signals.ChangedAsync(null!, CatalogResources.Motd, 1);
		Assert.Equal(["motd"], reloaded);

		// nobody registered playlists here
		await signals.ChangedAsync(null!, CatalogResources.Playlists, 1);
		Assert.Equal(["motd"], reloaded);

		reloaded.Clear();
		await signals.ReloadAllAsync(null!);
		Assert.Equal(["flags", "motd"], reloaded.Order());
	}

	[Fact]
	public void AFlagAnswersItsFallbackUntilARevisionIsLive()
	{
		var catalog = new FlagCatalog(new FlagRepository());
		Assert.True(catalog.Get("test.catalog_flag", true));

		JsonObject document = Flagd.ToDocument([new FlagDefinition { Key = "test.catalog_flag", Type = FlagTypes.Bool, Scope = FlagScopes.Service, Value = System.Text.Json.JsonSerializer.SerializeToElement(false), Enabled = true }]);
		catalog.Install(FlagSnapshot.Parse(3, document.ToJsonString()));

		Assert.Equal(3, catalog.Current.Revision);
		Assert.False(catalog.Get("test.catalog_flag", true));
		ServiceFlags.Unregister("test.catalog_flag");
	}
}
