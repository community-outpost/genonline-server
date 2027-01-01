using System.Text.Json;
using System.Text.Json.Nodes;
using GenOnlineService.Flags;

using Xunit;

namespace GenOnlineService.Tests;

public class FlagUsageProbeTests
{
	private static FlagDefinition Flag(string key) => new() { Key = key, Type = FlagTypes.Bool, Scope = FlagScopes.Service, Label = key, Group = "test", Value = JsonSerializer.SerializeToElement(true) };

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFlagTheServiceReadsCannotBeArchivedMovedOrLeftOut(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var staff = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = "staff", Source = ModerationSources.Cli };
		var catalog = new FlagCatalog(new FlagRepository());
		var flags = new FlagService(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new FlagRepository(), catalog, ProbeServices.Signals);
		FlagDefinition read = Flag("test.usage_read"), unread = Flag("test.usage_unread");
		Assert.Null((await flags.Create(read, staff)).Failure);
		Assert.Null((await flags.Create(unread, staff)).Failure);

		catalog.Get(read.Key, false);

		Assert.Equal(FlagCodes.InUse, (await flags.Archive(read.Key, null, staff)).Failure?.Code);
		Assert.Equal(FlagCodes.InUse, (await flags.Update(read.Key, read with { Scope = FlagScopes.Client }, null, staff)).Failure?.Code);
		Assert.Equal(FlagCodes.InUse, (await flags.Import(Flagd.ToDocument([unread]), staff)).Failure?.Code);
		Assert.Null((await flags.Update(read.Key, read with { Description = "changed" }, null, staff)).Failure);
		Assert.Null((await flags.Archive(unread.Key, null, staff)).Failure);
		Assert.False((await flags.GetDraft(read.Key))!.Archived);
		Assert.True((await flags.GetDraft(unread.Key))!.Archived);
	}
}
