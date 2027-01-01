using Microsoft.Extensions.Configuration;
using Xunit;

namespace GenOnlineService.Tests;

public class ModuleAllowListTests
{
	[Theory]
	[InlineData("kernel32.dll", "c:/windows/system32")]
	[InlineData("nvd3dum.dll", "c:/windows/system32/driverstore/filerepository/nv_dispi.inf_amd64_1234")]
	[InlineData("d3d9.dll", "d:/windows/syswow64")]
	[InlineData("comctl32.dll", "c:/windows/winsxs/x86_microsoft.windows.common-controls_6595b64144ccf1df_6.0.22621.1_none_1")]
	[InlineData("gameoverlayrenderer.dll", "c:/program files (x86)/steam")]
	[InlineData("discordhook.dll", "c:/users/player/appdata/local/discord/app-1.0.9200/modules/discord_hook-1/discord_hook")]
	[InlineData("rtsshooks.dll", "c:/program files (x86)/rivatuner statistics server")]
	[InlineData("graphics-hook32.dll", "c:/program files/obs-studio/data/obs-plugins/win-capture")]
	[InlineData("mpehttpext.dll", "//?/c:/windows/system32")]
	[InlineData("mpehttpext.dll", "/?/c:/windows/system32")]
	[InlineData("kernel32.dll", @"\\.\c:\windows\system32")]
	public void ADefaultModuleIsAllowed(string module, string directory)
	{
		Assert.True(AntiCheatModuleAllowList.IsAllowedByDefault(module, directory));
	}

	[Theory]
	[InlineData("cheat.dll", "c:/users/player/desktop")]
	[InlineData("kernel32.dll", "c:/windows/system32x")]
	[InlineData("kernel32.dll", "c:/games/windows/system32/../../desktop/x")]
	[InlineData("gameoverlayrenderer.dll", "c:/users/player/desktop")]
	[InlineData("rtsshooks.dll", "c:/temp")]
	[InlineData("kernel32.dll", "c:/windows/system32/../../users/player/desktop")]
	[InlineData("injector.dll", "c:/program files (x86)/steam")]
	[InlineData("cheat.dll", "//?/c:/users/player/desktop")]
	[InlineData("cheat.dll", "//?/unc/server/share/windows/system32")]
	public void AnythingElseIsNotAllowedByDefault(string module, string directory)
	{
		Assert.False(AntiCheatModuleAllowList.IsAllowedByDefault(module, directory));
	}

	// The live configuration trusts these by name
	private static readonly AntiCheatModuleAllowList.Snapshot s_byName = AntiCheatModuleAllowList.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
	{
		["allowed_modules:0"] = "genonline_zerohour.exe",
		["allowed_modules:1"] = "steamclient.dll",
		["allowed_modules:2"] = "steam_api.dll",
		["allowed_module_paths:0"] = "c:/program files/eset"
	}).Build());

	[Theory]
	[InlineData("genonline_zerohour.exe", "c:/users/player/appdata/local/genonline/zerohour/versions/1")]
	[InlineData("genonline_eos.dll", "c:/users/player/appdata/local/genonline/zerohour/plugins/genonline_eos")]
	[InlineData("genonline_zerohour.exe", "d:/games/generals online/zerohour/live")]
	[InlineData("genonline_zerohour.exe", "d:/my games/zerohour/versions/genonline_zerohour@2026.12.2")]
	[InlineData("genonline_zerohour.exe", "d:/my games/zerohour/replays/versions/genonline_zerohour@2026.11.0")]
	[InlineData("genonline_generals.exe", "d:/my games/generals/test")]
	[InlineData("genonline_zerohour.exe", "c:/games/zero hour/genonline/live")]
	[InlineData("genonline_eos.dll", "d:/games/generals online/zerohour/live/plugins/genonline_eos")]
	[InlineData("steamclient.dll", "d:/steam")]
	[InlineData("steam_api.dll", "d:/games/zerohour")]
	[InlineData("eamsi.dll", "d:/program files/eset/security")]
	public void AConfiguredModuleIsAllowed(string module, string directory)
	{
		Assert.True(AntiCheatModuleAllowList.IsAllowed(module, directory, s_byName));
	}

	[Theory]
	[InlineData("genonline_zerohour.exe", "c:/users/player/desktop")]
	[InlineData("genonline_zerohour.exe", "c:/users/player/desktop/zerohour")]
	[InlineData("genonline_zerohour.exe", "c:/users/player/desktop/zerohour/livecheat")]
	[InlineData("cheat.dll", "d:/games/generals online/zerohour/live")]
	[InlineData("steamclient.dll", "d:/games/generals online/zerohour/live")]
	[InlineData("steamclient.dll", "c:/users/player/desktop")]
	[InlineData("steamclient.dll", "c:/steam/../users/player/desktop")]
	[InlineData("steamclient.dll", "c:/users/player/steamcheat")]
	[InlineData("genonline_eos.dll", "c:/users/player/genonlinecheat")]
	[InlineData("cheat.dll", "c:/users/player/appdata/local/genonline/zerohour")]
	public void AConfiguredNameWithAKnownFolderIsNotAllowedElsewhere(string module, string directory)
	{
		Assert.False(AntiCheatModuleAllowList.IsAllowed(module, directory, s_byName));
	}

	[Theory]
	[InlineData("")]
	[InlineData("/")]
	[InlineData("c:/")]
	[InlineData(@"\\?\c:\")]
	public void AnAllowedPathWithoutAFolderAllowsNothing(string path)
	{
		AntiCheatModuleAllowList.Snapshot snapshot = AntiCheatModuleAllowList.Read(new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["allowed_module_paths:0"] = path }).Build());

		Assert.False(AntiCheatModuleAllowList.IsAllowed("cheat.dll", "c:/users/player/desktop", snapshot));
	}
}
