/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GenOnlineService.Flags
{
	public static class FlagSeed
	{
		private static readonly ILogger s_log = AppLog.For(typeof(FlagSeed));

		public const string Actor = "system";
		public const string Comment = "Seeded from data/serviceconfig.json";

		public const string ServiceConfig = """
		{
			"connection": {
				"relay_only": false,
				"ice_engine": "webrtc",
				"use_mapped_port": true,
				"retry_signalling": true,
				"reconnect_timeout_ms": 30000,
				"probe_lobby_interval_ms": 250,
				"probe_match_interval_ms": 1000,
				"wifi_low_latency": true
			},
			"send": {
				"mode": "datagram",
				"direct": true,
				"frames_per_packet": 2,
				"frames_per_packet_lossy": 1,
				"flush_every_frame": true,
				"redundancy": true,
				"redundancy_window_ms": 0,
				"redundancy_burst_ms": 150,
				"fast_resend": true
			},
			"input_delay": {
				"controller": true,
				"margin_frames": 1,
				"min_frames": 0,
				"max_frames": 64,
				"ceiling_percent": 0,
				"fast_recovery": true,
				"decision_interval_ms": 1000,
				"fps_history_samples": 30,
				"slack_percent": 30,
				"formula": {
					"latency_window_ms": 0,
					"decrease_after_decisions": 20,
					"repair_budget": true
				}
			},
			"disconnect": {
				"freeze_before_screen_ms": 5000,
				"remove_after_ms": 60000
			},
			"lobby": {
				"host_migration": true
			},
			"feedback": {
				"enabled": false
			},
			"telemetry": {
				"screenshot_probes": true,
				"replay_upload": true,
				"stats_upload": true,
				"match_events": false,
				"screenshot_width": 960,
				"screenshot_height": 540,
				"screenshot_upload_bytes_per_sec": 131072,
				"screenshot_slot_offset_ms": 2000
			},
			"gameplay_fixes": {
				"building_resumption_delay": "fixed",
				"chinook_passenger_dumping": "original",
				"black_lotus_cash_hack": "original",
				"no_xp_from_flame_kills": "fixed",
				"no_xp_from_helix_attachment_kills": "original",
				"no_xp_from_ocl_kills": "original",
				"no_xp_from_poison_kills": "fixed",
				"premature_battle_bus_death": "fixed",
				"structure_stealth_during_repair": "fixed",
				"sniping_empty_stinger_sites": "fixed",
				"nuke_outer_radius_search": "fixed",
				"nuke_outer_radius_damage": "fixed",
				"radar_warning_suppression": "original",
				"multi_crate_pickup": "fixed",
				"occupant_detection_via_drag_selection": "fixed",
				"perpetual_horde_bonus": "original",
				"tunnel_heal_stacking": "original",
				"unreliable_firestorms": "fixed",
				"diagonal_speed_discrepancy": "original",
				"diagonal_speed_average": "original",
				"playable_area_restriction": "fixed",
				"ping_wheel": "fixed"
			}
		}
		""";

		// What staff read on the game config page, with the range the game clamps the value to
		private sealed record Detail(string Description, double? Min = null, double? Max = null, string? Unit = null, string[]? Choices = null);

		private static readonly string[] s_fixChoices = ["original", "fixed"];

		private static Detail Fix(string description) => new(description, Choices: s_fixChoices);

		private static readonly Dictionary<string, Detail> s_details = new(StringComparer.Ordinal)
		{
			["client.connection.relay_only"] = new("Sends all peer traffic through the relay servers and never directly between players."),
			["client.connection.ice_engine"] = new("The library that finds a path between two players, WebRTC or the native one or the library default.", Choices: ["webrtc", "native", "default"]),
			["client.connection.use_mapped_port"] = new("Connects to the port a peer announced instead of letting the library pick one."),
			["client.connection.retry_signalling"] = new("Tries a failed peer connection again over the signalling channel before giving up."),
			["client.connection.reconnect_timeout_ms"] = new("How long a retried or established peer connection may take before it counts as failed, the first attempt always keeps 10 seconds.", 10000, 60000),
			["client.connection.probe_lobby_interval_ms"] = new("Time between latency probes sent to each peer while the player is not in a match.", 50, 5000),
			["client.connection.probe_match_interval_ms"] = new("Time between latency probes sent to each peer during a match.", 50, 10000),
			["client.connection.wifi_low_latency"] = new("Switches the Wi-Fi adapter to its low latency mode during a match so background scans do not stall the game."),
			["client.send.mode"] = new("Sends commands as unreliable datagrams with the game repairing losses, or as reliable messages the network library retransmits.", Choices: ["datagram", "reliable"]),
			["client.send.direct"] = new("Every player sends commands straight to each peer while the mesh is up instead of through the router."),
			["client.send.frames_per_packet"] = new("How many frames go into one packet, the send interval.", 1, 16, "frames"),
			["client.send.frames_per_packet_lossy"] = new("The send interval used while commands are being repeated because of loss, 0 keeps the normal interval.", 0, 8, "frames"),
			["client.send.flush_every_frame"] = new("Flushes the network library after each frame so packets leave at once."),
			["client.send.redundancy"] = new("Repeats commands that are not acknowledged yet inside packets that go out anyway."),
			["client.send.redundancy_window_ms"] = new("How long to wait before a command is repeated, 0 uses twice the smoothed round trip with a floor of 100 ms.", 0, 5000),
			["client.send.redundancy_burst_ms"] = new("The longest burst of lost packets the repeats cover, which also caps how many repeats are sent.", 0, 1000),
			["client.send.fast_resend"] = new("Resends a lost message after the round trip plus twice the jitter instead of four times the jitter."),
			["client.input_delay.controller"] = new("Sets the input delay from the arrival margin of each player pair instead of the latency formula."),
			["client.input_delay.margin_frames"] = new("Spare frames each direction of a player pair keeps in its arrival margin.", 0, 10, "frames"),
			["client.input_delay.min_frames"] = new("The lowest input delay, 0 uses the send interval plus 3 frames.", 0, 30, "frames"),
			["client.input_delay.max_frames"] = new("The highest input delay, 128 is the retail value.", 30, 128, "frames"),
			["client.input_delay.ceiling_percent"] = new("Caps the input delay at this percent of the delay the latency needs, never below the floor plus 12 frames, 0 turns the cap off.", 0, 1000),
			["client.input_delay.fast_recovery"] = new("Lets the input delay fall by a third of the excess per step, and back to the recent need after a single spike."),
			["client.input_delay.decision_interval_ms"] = new("Time between two input delay decisions.", 100, 60000),
			["client.input_delay.fps_history_samples"] = new("How many one second frame rate samples the median frame rate is taken from.", 1, 128),
			["client.input_delay.slack_percent"] = new("Percent added to the measured round trip, which also sets the starting input delay.", 0, 200),
			["client.input_delay.formula.latency_window_ms"] = new("Window the round trip is averaged over, 0 turns it off and averages since the last decision, any other value must be at least 1001.", 0, 60000),
			["client.input_delay.formula.decrease_after_decisions"] = new("How many decisions in a row must ask for less before the input delay falls, 0 follows at once as retail does.", 0, 20),
			["client.input_delay.formula.repair_budget"] = new("Adds one send interval to the input delay while a connection repeats commands."),
			["client.disconnect.freeze_before_screen_ms"] = new("How long the game may stay stuck on one frame before the disconnect screen appears.", 1000, 30000),
			["client.disconnect.remove_after_ms"] = new("How long a player may stay silent on the disconnect screen before being removed from the match.", 10000, 180000),
			["client.lobby.host_migration"] = new("Lets a lobby pick a new host when the host leaves instead of closing."),
			["client.feedback.enabled"] = new("Shows the feedback dialog in the game and lets it send feedback to the service."),
			["client.telemetry.screenshot_probes"] = new("Lets the service ask the game for a screenshot."),
			["client.telemetry.replay_upload"] = new("Uploads the replay of a finished match."),
			["client.telemetry.stats_upload"] = new("Uploads the statistics of a finished match."),
			["client.telemetry.match_events"] = new("Sends the removals, disconnect votes and desync frame a player saw during a match."),
			["client.telemetry.screenshot_width"] = new("Width of an uploaded screenshot.", 16, 4096, "pixels"),
			["client.telemetry.screenshot_height"] = new("Height of an uploaded screenshot.", 16, 4096, "pixels"),
			["client.telemetry.screenshot_upload_bytes_per_sec"] = new("Upload speed limit for screenshots, the game keeps it between 16 KB and 10 MB per second.", 16384, 10485760, "bytes/s"),
			["client.telemetry.screenshot_slot_offset_ms"] = new("Delay that spreads the screenshot uploads of different players apart.", 0, 10000),
			["client.gameplay_fixes.building_resumption_delay"] = Fix("Fixed lets a builder resume a half built structure right after the previous builder died, original makes it wait."),
			["client.gameplay_fixes.chinook_passenger_dumping"] = Fix("Fixed lets the passengers leave a Chinook one after another, original drops all of them in a single frame."),
			["client.gameplay_fixes.black_lotus_cash_hack"] = Fix("Fixed makes the Black Lotus steal the cash amount set in the game data, original always steals up to 1000."),
			["client.gameplay_fixes.no_xp_from_flame_kills"] = Fix("Fixed gives the experience of a kill by burning to the unit that set the target on fire, original gives none."),
			["client.gameplay_fixes.no_xp_from_helix_attachment_kills"] = Fix("Fixed gives the experience of kills made by a structure on a Helix to the Helix, original gives none."),
			["client.gameplay_fixes.no_xp_from_ocl_kills"] = Fix("Fixed gives the experience of kills made by objects an ability creates to the unit that created them, original gives none."),
			["client.gameplay_fixes.no_xp_from_poison_kills"] = Fix("Fixed gives the experience of a kill by poison to the unit that poisoned the target, original gives none."),
			["client.gameplay_fixes.premature_battle_bus_death"] = Fix("Fixed lets a Battle Bus start its second life only when the damage after armor would kill it, original reacts to the damage before armor."),
			["client.gameplay_fixes.structure_stealth_during_repair"] = Fix("Fixed keeps a stealthed structure hidden while it is being repaired, original reveals it for the duration of the repair."),
			["client.gameplay_fixes.sniping_empty_stinger_sites"] = Fix("Fixed lets snipers target a Stinger Site that has soldiers and still ignores an empty one, original never allows it."),
			["client.gameplay_fixes.nuke_outer_radius_search"] = Fix("Fixed lets objects whose edge reaches into the outer blast radius of a nuke take damage, original only counts objects whose center is inside."),
			["client.gameplay_fixes.nuke_outer_radius_damage"] = Fix("Fixed measures the outer blast damage of a nuke halfway between the edge and the center of an object, which gives large structures fairer damage than the center alone."),
			["client.gameplay_fixes.radar_warning_suppression"] = Fix("Fixed shows an under attack radar warning for every new attack, original hides it map wide while an earlier one is still recent."),
			["client.gameplay_fixes.multi_crate_pickup"] = Fix("Fixed lets only the first unit collect a crate in a frame, original lets several units collect the same crate in one frame."),
			["client.gameplay_fixes.occupant_detection_via_drag_selection"] = Fix("Fixed keeps objects hidden by fog or stealth out of a drag selection in both games and lets a Zero Hour drag selection include enemy buildings and vehicles with passengers, original lets a Generals drag selection catch hidden objects and makes a Zero Hour drag selection skip enemy buildings and vehicles with passengers, which shows whether they are loaded."),
			["client.gameplay_fixes.perpetual_horde_bonus"] = Fix("Fixed removes the Nationalism and Fanaticism bonus of a unit that leaves its horde, original keeps it. Only horde modules that name no action are affected, stock units name one."),
			["client.gameplay_fixes.tunnel_heal_stacking"] = Fix("Fixed heals the units in a tunnel network once per frame, original heals them once per frame for every tunnel so more tunnels heal faster."),
			["client.gameplay_fixes.unreliable_firestorms"] = Fix("Fixed starts a firestorm when enough hits land inside the time window of the weapon, original expires hits with one global time limit and can miss the firestorm."),
			["client.gameplay_fixes.diagonal_speed_discrepancy"] = Fix("Fixed moves units at the same speed in every direction, original moves them up to 1.41 times faster diagonally."),
			["client.gameplay_fixes.diagonal_speed_average"] = Fix("Only counts while diagonal_speed_discrepancy is fixed. Fixed moves units at their authored speed, original scales it up by about 17 percent to keep the average pace close to the original game."),
			["client.gameplay_fixes.playable_area_restriction"] = Fix("Fixed keeps units and aircraft inside the playable area of a map, original lets them move outside it."),
			["client.gameplay_fixes.ping_wheel"] = Fix("Fixed lets players ping the map with the ping wheel, original has no map pings.")
		};

		public static List<FlagDefinition> FromGroupedConfig(JsonObject config)
		{
			var flags = new List<FlagDefinition>();
			Walk(config, [], flags);
			return flags;
		}

		private static void Walk(JsonObject node, List<string> path, List<FlagDefinition> flags)
		{
			foreach ((string name, JsonNode? child) in node)
			{
				if (child is JsonObject group)
				{
					Walk(group, [.. path, name], flags);
					continue;
				}
				if (child == null)
				{
					continue;
				}

				JsonElement value = Flagd.Element(child);
				(string label, string? unit) = FlagRules.LabelOf(name);
				string key = "client." + String.Join('.', path.Append(name));
				s_details.TryGetValue(key, out Detail? detail);
				flags.Add(new FlagDefinition
				{
					Key = key,
					Scope = FlagScopes.Client,
					Label = label,
					Group = path.Count == 0 ? "General" : String.Join(" / ", path.Select(p => FlagRules.LabelOf(p).Label)),
					Description = detail?.Description,
					Min = detail?.Min,
					Max = detail?.Max,
					Choices = detail?.Choices?.Select(c => new FlagChoice { Value = Flagd.Element(JsonValue.Create(c)!), Label = Char.ToUpperInvariant(c[0]) + c[1..] }).ToList(),
					Type = detail?.Choices != null ? FlagTypes.Choice : value.ValueKind switch
					{
						JsonValueKind.True or JsonValueKind.False => FlagTypes.Bool,
						JsonValueKind.Number => value.TryGetInt64(out _) ? FlagTypes.Int : FlagTypes.Number,
						_ => FlagTypes.String
					},
					Unit = detail?.Unit ?? unit,
					Value = value
				});
			}
		}

		// Fills what staff left empty and never changes a value, a description or a range that is set
		public static FlagDefinition? Complete(FlagDefinition have, FlagDefinition want)
		{
			FlagDefinition next = have;
			if (String.IsNullOrWhiteSpace(have.Description) && !String.IsNullOrWhiteSpace(want.Description))
			{
				next = next with { Description = want.Description };
			}
			if (have.Min == null && want.Min != null && have.Type is FlagTypes.Int or FlagTypes.Number)
			{
				next = next with { Min = want.Min };
			}
			if (have.Max == null && want.Max != null && have.Type is FlagTypes.Int or FlagTypes.Number)
			{
				next = next with { Max = want.Max };
			}
			if (String.IsNullOrWhiteSpace(have.Unit) && !String.IsNullOrWhiteSpace(want.Unit))
			{
				next = next with { Unit = want.Unit };
			}
			if (have.Choices == null && want.Choices != null && have.Type == FlagTypes.String && want.Choices.Any(c => c.Value.GetRawText() == have.Value.GetRawText()))
			{
				next = next with { Type = FlagTypes.Choice, Choices = want.Choices };
			}
			return next != have && FlagRules.Check(next) == null ? next : null;
		}

		public const string TopUpComment = "Catalog top-up";

		// Adds the catalog settings a database lacks as one new revision of the live document plus those keys, and fills empty metadata of rows nobody edited in the draft only
		public static async Task TopUpAsync(AppDbContext db)
		{
			var actor = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = Actor, Source = ModerationSources.Cli };
			try
			{
				List<FlagDefinition> wanted = FromGroupedConfig((JsonObject)JsonNode.Parse(ServiceConfig)!);
				await using var tx = await db.Database.BeginTransactionAsync();
				List<FlagRow> rows = await db.Flags.AsTracking().ToListAsync();
				FlagRevision? live = await db.FlagRevisions.AsNoTracking().OrderByDescending(r => r.Number).FirstOrDefaultAsync();
				if (rows.Count == 0 && live == null)
				{
					return;
				}

				Dictionary<string, FlagRow> byKey = rows.ToDictionary(r => r.Key);
				DateTime now = DateTime.UtcNow;
				var added = new List<FlagDefinition>();
				var filled = new List<string>();
				foreach (FlagDefinition flag in wanted)
				{
					try
					{
						if (!byKey.TryGetValue(flag.Key, out FlagRow? row))
						{
							db.Flags.Add(new FlagRow { Key = flag.Key, Definition = FlagStore.Serialize(flag), Version = 1, UpdatedBy = Actor, UpdatedAt = now });
							added.Add(flag);
						}
						else if (row.UpdatedBy == Actor && Complete((FlagDefinition?)FlagStore.Deserialize(row.Definition) ?? throw new JsonException("The stored flag definition is null"), flag) is FlagDefinition next)
						{
							row.Definition = FlagStore.Serialize(next);
							row.Version++;
							row.UpdatedAt = now;
							filled.Add(flag.Key);
						}
					}
					catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
					{
						s_log.LogWarning(ex, "Topping up the flag {Key} was skipped", flag.Key);
					}
				}
				if (added.Count == 0 && filled.Count == 0)
				{
					return;
				}
				await db.SaveChangesAsync();

				// built from the live document, so unpublished draft changes stay unpublished
				FlagRevision? revision = null;
				if (added.Count > 0 && live != null && JsonNode.Parse(live.Document) is JsonObject document && document["flags"] is JsonObject map)
				{
					foreach (FlagDefinition flag in added.Where(f => !map.ContainsKey(f.Key)))
					{
						map[flag.Key] = Flagd.ToDocument([flag])["flags"]![flag.Key]!.DeepClone();
					}
					(revision, Failure? failure) = await FlagStore.PublishDocument(db, document, TopUpComment, live, actor);
					if (failure != null)
					{
						return;
					}
				}
				await Database.Moderation.AddAuditEntry(db, actor, FlagActions.Import, AuditTargetKinds.Flag, revision?.Number, TopUpComment, new
				{
					top_up = true,
					revision = revision?.Number,
					added = added.Select(f => f.Key).Order(StringComparer.Ordinal).ToArray(),
					filled = filled.Order(StringComparer.Ordinal).ToArray()
				});
				await tx.CommitAsync();
				if (revision != null)
				{
					await Catalog.CatalogSignals.ChangedAsync(db, Catalog.CatalogResources.Flags, revision.Number);
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Topping up the flags failed");
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public static async Task EnsureAsync(AppDbContext db)
		{
			if (await db.Flags.AnyAsync() || await db.FlagRevisions.AnyAsync())
			{
				return;
			}

			var actor = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = Actor, Source = ModerationSources.Cli };
			List<FlagDefinition> flags = FromGroupedConfig((JsonObject)JsonNode.Parse(ServiceConfig)!);
			JsonObject document = Flagd.ToDocument(flags);
			try
			{
				(_, Failure? failure) = await FlagStore.Import(db, document, actor);
				if (failure == null)
				{
					(_, failure) = await FlagStore.Publish(db, Comment, null, actor);
				}
				if (failure != null)
				{
					s_log.LogError("Seeding the flags failed: {Code}", failure.Value.Code);
				}
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another copy seeded at the same moment
			}
		}
	}
}
