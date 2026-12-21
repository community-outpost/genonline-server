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

using System.Text.Json;
using GenOnlineService.Flags;
using GenOnlineService.Portal.Client;
using Xunit;

namespace GenOnlineService.Tests
{
	public class PortalConfigTests
	{
		private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

		private static PortalFlag Timeout(params PortalFlagRule[] rules) => new()
		{
			Key = "client.disconnect.remove_after_ms",
			Label = "Remove a player after",
			Group = "Disconnect",
			Type = "int",
			Unit = "ms",
			Min = 10000,
			Max = 180000,
			Value = Json("60000"),
			Rules = rules
		};

		private static PortalFlagRule Rule(string kind, string value, params string[] values) => new()
		{
			Kind = kind,
			Values = kind == "percentage" ? null : values,
			Percent = kind == "percentage" ? int.Parse(values[0]) : null,
			Value = Json(value)
		};

		[Theory]
		[InlineData("client", "Input delay", "Input delay ceiling", "%", "client.input_delay.ceiling_percent")]
		[InlineData("client", "Disconnect", "Remove a player after", "ms", "client.disconnect.remove_a_player_after_ms")]
		[InlineData("client", "Input delay / Formula", "Repair budget", "", "client.input_delay.formula.repair_budget")]
		[InlineData("service", "Matchmaking", "Grace period", "seconds", "matchmaking.grace_period_seconds")]
		[InlineData("client", "Gameplay fixes", "Chinook passenger dumping", "", "client.gameplay_fixes.chinook_passenger_dumping")]
		[InlineData("client", "Lobby", "Wait (ms)", "ms", "client.lobby.wait_ms")]
		[InlineData("client", "Télémétrie", "Écran", "", "client.telemetrie.ecran")]
		public void TheSuggestedKeyFollowsTheGroupAndTheName(string scope, string group, string name, string unit, string key)
		{
			string suggested = PortalConfig.SuggestKey(scope, group, name, unit);
			Assert.Equal(key, suggested);
			Assert.True(FlagRules.IsValidKey(suggested));
		}

		[Fact]
		public void AServiceKeyThatWouldStartWithADigitGetsALetterInFront()
		{
			string key = PortalConfig.SuggestKey("service", "2v2", "Wait", null);
			Assert.Equal("x2v2.wait", key);
			Assert.True(FlagRules.IsValidKey(key));
		}

		[Theory]
		[InlineData("client.lobby.host_migration")]
		[InlineData("client")]
		[InlineData("Client.lobby")]
		[InlineData("client..lobby")]
		[InlineData("draft")]
		[InlineData("revisions")]
		[InlineData("client.lobby-host")]
		[InlineData("")]
		public void ThePortalChecksAKeyAsTheServiceDoes(string key)
		{
			Assert.Equal(FlagRules.IsValidKey(key), PortalConfig.IsValidKey(key));
		}

		[Fact]
		public void ThePortalLimitsAreTheServiceLimits()
		{
			Assert.Equal(FlagRules.MaximumKeyLength, PortalConfig.MaximumKeyLength);
			Assert.Equal(FlagRules.MaximumLabelLength, PortalConfig.MaximumLabelLength);
			Assert.Equal(FlagRules.MaximumDescriptionLength, PortalConfig.MaximumDescriptionLength);
			Assert.Equal(FlagRules.MaximumGroupLength, PortalConfig.MaximumGroupLength);
			Assert.Equal(FlagRules.MaximumUnitLength, PortalConfig.MaximumUnitLength);
			Assert.Equal(FlagRules.MaximumRules, PortalConfig.MaximumRules);
		}

		[Fact]
		public void ChoicesTakeALabelAfterTheEqualsSign()
		{
			Assert.True(PortalConfig.TryParseChoices("original=Original, fixed=Fixed", out List<PortalFlagChoice> choices, out string? problem));
			Assert.Null(problem);
			Assert.Equal(["\"original\"", "\"fixed\""], choices.Select(c => c.Value.GetRawText()));
			Assert.Equal(["Original", "Fixed"], choices.Select(c => c.Label));
		}

		[Fact]
		public void AChoiceWithoutALabelIsLabelledByItsValue()
		{
			Assert.True(PortalConfig.TryParseChoices("original, fixed", out List<PortalFlagChoice> choices, out _));
			Assert.Equal(["Original", "Fixed"], choices.Select(c => c.Label));
		}

		[Theory]
		[InlineData("")]
		[InlineData("original, original")]
		[InlineData("=Original")]
		public void BadChoicesAreRefusedWithAReason(string text)
		{
			Assert.False(PortalConfig.TryParseChoices(text, out _, out string? problem));
			Assert.False(String.IsNullOrEmpty(problem));
		}

		[Fact]
		public void TheRangeReadsWithItsUnit()
		{
			Assert.Equal("10000 to 180000 ms", PortalConfig.RangeText(Timeout()));
			Assert.Equal("At most 64 characters", PortalConfig.RangeText(new PortalFlag { Type = "string", Max = 64 }));
			Assert.Null(PortalConfig.RangeText(new PortalFlag { Type = "bool" }));
		}

