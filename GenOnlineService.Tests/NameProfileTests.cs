using System.Globalization;
using System.Text;
using GenOnlineService.Names;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

// The character profile of names and clan tags, pinned by NameProfileVectors.txt
public class NameProfileTests
{
	public static IEnumerable<object[]> Vectors()
	{
		string path = Path.Combine(AppContext.BaseDirectory, "NameProfileVectors.txt");
		foreach (string line in File.ReadAllLines(path).Where(l => l.Length > 0 && l[0] != '#'))
		{
			string[] columns = line.Split('\t');
			string text = String.Concat(columns[0].Split(' ').Select(cp => Char.ConvertFromUtf32(Int32.Parse(cp, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
			yield return [text, columns[1], columns[2] == "ok", columns[3]];
		}
	}

	[Theory]
	[MemberData(nameof(Vectors))]
	public void TheVectorsAreAcceptedOrRefusedAsListed(string text, string kind, bool accepted, string label)
	{
		if (kind == "name")
		{
			Failure? failure = ProfileActions.CheckNameRules(text);
			Assert.True(accepted == (failure == null), $"{label}: {failure?.Code}");
			if (!accepted)
			{
				Assert.Equal(ErrorCodes.NameInvalidCharacters, failure!.Value.Code);
			}
		}
		else
		{
			Assert.True(accepted == GroupRules.IsTagFormat(text), label);
			Assert.True(accepted || GroupRules.CheckTag(text, new HashSet<string>(), true, _ => null)?.Code == ErrorCodes.ClanTagInvalid, label);
		}
	}

	[Fact]
	public void ClanTagsWithAtSignsUseTheExistingCaseInsensitiveKey()
	{
		Assert.True(GroupRules.IsTagFormat("A@b"));
		Assert.Equal(GroupRules.TagKeyOf("A@b"), GroupRules.TagKeyOf("a@B"));
	}

	[Fact]
	public void TheEmbeddedUnicodeDataIsTheSixteenZeroFilesAndLoads()
	{
		Assert.True(NameProfile.IsAllowedLetterOrDigit('A'));
		Assert.True(NameProfile.IsAllowedLetterOrDigit('é'));
		Assert.False(NameProfile.IsAllowedLetterOrDigit('́'));
		Assert.False(NameProfile.IsAllowedLetterOrDigit('​'));
		Assert.False(NameProfile.IsAllowedLetterOrDigit(':'));
		Assert.Equal("Latin", NameProfile.ScriptOf('a'));
		Assert.Equal("Cyrillic", NameProfile.ScriptOf('а'));
		Assert.Equal("Greek", NameProfile.ScriptOf('α'));
		Assert.Equal("Common", NameProfile.ScriptOf('1'));
		Assert.Equal("Han", NameProfile.ScriptOf('山'));
	}

	[Fact]
	public void TheLengthRulesOfNamesAndTagsStayAsTheyWere()
	{
		Assert.Equal(ErrorCodes.NameLength, ProfileActions.CheckNameRules("Bo")?.Code);
		Assert.Equal(ErrorCodes.NameLength, ProfileActions.CheckNameRules(new string('a', 17))?.Code);
		Assert.Null(ProfileActions.CheckNameRules(new string('a', 16)));
		Assert.False(GroupRules.IsTagFormat("A"));
		Assert.False(GroupRules.IsTagFormat("ABCDEF"));
		Assert.True(GroupRules.IsTagFormat("AB"));
	}

	[Fact]
	public void ANameWithEdgeSpacesKeepsItsOwnRefusalAndAPlainSpaceNameIsFine()
	{
		Assert.Equal(ErrorCodes.NameWhitespace, ProfileActions.CheckNameRules(" Bob")?.Code);
		Assert.Equal(ErrorCodes.NameWhitespace, ProfileActions.CheckNameRules("Bob ")?.Code);
		Assert.Null(ProfileActions.CheckNameRules("Big Bob"));
		Assert.Equal(ErrorCodes.NameInvalidCharacters, ProfileActions.CheckNameRules("Bob#1")?.Code);
	}

	[Fact]
	public void ADecomposedNameIsRefusedWhileItsComposedFormPasses()
	{
		string decomposed = "Jos" + "é";
		Assert.False(decomposed.IsNormalized(NormalizationForm.FormC));
		Assert.NotNull(ProfileActions.CheckNameRules(decomposed));
		Assert.Null(ProfileActions.CheckNameRules(decomposed.Normalize(NormalizationForm.FormC)));
	}
}
