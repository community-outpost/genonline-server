using GenOnlineService.Flags;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace GenOnlineService.Tests;

public class FlagSeedTests
{
	[Fact]
	public void ClientsDefaultToSmallScreenshotsAndLobbyHostMigration()
	{
		var config = (JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!;
		var flags = FlagSeed.FromGroupedConfig(config).ToDictionary(flag => flag.Key);
		Assert.Equal(960, flags["client.telemetry.screenshot_width"].Value.GetInt32());
		Assert.Equal(540, flags["client.telemetry.screenshot_height"].Value.GetInt32());
		Assert.True(flags["client.lobby.host_migration"].Value.GetBoolean());
	}

	[Fact]
	public void ClientsSendNoMatchEventsUntilTheFlagIsTurnedOn()
	{
		var config = (JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!;
		var flags = FlagSeed.FromGroupedConfig(config).ToDictionary(flag => flag.Key);
		Assert.False(flags["client.telemetry.match_events"].Value.GetBoolean());
		Assert.False(flags["client.feedback.enabled"].Value.GetBoolean());
	}

	// The keys the 2026.12.6 client reads from service_config with its built in default and the range it clamps to
	private static readonly (string Key, string Type, string Default, double? Min, double? Max)[] s_clientKeys =
	[
		("client.connection.relay_only", "bool", "false", null, null),
		("client.connection.ice_engine", "choice", "\"webrtc\"", null, null),
		("client.connection.use_mapped_port", "bool", "true", null, null),
		("client.connection.retry_signalling", "bool", "true", null, null),
		("client.connection.reconnect_timeout_ms", "int", "30000", 10000, 60000),
		("client.connection.probe_lobby_interval_ms", "int", "250", 50, 5000),
		("client.connection.probe_match_interval_ms", "int", "1000", 50, 10000),
		("client.connection.wifi_low_latency", "bool", "true", null, null),
		("client.send.mode", "choice", "\"datagram\"", null, null),
		("client.send.direct", "bool", "true", null, null),
		("client.send.frames_per_packet", "int", "2", 1, 16),
		("client.send.frames_per_packet_lossy", "int", "1", 0, 8),
		("client.send.flush_every_frame", "bool", "true", null, null),
		("client.send.redundancy", "bool", "true", null, null),
		("client.send.redundancy_window_ms", "int", "0", 0, 5000),
		("client.send.redundancy_burst_ms", "int", "150", 0, 1000),
		("client.send.fast_resend", "bool", "true", null, null),
		("client.input_delay.controller", "bool", "true", null, null),
		("client.input_delay.margin_frames", "int", "1", 0, 10),
		("client.input_delay.min_frames", "int", "0", 0, 30),
		("client.input_delay.max_frames", "int", "64", 30, 128),
		("client.input_delay.ceiling_percent", "int", "0", 0, 1000),
		("client.input_delay.fast_recovery", "bool", "true", null, null),
		("client.input_delay.decision_interval_ms", "int", "1000", 100, 60000),
		("client.input_delay.fps_history_samples", "int", "30", 1, 128),
		("client.input_delay.slack_percent", "int", "30", 0, 200),
		("client.input_delay.formula.latency_window_ms", "int", "0", 0, 60000),
		("client.input_delay.formula.decrease_after_decisions", "int", "20", 0, 20),
		("client.input_delay.formula.repair_budget", "bool", "true", null, null),
		("client.disconnect.freeze_before_screen_ms", "int", "5000", 1000, 30000),
		("client.disconnect.remove_after_ms", "int", "60000", 10000, 180000),
		("client.lobby.host_migration", "bool", "false", null, null),
		("client.feedback.enabled", "bool", "false", null, null),
		("client.telemetry.screenshot_probes", "bool", "true", null, null),
		("client.telemetry.replay_upload", "bool", "true", null, null),
		("client.telemetry.stats_upload", "bool", "true", null, null),
		("client.telemetry.match_events", "bool", "false", null, null),
		("client.telemetry.screenshot_width", "int", "960", 16, 4096),
		("client.telemetry.screenshot_height", "int", "600", 16, 4096),
		("client.telemetry.screenshot_upload_bytes_per_sec", "int", "131072", 16384, 10485760),
		("client.telemetry.screenshot_slot_offset_ms", "int", "2000", 0, 10000),
		("client.gameplay_fixes.building_resumption_delay", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.chinook_passenger_dumping", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.black_lotus_cash_hack", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.no_xp_from_flame_kills", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.no_xp_from_helix_attachment_kills", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.no_xp_from_ocl_kills", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.no_xp_from_poison_kills", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.premature_battle_bus_death", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.structure_stealth_during_repair", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.sniping_empty_stinger_sites", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.nuke_outer_radius_search", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.nuke_outer_radius_damage", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.radar_warning_suppression", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.multi_crate_pickup", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.occupant_detection_via_drag_selection", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.perpetual_horde_bonus", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.tunnel_heal_stacking", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.unreliable_firestorms", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.diagonal_speed_discrepancy", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.diagonal_speed_average", "choice", "\"original\"", null, null),
		("client.gameplay_fixes.playable_area_restriction", "choice", "\"fixed\"", null, null),
		("client.gameplay_fixes.ping_wheel", "choice", "\"fixed\"", null, null)
	];

	// The service turns these on or sizes them differently on purpose
	private static readonly Dictionary<string, string> s_serviceDefaults = new()
	{
		["client.lobby.host_migration"] = "true",
		["client.telemetry.screenshot_height"] = "540"
	};

	[Fact]
	public void CatalogHoldsExactlyTheKeysTheClientReads()
	{
		var seeded = FlagSeed.FromGroupedConfig((JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!);
		Assert.Equal(s_clientKeys.Select(k => k.Key).Order(StringComparer.Ordinal), seeded.Select(f => f.Key).Order(StringComparer.Ordinal));
	}

	[Fact]
	public void CatalogEntriesMatchTheClientTypeDefaultAndRange()
	{
		var seeded = FlagSeed.FromGroupedConfig((JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!).ToDictionary(f => f.Key);
		foreach ((string key, string type, string clientDefault, double? min, double? max) in s_clientKeys)
		{
			FlagDefinition flag = seeded[key];
			Assert.True(type == flag.Type, key + " type");
			Assert.True((s_serviceDefaults.GetValueOrDefault(key) ?? clientDefault) == flag.Value.GetRawText(), key + " default");
			Assert.True(min == flag.Min && max == flag.Max, key + " range");
			Assert.False(String.IsNullOrWhiteSpace(flag.Description), key + " description");
			Assert.Null(FlagRules.Check(ProbeServices.StaffRoleMap, flag));
		}
	}

	private static List<FlagDefinition> Catalog() => FlagSeed.FromGroupedConfig((JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!);

	// A flag as the first seeding stored it, with the value only
	private static FlagDefinition Bare(FlagDefinition flag) => flag with { Description = null, Min = null, Max = null, Choices = null, Type = flag.Type == FlagTypes.Choice ? FlagTypes.String : flag.Type };

	[Fact]
	public void CompleteFillsEmptyMetadataOfTheOldSeedAndASecondRunChangesNothing()
	{
		foreach (FlagDefinition want in Catalog())
		{
			FlagDefinition? filled = FlagSeed.Complete(ProbeServices.StaffRoleMap, Bare(want), want);
			Assert.True(filled != null, want.Key);
			Assert.True(want.Description == filled!.Description && want.Min == filled.Min && want.Max == filled.Max && want.Type == filled.Type, want.Key);
			Assert.Equal(want.Value.GetRawText(), filled.Value.GetRawText());
			Assert.Null(FlagSeed.Complete(ProbeServices.StaffRoleMap, filled, want));
		}
	}

	[Fact]
	public void CompleteKeepsWhatStaffSet()
	{
		FlagDefinition want = Catalog().Single(f => f.Key == "client.send.frames_per_packet");
		FlagDefinition edited = Bare(want) with { Description = "Staff words", Min = 2, Max = 4, Unit = "ticks", Value = JsonDocument.Parse("3").RootElement.Clone() };
		Assert.Null(FlagSeed.Complete(ProbeServices.StaffRoleMap, edited, want));

		FlagDefinition mode = Catalog().Single(f => f.Key == "client.send.mode");
		FlagDefinition staffMode = Bare(mode) with { Value = JsonDocument.Parse("\"reliable\"").RootElement.Clone() };
		Assert.Equal("reliable", FlagSeed.Complete(ProbeServices.StaffRoleMap, staffMode, mode)!.Value.GetString());
		FlagDefinition other = Bare(mode) with { Value = JsonDocument.Parse("\"custom\"").RootElement.Clone() };
		Assert.Equal(FlagTypes.String, FlagSeed.Complete(ProbeServices.StaffRoleMap, other, mode)!.Type);
	}

	[Fact]
	public void TheLatencyWindowDescriptionNamesTheOffValueAndTheLowestSetting()
	{
		string text = Catalog().Single(f => f.Key == "client.input_delay.formula.latency_window_ms").Description!;
		Assert.Contains("0 turns it off", text);
		Assert.Contains("1001", text);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TopUpPublishesTheLiveDocumentPlusTheAddedKeysOnceAndLeavesStaffRowsAndTheDraftAlone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;

		var system = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = FlagSeed.Actor, Source = ModerationSources.Cli };
		var staff = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = "staff", Source = ModerationSources.Cli };
		string[] added = Catalog().Select(f => f.Key).Where(k => k.StartsWith("client.gameplay_fixes.", StringComparison.Ordinal) || k == "client.input_delay.ceiling_percent").ToArray();
		List<FlagDefinition> old = Catalog().Where(f => !added.Contains(f.Key)).Select(Bare).ToList();
		string cleared = old[1].Key, broken = old[3].Key;
		string drafted = old.First(f => f.Value.ValueKind == JsonValueKind.Number && f.Key != cleared && f.Key != broken).Key;
		var flags = new FlagService(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new FlagRepository(), new FlagCatalog(new FlagRepository()), ProbeServices.Signals);
		await flags.Import(Flagd.ToDocument(old), system);
		await flags.Publish(null, null, system);
		// staff change the draft after the publish and clear a description
		await flags.Update(drafted, (await flags.GetDraft(drafted))!.Flag with { Value = JsonDocument.Parse("12345").RootElement.Clone() }, null, staff);
		await flags.Update(cleared, (await flags.GetDraft(cleared))!.Flag with { Description = null }, null, staff);
		await using (AppDbContext db = probe.Open())
		{
			FlagRow row = await db.Flags.AsTracking().SingleAsync(f => f.Key == broken);
			row.Definition = "null";
			await db.SaveChangesAsync();
		}

		string liveBefore;
		await using (AppDbContext db = probe.Open())
		{
			liveBefore = (await db.FlagRevisions.SingleAsync()).Document;
		}
		await flags.TopUpAsync();

		await using (AppDbContext db = probe.Open())
		{
			List<FlagRevision> revisions = await db.FlagRevisions.OrderBy(r => r.Number).ToListAsync();
			Assert.Equal(2, revisions.Count);
			Assert.Equal(FlagSeed.TopUpComment, revisions[1].Comment);
			var before = (JsonObject)JsonNode.Parse(liveBefore)!["flags"]!;
			var after = (JsonObject)JsonNode.Parse(revisions[1].Document)!["flags"]!;
			Assert.Equal(before.Select(f => f.Key).Concat(added).Order(StringComparer.Ordinal), after.Select(f => f.Key).Order(StringComparer.Ordinal));
			foreach ((string key, JsonNode? node) in before)
			{
				Assert.True(JsonNode.DeepEquals(node, after[key]), key + " stays as published");
			}
			Assert.Equal(added.Length, await db.Flags.CountAsync(f => added.Contains(f.Key)));
			Assert.NotEqual("12345", after[drafted]!["variants"]!["default"]!.ToJsonString());

			Assert.Null(FlagService.Deserialize((await db.Flags.SingleAsync(f => f.Key == cleared)).Definition).Description);
			Assert.Equal(12345, FlagService.Deserialize((await db.Flags.SingleAsync(f => f.Key == drafted)).Definition).Value.GetInt32());
			Assert.Equal("null", (await db.Flags.SingleAsync(f => f.Key == broken)).Definition);
			Assert.Contains(await db.AuditLog.ToListAsync(), a => a.Reason == FlagSeed.TopUpComment);
		}

		await using (AppDbContext db = probe.Open())
		{
			int audits = await db.AuditLog.CountAsync();
			await flags.TopUpAsync();
			Assert.Equal(2, await db.FlagRevisions.CountAsync());
			Assert.Equal(audits, await db.AuditLog.CountAsync());
		}
	}
}