		[Fact]
		public void ARuleReadsAsASentence()
		{
			PortalFlag flag = Timeout(Rule("role", "120000", "caster", "admin"));
			Assert.Equal("When the player holds the role caster or admin, use 120000 ms", PortalConfig.RuleSentence(flag, flag.Rules[0]));
			Assert.Equal("When the player is from IR, AF or IQ", PortalConfig.RuleCondition(Rule("country", "45000", "IR", "AF", "IQ")));
			Assert.Equal("For 10% of the other players", PortalConfig.RuleCondition(Rule("percentage", "90000", "10")));
		}

		[Fact]
		public void TheFirstMatchingRuleDecides()
		{
			PortalFlag flag = Timeout(Rule("role", "120000", "caster"), Rule("country", "45000", "IR"));
			PortalFlagPreviewResult result = PortalFlagPreview.Evaluate(flag, ["caster"], null, "ir");
			Assert.Equal(0, result.Rule);
			Assert.Equal("120000", result.Value.GetRawText());

			result = PortalFlagPreview.Evaluate(flag, ["player"], null, "IR");
			Assert.Equal(1, result.Rule);
			Assert.Equal("45000", result.Value.GetRawText());
		}

		[Fact]
		public void APlayerNoRuleMatchesGetsTheValueForEveryoneElse()
		{
			PortalFlag flag = Timeout(Rule("client", "30000", "genonline-beta"));
			PortalFlagPreviewResult result = PortalFlagPreview.Evaluate(flag, [], "genonline", "NL");
			Assert.Null(result.Rule);
			Assert.Null(result.Share);
			Assert.Equal("60000", result.Value.GetRawText());
		}

		[Fact]
		public void ALastShareRuleIsReportedForThePlayersNothingElseMatched()
		{
			PortalFlag flag = Timeout(Rule("role", "120000", "caster"), Rule("percentage", "90000", "10"));
			PortalFlagPreviewResult result = PortalFlagPreview.Evaluate(flag, [], null, null);
			Assert.Null(result.Rule);
			Assert.Equal(10, result.Share?.Percent);
			Assert.Equal("60000", result.Value.GetRawText());
		}

		[Fact]
		public void OnlyAChangedSettingCanBeUndone()
		{
			var changes = new PortalFlagChanges { Changes = [new PortalFlagChange { Key = "client.lobby.host_migration", Before = new PortalFlag { Key = "client.lobby.host_migration" } }] };
			PortalDraftFlag Draft(string status, bool usedByService = false) => new() { Flag = new PortalFlag { Key = "client.lobby.host_migration" }, Status = status, UsedByService = usedByService };

			Assert.False(PortalConfigDraft.CanUndo(Draft("unchanged"), changes));
			Assert.True(PortalConfigDraft.CanUndo(Draft("changed"), changes));
			Assert.False(PortalConfigDraft.CanUndo(Draft("changed"), new PortalFlagChanges()));
			Assert.True(PortalConfigDraft.CanUndo(Draft("archived"), changes));
			Assert.True(PortalConfigDraft.CanUndo(Draft("added"), changes));
			Assert.False(PortalConfigDraft.CanUndo(Draft("added", usedByService: true), changes));
		}

		[Fact]
		public void SearchMatchesTheNameTheKeyTheDescriptionAndTheGroup()
		{
			PortalDraftFlag Draft(string key, string label, string group, string? description = null) => new() { Flag = new PortalFlag { Key = key, Label = label, Group = group, Description = description }, Status = "unchanged" };
			PortalDraftFlag[] flags =
			[
				Draft("client.disconnect.remove_after_ms", "Remove a player after", "Disconnect", "A player who has not come back leaves the match."),
				Draft("client.lobby.host_migration", "Host migration", "Lobby"),
				Draft("client.telemetry.replay_upload", "Replay upload", "Telemetry")
			];
			Assert.Equal(["Disconnect"], PortalConfigDraft.Groups(flags, "come back").Select(g => g.Key));
			Assert.Equal(["Lobby"], PortalConfigDraft.Groups(flags, "host_migration").Select(g => g.Key));
			Assert.Equal(["Telemetry"], PortalConfigDraft.Groups(flags, "telemetry").Select(g => g.Key));
			Assert.Equal(3, PortalConfigDraft.Groups(flags, " ").Count());
		}

		[Theory]
		[InlineData("gameplay_fixes", "Gameplay fixes")]
		[InlineData("input_delay", "Input delay")]
		[InlineData("Input delay / Formula", "Input delay / Formula")]
		[InlineData("Lobby", "Lobby")]
		public void AGroupNamedByItsKeyReadsAsWords(string group, string title)
		{
			Assert.Equal(title, PortalConfig.GroupTitle(group));
		}

		[Theory]
		[InlineData("gameplay_fixes", true)]
		[InlineData("Gameplay fixes", true)]
		[InlineData("Lobby", false)]
		public void OnlyTheGameplayFixesSayTheHostsFixesApply(string group, bool fixes)
		{
			Assert.Equal(fixes, PortalConfig.IsGameplayFixes(group));
			Assert.Equal(fixes, PortalConfig.GroupNote(group) != null);
		}

		[Theory]
		[InlineData("Input delay / Formula", "group-input-delay-formula")]
		[InlineData("Gameplay fixes", "group-gameplay-fixes")]
		public void AGroupHasAnAnchor(string group, string anchor)
		{
			Assert.Equal(anchor, PortalConfigDraft.GroupAnchor(group));
		}
	}
}
