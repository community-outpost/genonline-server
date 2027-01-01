using System.Text.Json;
using GenOnlineService.Rules;
using GenOnlineService.TextRules;
using Xunit;

namespace GenOnlineService.Tests;

public class TextEventRuleTests
{
	[Fact]
	public void TheRecentCountCoversTheWindowPerPlayerKindAndOutcome()
	{
		DateTime now = DateTime.UtcNow;
		long player = 9_000_000_001;
		var events = new RuleTextEvents(ProbeServices.RuleEvents);
		Assert.Equal(1, events.Count(player, TextKinds.Chat, RuleTriggers.TextBlocked, now));
		Assert.Equal(2, events.Count(player, TextKinds.Chat, RuleTriggers.TextBlocked, now.AddMinutes(5)));
		Assert.Equal(1, events.Count(player, TextKinds.LobbyName, RuleTriggers.TextBlocked, now.AddMinutes(5)));
		Assert.Equal(1, events.Count(player, TextKinds.Chat, RuleTriggers.TextFlagged, now.AddMinutes(5)));
		Assert.Equal(2, events.Count(player, TextKinds.Chat, RuleTriggers.TextBlocked, now.AddMinutes(12)));
	}

	[Fact]
	public void TheTextEventsCarryTheKindTheCountsAndThePlayerFields()
	{
		foreach (string trigger in new[] { RuleTriggers.TextBlocked, RuleTriggers.TextFlagged })
		{
			Assert.True(RuleFields.Find(RuleEventFields.TextKind)!.IsProvidedBy(trigger));
			Assert.True(RuleFields.Find(RuleEventFields.TextRecent)!.IsProvidedBy(trigger));
			Assert.All(TextWordClasses.All, c => Assert.True(RuleFields.Find(RuleEventFields.TextWords(c))!.IsProvidedBy(trigger)));
			Assert.True(RuleFields.Find("user.sanctions.active_mute")!.IsProvidedBy(trigger));
		}
		Assert.False(RuleFields.Find(RuleEventFields.TextKind)!.IsProvidedBy(RuleTriggers.SignIn));
	}

	[Fact]
	public void ARuleCanMuteAfterThreeBlockedChatLines()
	{
		var document = new RuleDocument
		{
			Nodes =
			[
				new RuleNode { Id = "t", Kind = RuleNodeKinds.Trigger, Event = new RuleNodeEvent { Action = RuleTriggers.TextBlocked } },
				new RuleNode { Id = "c", Kind = RuleNodeKinds.Condition, Query = new RuleQuery { Match = RuleGroupMatches.All, Rules =
				[
					new RuleQuery { Field = RuleEventFields.TextKind, Operator = RuleOperators.Equals, Value = JsonSerializer.SerializeToElement(TextKinds.Chat) },
					new RuleQuery { Field = RuleEventFields.TextRecent, Operator = RuleOperators.GreaterThan, Value = JsonSerializer.SerializeToElement(2) }
				] } },
				new RuleNode { Id = "a", Kind = RuleNodeKinds.Action, Action = RuleActionKinds.Mute, DurationS = 3600, Reason = "Three blocked chat lines in ten minutes." }
			],
			Edges = [new RuleEdge { From = "t", To = "c" }, new RuleEdge { From = "c", To = "a", Output = RuleOutputs.True }]
		};
		Assert.Empty(RuleDocuments.Validate(document));
	}
}
