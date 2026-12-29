using System.Text.Json;
using GenOnlineService.TextRules;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class ChatTextRulesTests
{
	// "shit" is a flag word, "fuck" a block word in the seed lists the defaults carry
	[Theory]
	[InlineData("what the shit")]
	[InlineData("SHIT happens")]
	public void FlagWordsDoNotRefuseChat(string text)
	{
		Assert.Null(TextRuleService.Defaults.ChatRefusal(text));
	}

	[Fact]
	public void ExtremeBlockWordsStillRefuseChat()
	{
		Assert.Equal(TextChecks.ChatBlocked, TextRuleService.Defaults.ChatRefusal("you kkk")!.Value.Code);
	}

	[Fact]
	public void CleanChatPasses()
	{
		Assert.Null(TextRuleService.Defaults.ChatRefusal("good game"));
	}

	[Theory]
	[InlineData("fuck", TextOutcomes.Block)]
	[InlineData("shitlord", TextOutcomes.Block)]
	[InlineData("admin", TextOutcomes.Block)]
	[InlineData("Gandalf", TextOutcomes.Allow)]
	public void DisplayNamesAreCheckedAsBefore(string name, string outcome)
	{
		Assert.Equal(outcome, TextRuleService.Defaults.Check(TextKinds.DisplayName, name).Outcome);
		Assert.Equal(outcome == TextOutcomes.Block, TextRuleService.Defaults.NameRefusal(name) != null);
	}

	[Theory]
	[InlineData("fuck lobby", true)]
	[InlineData("shit lobby", false)]
	[InlineData("friendly lobby", false)]
	public void LobbyNamesAreCheckedAsBefore(string name, bool refused)
	{
		Failure? failure = TextRuleService.Defaults.LobbyNameRefusal(name);
		Assert.Equal(refused, failure != null);
		if (refused)
		{
			Assert.Equal(ErrorCodes.NameReserved, failure!.Value.Code);
		}
	}

	private static string Json(object parameters) => JsonSerializer.Serialize(parameters, RealtimeJson.Create());

	private static TextRuleSet SetWithChat(TextKindDecisions chat, params TextRuleTerm[] terms)
	{
		return TextRuleTestSets.Set(terms.Select(TextChecks.Info), table: TextRuleTestSets.WithChat(chat));
	}

	[Fact]
	public void ChatRefusalCarriesTheCategoryAndNeverTheWord()
	{
		Failure refusal = TextRuleService.Defaults.ChatRefusal("you kkk")!.Value;
		Assert.Equal("{\"category\":\"extreme\"}", Json(refusal.Params));
	}

	[Fact]
	public void RefusalCarriesTheStaffMessageOfTheChatKind()
	{
		TextRuleSet set = SetWithChat(
			new TextKindDecisions { Cells = TextDecisionTable.Cells((TextWordClasses.BlockWords, TextOutcomes.Block)), Message = "Please keep the chat friendly." },
			new TextRuleTerm { Term = "heck", Severity = TextSeverities.Block, Category = TextCategories.Insult, Match = TextMatchModes.Word });
		Failure refusal = TextChecks.Refusal(TextChecks.ChatBlocked, set.Check(TextKinds.Chat, "oh heck no"));
		Assert.Equal("{\"category\":\"custom\",\"message\":\"Please keep the chat friendly.\"}", Json(refusal.Params));
	}

	[Fact]
	public void ChatRefusalCategoryIsCustomWhenOnlyNameWordsMatched()
	{
		TextRuleSet set = SetWithChat(
			new TextKindDecisions { Cells = TextWordClasses.All.ToDictionary(c => c, _ => TextOutcomes.Block) },
			new TextRuleTerm { Term = "heck", Severity = TextSeverities.Block, Category = TextCategories.Reserved, Match = TextMatchModes.Word });
		TextCheck check = set.Check(TextKinds.Chat, "oh heck no");
		Assert.Equal(TextOutcomes.Block, check.Outcome);
		Assert.Equal("{\"category\":\"custom\"}", Json(TextChecks.Refusal(TextChecks.ChatBlocked, check).Params));
	}

	[Theory]
	[InlineData("fuck", "profanity")]
	[InlineData("admin", "impersonation")]
	public void DisplayNameRefusalCarriesTheCategory(string name, string category)
	{
		Failure refusal = TextRuleService.Defaults.NameRefusal(name)!.Value;
		Assert.Equal(ErrorCodes.NameReserved, refusal.Code);
		Assert.Equal("{\"category\":\"" + category + "\"}", Json(refusal.Params));
	}

	[Fact]
	public void LobbyNameRefusalCarriesTheCategoryAndNeverTheWord()
	{
		Failure refusal = TextRuleService.Defaults.LobbyNameRefusal("fuck lobby")!.Value;
		Assert.Equal("{\"category\":\"profanity\"}", Json(refusal.Params));
	}

	[Fact]
	public void RuleMessageRoundTripsAndStaysOutOfTheDefaults()
	{
		Assert.All(TextDecisionTable.Defaults.Kinds.Values, k => Assert.Null(k.Message));
		TextDecisionTable table = TextRuleTestSets.WithChat(new TextKindDecisions { Cells = TextDecisionTable.Cells((TextWordClasses.BlockWords, TextOutcomes.Block)), Message = "Be kind." });
		Assert.Equal("Be kind.", TextDecisionTable.Parse(TextDecisionTable.Serialize(table)).Table!.Kinds[TextKinds.Chat].Message);
	}

	[Theory]
	[InlineData(201)]
	[InlineData(0)]
	public void RuleMessageLengthIsBounded(int length)
	{
		Assert.NotNull(TextDecisionTable.Parse(TableWithMessage(new string('x', length))).Error);
		Assert.Null(TextDecisionTable.Parse(TableWithMessage(new string('x', 200))).Error);
	}

	[Fact]
	public void RuleMessageIsPlainText()
	{
		Assert.NotNull(TextDecisionTable.Parse(TableWithMessage("line\nbreak")).Error);
	}

	private static string TableWithMessage(string message) =>
		TextDecisionTable.Serialize(new TextDecisionTable { Kinds = new Dictionary<string, TextKindDecisions> { [TextKinds.Chat] = TextDecisionTable.Defaults.Kinds[TextKinds.Chat] with { Message = message } } });
}
