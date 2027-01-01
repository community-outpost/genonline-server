using System.Text.Json;
using GenOnlineService.TextRules;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class ChatBlockScopeTests
{
	private static string Json(object parameters) => JsonSerializer.Serialize(parameters, RealtimeJson.Create());

	private static TextRuleTerm Term(string term, string category, string severity = TextSeverities.Block, string source = TextRuleSources.Seed, string? level = null) =>
		new() { Term = term, Category = category, Severity = severity, Source = source, Level = level ?? TextLevels.OfCategory(category), Match = TextMatchModes.Word };

	private static TextRuleSet Set(TextRuleTerm term, TextKindDecisions? chat = null) =>
		TextRuleTestSets.Set([TextChecks.Info(term)], table: chat == null ? null : TextRuleTestSets.WithChat(chat));

	private static Failure? Refusal(TextRuleSet set, string text)
	{
		TextCheck check = set.Check(TextKinds.Chat, text);
		return check.Outcome == TextOutcomes.Block ? TextChecks.Refusal(TextChecks.ChatBlocked, check) : null;
	}

	// The name checks read the severity and the category as before, whatever the level

	[Theory]
	[InlineData("porn", "sexual")]
	[InlineData("fuck", "profanity")]
	[InlineData("kkk", "slur")]
	public void DisplayNameRefusalsKeepTheirCategory(string name, string category)
	{
		Failure refusal = TextRuleService.Defaults.NameRefusal(name)!.Value;
		Assert.Equal(ErrorCodes.NameReserved, refusal.Code);
		Assert.Equal("{\"category\":\"" + category + "\"}", Json(refusal.Params));
	}

	[Theory]
	[InlineData("porn lobby", "sexual")]
	[InlineData("fuck lobby", "profanity")]
	[InlineData("kkk lobby", "slur")]
	public void LobbyNameRefusalsKeepTheirCategory(string name, string category)
	{
		Failure refusal = TextRuleService.Defaults.LobbyNameRefusal(name)!.Value;
		Assert.Equal(ErrorCodes.NameReserved, refusal.Code);
		Assert.Equal("{\"category\":\"" + category + "\"}", Json(refusal.Params));
	}

	[Fact]
	public void FlagWordsStillRefuseDisplayNamesAndNotLobbyNames()
	{
		Assert.NotNull(TextRuleService.Defaults.NameRefusal("shitlord"));
		Assert.Null(TextRuleService.Defaults.LobbyNameRefusal("shit lobby"));
	}

	// Chat

	[Theory]
	[InlineData("porn")]
	[InlineData("fuck you")]
	[InlineData("cunt")]
	public void SexualAndProfanityBlockWordsNoLongerRefuseChat(string text)
	{
		Assert.Null(TextRuleService.Defaults.ChatRefusal(text));
	}

	[Fact]
	public void AnExtremeBlockWordRefusesChatWithTheExtremeCategory()
	{
		Failure refusal = TextRuleService.Defaults.ChatRefusal("join the kkk")!.Value;
		Assert.Equal(TextChecks.ChatBlocked, refusal.Code);
		Assert.Equal("{\"category\":\"extreme\"}", Json(refusal.Params));
	}

	[Fact]
	public void AnExtremeFlagWordRefusesChatToo()
	{
		Failure refusal = TextRuleService.Defaults.ChatRefusal("nazi") ?? throw new Xunit.Sdk.XunitException("nazi was not refused");
		Assert.Equal(TextChecks.ChatBlocked, refusal.Code);
		Assert.Equal("{\"category\":\"extreme\"}", Json(refusal.Params));
		Assert.Null(TextRuleService.Defaults.ChatRefusal("the nazis lost"));
	}

	[Fact]
	public void AnExtremeFlagWordStaysInTheFilterList()
	{
		Assert.Contains(ChatFilterList.Of(TextRuleService.Defaults).Terms, t => t.Text == "nazi" && t.Level == TextLevels.Extreme);
	}

	[Fact]
	public void TheRussianSlurMatchesOnlyTheWholeWord()
	{
		Assert.NotNull(TextRuleService.Defaults.ChatRefusal("хохол"));
		Assert.Null(TextRuleService.Defaults.ChatRefusal("хохолок"));
	}

	[Fact]
	public void AStaffBlockWordRefusesChatWithTheCustomCategory()
	{
		TextRuleSet set = Set(Term("heck", TextCategories.Insult, source: TextRuleSources.Staff));
		Assert.Equal("{\"category\":\"custom\"}", Json(Refusal(set, "oh heck no")!.Value.Params));
	}

	[Fact]
	public void AStaffFlagWordDoesNotRefuseChat()
	{
		Assert.Null(Refusal(Set(Term("heck", TextCategories.Insult, TextSeverities.Flag, TextRuleSources.Staff)), "oh heck no"));
	}

	[Fact]
	public void AStaffBlockWordAtTheExtremeLevelCountsAsExtreme()
	{
		TextRuleSet set = Set(Term("heck", TextCategories.Insult, source: TextRuleSources.Staff, level: TextLevels.Extreme));
		Assert.Equal("{\"category\":\"extreme\"}", Json(Refusal(set, "oh heck no")!.Value.Params));
	}

	[Fact]
	public void ASeedBlockWordBelowExtremeDoesNotRefuseChat()
	{
		Assert.Null(Refusal(Set(Term("heck", TextCategories.Insult)), "oh heck no"));
	}

	[Fact]
	public void AStaffChatCellBlocksWithTheCustomCategory()
	{
		var chat = new TextKindDecisions { Cells = TextDecisionTable.Cells((TextCategories.Profanity, TextOutcomes.Block)), Message = "Mind your language." };
		TextRuleSet set = Set(Term("heck", TextCategories.Profanity, TextSeverities.Flag), chat);
		Assert.Equal("{\"category\":\"custom\",\"message\":\"Mind your language.\"}", Json(Refusal(set, "oh heck no")!.Value.Params));
	}
}
