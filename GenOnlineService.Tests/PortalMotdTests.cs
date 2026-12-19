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

using GenOnlineService.Portal.Client;
using Xunit;

namespace GenOnlineService.Tests
{
	public class PortalMotdTests
	{
		private static PortalMotdRow Row(string text, PortalMotdTheme theme = PortalMotdTheme.ZeroHour) => PortalMotd.Parse(text, 0, theme)[0];

		private static string Flat(PortalMotdRow row) => String.Concat(row.Runs.Select(r => r.Text));

		[Fact]
		public void PlainLineIsOneRunInTheRowColour()
		{
			PortalMotdRow row = Row("  Hello world \r");
			Assert.False(row.Heading);
			Assert.Equal("#FFFFFF", row.Color);
			PortalMotdRun run = Assert.Single(row.Runs);
			Assert.Equal(new PortalMotdRun("Hello world", null, false), run);
		}

		[Fact]
		public void EmptyLineIsABlankRow()
		{
			IReadOnlyList<PortalMotdRow> rows = PortalMotd.Parse("a\n\nb", 0);
			Assert.Equal(3, rows.Count);
			Assert.Empty(rows[1].Runs);
		}

		[Fact]
		public void EmptyMessageHasNoRows()
		{
			Assert.Empty(PortalMotd.Parse("", 0));
			Assert.Empty(PortalMotd.Parse(null, 0));
		}

		[Fact]
		public void HeadingIsBoldInTheNoticeColour()
		{
			PortalMotdRow row = Row("# News");
			Assert.True(row.Heading);
			Assert.Equal("#FFC20F", row.Color);
			Assert.Equal(new PortalMotdRun("News", null, true), Assert.Single(row.Runs));
		}

		[Fact]
		public void EndBoldInsideAHeadingKeepsItBold()
		{
			PortalMotdRow row = Row("# a[b]b[/b]c");
			Assert.All(row.Runs, r => Assert.True(r.Bold));
			Assert.Equal("abc", Flat(row));
		}

		[Fact]
		public void EscapedHashShowsLiteralHash()
		{
			PortalMotdRow row = Row("\\# not a heading");
			Assert.False(row.Heading);
			Assert.Equal("# not a heading", Flat(row));
		}

		[Fact]
		public void HashWithoutSpaceIsPlainText()
		{
			PortalMotdRow row = Row("#tag");
			Assert.False(row.Heading);
			Assert.Equal("#tag", Flat(row));
		}

		[Fact]
		public void RetailPrefixSetsTheRowColour()
		{
			PortalMotdRow row = Row("\\ff112233Hello");
			Assert.Equal("rgb(17 34 51 / 1)", row.Color);
			Assert.Equal("Hello", Flat(row));
			Assert.Empty(row.Problems);
		}

		[Fact]
		public void DoubleBackslashShowsOne()
		{
			PortalMotdRow row = Row("\\\\ff112233Hello");
			Assert.Equal("#FFFFFF", row.Color);
			Assert.Equal("\\ff112233Hello", Flat(row));
		}

		[Fact]
		public void InvalidRetailCodeIsReportedAndShownAsWritten()
		{
			PortalMotdRow row = Row("\\zzzzzzzzHello");
			Assert.Contains(PortalMotdProblem.InvalidCode, row.Problems);
			Assert.Equal("\\zzzzzzzzHello", Flat(row));
		}

		[Fact]
		public void ShortRetailCodeShowsAsWritten()
		{
			PortalMotdRow row = Row("\\ff112233");
			Assert.Contains(PortalMotdProblem.CodeWithoutText, row.Problems);
			Assert.Equal("\\ff112233", Flat(row));
		}

		[Fact]
		public void RoleColourWrapsTheText()
		{
			PortalMotdRow row = Row("a[c=error]b[/c]c");
			Assert.Equal(
				[new PortalMotdRun("a", null, false), new PortalMotdRun("b", "#FF5E5E", false), new PortalMotdRun("c", null, false)],
				row.Runs);
		}

		[Fact]
		public void RoleNamesIgnoreCase()
		{
			Assert.Equal("#00A2E8", Row("[C=ADMIN]x[/c]").Runs[0].Color);
		}

		[Fact]
		public void HexColourWrapsTheText()
		{
			Assert.Equal("#12AB34", Row("[c=#12ab34]x[/c]").Runs[0].Color);
		}

		[Fact]
		public void ColoursNestAndPop()
		{
			PortalMotdRow row = Row("[c=error]a[c=success]b[/c]c[/c]d");
			Assert.Equal(["#FF5E5E", "#5FD38A", "#FF5E5E", null], row.Runs.Select(r => r.Color));
			Assert.Equal("abcd", Flat(row));
		}

		[Fact]
		public void NestingStopsAtEightLevels()
		{
			string text = String.Concat(Enumerable.Repeat("[c=error]", 9)) + "x";
			PortalMotdRow row = Row(text);
			Assert.Equal("[c=error]x", Flat(row));
		}

		[Fact]
		public void LinkUsesTheLinkColour()
		{
			PortalMotdRow row = Row("[link]go[/link]");
			Assert.Equal(new PortalMotdRun("go", "#7D86FF", false), Assert.Single(row.Runs));
		}

		[Fact]
		public void BoldWrapsTheText()
		{
			PortalMotdRow row = Row("a[b]b[/b]c");
			Assert.Equal([false, true, false], row.Runs.Select(r => r.Bold));
		}

		[Fact]
		public void BoldInsideBoldShowsAsWritten()
		{
			PortalMotdRow row = Row("[b]a [b]b[/b]");
			Assert.Equal("a [b]b", Flat(row));
			Assert.All(row.Runs, r => Assert.True(r.Bold));
		}

		[Fact]
		public void EmptyLinesAreBlankRows()
		{
			Assert.Equal(3, PortalMotd.Parse("a\n\nb", 0).Count);
		}

		[Fact]
		public void UnknownAndMalformedTagsShowAsWritten()
		{
			Assert.Equal("[c=nope]x[/c]", Flat(Row("[c=nope]x[/c]")));
			Assert.Equal("[img=a.png]", Flat(Row("[img=a.png]")));
			Assert.Equal("[c=#12]x", Flat(Row("[c=#12]x")));
			Assert.Equal("a [b", Flat(Row("a [b")));
			Assert.Equal("x[/link]", Flat(Row("x[/link]")));
			Assert.Contains(PortalMotdProblem.UnknownTag, Row("[c=nope]x").Problems);
		}

		[Fact]
		public void DoubleBracketShowsOne()
		{
			PortalMotdRow row = Row("[[b]");
			Assert.Equal("[b]", Flat(row));
			Assert.Empty(row.Problems);
		}

		[Fact]
		public void TagsDoNotSpanLines()
		{
			IReadOnlyList<PortalMotdRow> rows = PortalMotd.Parse("[c=error][b]a\nb", 0);
			Assert.Null(rows[1].Runs[0].Color);
			Assert.False(rows[1].Runs[0].Bold);
			Assert.Contains(PortalMotdProblem.UnclosedTag, rows[0].Problems);
		}

		[Fact]
		public void PrivateUseCharactersAreRemoved()
		{
			Assert.Equal("ab", Flat(Row("ab")));
			Assert.Equal("ab", Flat(Row("ab")));
		}

		[Fact]
		public void GeneralsThemeUsesItsRoleColours()
		{
			PortalMotdRow row = Row("# a[c=dim]b[/c][link]c[/link]", PortalMotdTheme.Generals);
			Assert.Equal("#FFBF00", row.Color);
			Assert.Equal("#A08A6E", row.Runs[1].Color);
			Assert.Equal("#E8AB30", row.Runs[2].Color);
		}

		[Fact]
		public void PlayersOnlineFillsTheTemplate()
		{
			Assert.Equal("1234 online", Flat(PortalMotd.Parse("{0} online", 1234)[0]));
			Assert.Equal("{x", PortalMotd.Fill("{x", 5));
		}

		private static readonly string[] s_ids = "abcdef".Select(c => new string(c, 32)).ToArray();

		[Fact]
		public void AnExactImageLineIsAnImageRowWithNoText()
		{
			PortalMotdRow row = Row($"  [img={s_ids[0]}] \r");
			Assert.Equal(s_ids[0], row.ImageId);
			Assert.Empty(row.Runs);
			Assert.Empty(row.Problems);
			Assert.False(row.Heading);
		}

		[Theory]
		[InlineData("Hello [img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]")]
		[InlineData("# [img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]")]
		[InlineData("[img=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA]")]
		[InlineData("[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]")]
		[InlineData("[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]")]
		[InlineData("[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaz]")]
		[InlineData("[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa] more")]
		public void AnyOtherUseOfTheTagIsNoImageRow(string line)
		{
			PortalMotdRow row = Row(line);
			Assert.Null(row.ImageId);
			Assert.Contains("[img=", Flat(row));
		}

		[Theory]
		[InlineData("", PortalMotdAlign.Center)]
		[InlineData(" center", PortalMotdAlign.Center)]
		[InlineData(" left", PortalMotdAlign.Left)]
		[InlineData(" right", PortalMotdAlign.Right)]
		public void AnImageLineCanNameItsPlace(string option, PortalMotdAlign align)
		{
			PortalMotdRow row = Row($" [img={s_ids[0]}{option}] ");
			Assert.Equal(s_ids[0], row.ImageId);
			Assert.Equal(align, row.Align);
		}

		[Theory]
		[InlineData("  left")]
		[InlineData(" Left")]
		[InlineData(" top")]
		[InlineData("left")]
		public void AnyOtherPlaceIsNoImageRow(string option)
		{
			Assert.Null(Row($"[img={s_ids[0]}{option}]").ImageId);
		}

		[Theory]
		[InlineData("https://generals.online", true)]
		[InlineData("HTTPS://generals.online/news?id=4#top", true)]
		[InlineData("https://generals.online/a@b", true)]
		[InlineData("http://generals.online", false)]
		[InlineData("https://", false)]
		[InlineData("https:///path", false)]
		[InlineData("https://user@evil.example", false)]
		[InlineData("https://a b", false)]
		[InlineData("https://a\"b", false)]
		[InlineData("https://a|calc", false)]
		[InlineData("file:///C:/Windows", false)]
		[InlineData("javascript:alert(1)", false)]
		[InlineData("https://caf\u00e9.example", false)]
		public void OnlySafeWebAddressesAreLinks(string url, bool expected)
		{
			Assert.Equal(expected, PortalMotd.IsLinkUrl(url));
			Assert.False(PortalMotd.IsLinkUrl("https://a.example/" + new string('x', 500)));
		}

		[Fact]
		public void ALinkWithAnAddressOpensItAndShowsItsText()
		{
			PortalMotdRow row = Row("Read [link=https://generals.online/news]the news[/link]");
			Assert.Equal("Read the news", Flat(row));
			Assert.Equal("https://generals.online/news", row.LinkUrl);
			Assert.Equal("#7D86FF", row.Runs[1].Color);
			Assert.Empty(row.Problems);
		}

		[Fact]
		public void ALinkThatShowsAnAddressOpensIt()
		{
			Assert.Equal("https://generals.online", Row("[link][b]https://generals.online[/b][/link]").LinkUrl);
			Assert.Null(Row("See [link]playgenerals.online[/link]").LinkUrl);
		}

		[Fact]
		public void OnlyTheFirstLinkOfALineOpensAndASecondWarns()
		{
			PortalMotdRow row = Row("[link=https://a.example]a[/link] [link]https://b.example[/link]");
			Assert.Equal("https://a.example", row.LinkUrl);
			Assert.Equal([PortalMotdProblem.ExtraLink], row.Problems);
		}

		[Fact]
		public void ALinkWithAnUnsafeAddressShowsAsWritten()
		{
			PortalMotdRow row = Row("[link=file:///C:/x]a[/link]");
			Assert.Equal("[link=file:///C:/x]a[/link]", Flat(row));
			Assert.Null(row.LinkUrl);
			Assert.Contains(PortalMotdProblem.UnknownTag, row.Problems);
		}

		[Fact]
		public void TextSitsAtTheLeftUnlessTheLineNamesASide()
		{
			Assert.Equal(PortalMotdAlign.Left, Row("Plain").Align);
			PortalMotdRow centre = Row("[center] Welcome [link=https://a.example]in[/link] [/center]");
			Assert.Equal(PortalMotdAlign.Center, centre.Align);
			Assert.Equal("Welcome in", Flat(centre));
			Assert.Equal("https://a.example", centre.LinkUrl);
			Assert.Empty(centre.Problems);
			Assert.Equal(PortalMotdAlign.Right, Row("[RIGHT]x").Align);
			Assert.Equal("x", Flat(Row("[left]x[/left]")));
		}

		[Fact]
		public void AnAlignedHeadingAndColourCodeStillWork()
		{
			PortalMotdRow heading = Row("[center]# Rules");
			Assert.True(heading.Heading);
			Assert.Equal("Rules", Flat(heading));
			Assert.Equal(PortalMotdAlign.Center, heading.Align);
			PortalMotdRow coloured = Row("[right]\\ffff8800Notes");
			Assert.Equal(PortalMotdAlign.Right, coloured.Align);
			Assert.StartsWith("rgb(255 136 0", coloured.Color);
		}

		[Theory]
		[InlineData("a [center]b[/center]", "a [center]b[/center]")]
		[InlineData("[/center]a", "[/center]a")]
		[InlineData("[center]a[/right]", "a[/right]")]
		public void SideTagsElsewhereShowAsWrittenAndWarn(string line, string shown)
		{
			PortalMotdRow row = Row(line);
			Assert.Equal(shown, Flat(row));
			Assert.Contains(PortalMotdProblem.UnknownTag, row.Problems);
		}

		[Fact]
		public void AlignSetsTheSideOfEveryLineOfTheSelection()
		{
			string id = s_ids[0];
			string text = $"one\r\n[right]two[/right]\n\n[img={id}]\nfour";
			(string centred, int start, int end) = PortalMotd.Align(text, 1, text.Length - 2, PortalMotdAlign.Center);
			Assert.Equal($"[center]one\r\n[center]two\n\n[img={id}]\n[center]four", centred);
			Assert.Equal((0, centred.Length), (start, end));
			Assert.Equal($"one\r\ntwo\n\n[img={id} left]\nfour", PortalMotd.Align(centred, 0, centred.Length, PortalMotdAlign.Left).Text);
			Assert.Equal("a\n[right]b", PortalMotd.Align("a\nb", 2, 2, PortalMotdAlign.Right).Text);
			Assert.Equal("[right]a\nb", PortalMotd.Align("a\nb", 0, 2, PortalMotdAlign.Right).Text);
		}

		[Fact]
		public void LinkWrapsTheSelectionOrInsertsTheAddress()
		{
			Assert.Equal(("go [link]https://a.example[/link]", 9, 26), PortalMotd.Link("go ", 3, 3, "https://a.example"));
			Assert.Equal("[link=https://a.example]news[/link]", PortalMotd.Link("news", 0, 4, "https://a.example").Text);
			Assert.Equal("https://a.example", Row(PortalMotd.Link("", 0, 0, "https://a.example").Text).LinkUrl);
		}

		[Fact]
		public void WrapKeepsTheSideTagOutside()
		{
			Assert.Equal("[center]# [b]Rules[/b][/center]", PortalMotd.Wrap("[center]# Rules[/center]", 0, 24, "[b]", "[/b]").Text);
			Assert.Equal("[right][b]x[/b]", PortalMotd.Wrap("[right]x", 0, 8, "[b]", "[/b]").Text);
		}

		[Theory]
		[InlineData(PortalMotdAlign.Center, "[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]")]
		[InlineData(PortalMotdAlign.Left, "[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa left]")]
		[InlineData(PortalMotdAlign.Right, "[img=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa right]")]
		public void ImageLineNamesOnlyASide(PortalMotdAlign align, string line)
		{
			Assert.Equal(line, PortalMotd.ImageLine(s_ids[0], align));
			Assert.Equal(align, Row(line).Align);
		}

		[Fact]
		public void OnlyTheFirstFourImageLinesAreImagesAndTheRestWarn()
		{
			string motd = String.Join("\n", s_ids.Select(id => $"[img={id}]"));
			IReadOnlyList<PortalMotdRow> rows = PortalMotd.Parse(motd, 0);
			Assert.Equal(6, rows.Count);
			Assert.Equal(s_ids.Take(4), rows.Take(4).Select(r => r.ImageId));
			Assert.All(rows.Take(4), r => Assert.Empty(r.Problems));
			for (int i = 4; i < 6; i++)
			{
				Assert.Null(rows[i].ImageId);
				Assert.Equal($"[img={s_ids[i]}]", Flat(rows[i]));
				Assert.Equal([PortalMotdProblem.ExtraImage], rows[i].Problems);
			}
		}

		[Fact]
		public void WrapKeepsTheSelectionInsideTheNewTags()
		{
			Assert.Equal(("say [b]hi[/b] now", 7, 9), PortalMotd.Wrap("say hi now", 4, 6, "[b]", "[/b]"));
			Assert.Equal(("[b][/b]", 3, 3), PortalMotd.Wrap("", 0, 0, "[b]", "[/b]"));
		}

		[Fact]
		public void WrapTakesOffThePairItAlreadyHas()
		{
			Assert.Equal(("say hi now", 4, 6), PortalMotd.Wrap("say [b]hi[/b] now", 7, 9, "[b]", "[/b]"));
			Assert.Equal(("say hi now", 4, 6), PortalMotd.Wrap("say [b]hi[/b] now", 4, 13, "[b]", "[/b]"));
		}

		[Fact]
		public void AnotherColourLandsInsideAndWins()
		{
			(string text, int start, int end) = PortalMotd.Wrap("x", 0, 1, "[c=error]", "[/c]");
			(text, _, _) = PortalMotd.Wrap(text, start, end, "[c=success]", "[/c]");
			Assert.Equal("[c=error][c=success]x[/c][/c]", text);
			Assert.Equal("#5FD38A", Row(text).Runs[0].Color);
		}

		[Fact]
		public void WrapClosesTheTagOnEveryLineAndSkipsHeadingsBlankAndImageLines()
		{
			string text = $"# News\nfirst\n\n[img={s_ids[0]}]\nlast";
			(string wrapped, int start, int end) = PortalMotd.Wrap(text, 0, text.Length, "[b]", "[/b]");

			Assert.Equal($"# [b]News[/b]\n[b]first[/b]\n\n[img={s_ids[0]}]\n[b]last[/b]", wrapped);
			Assert.Equal((0, wrapped.Length), (start, end));
			Assert.All(PortalMotd.Parse(wrapped, 0), r => Assert.Empty(r.Problems));
		}

		[Fact]
		public void ImageRowsLeaveTheTextAroundThemAlone()
		{
			IReadOnlyList<PortalMotdRow> rows = PortalMotd.Parse($"Hello\n[img={s_ids[1]}]\n[c=error]x[/c]", 0);
			Assert.Equal("Hello", Flat(rows[0]));
			Assert.Equal(s_ids[1], rows[1].ImageId);
			Assert.Equal("x", Flat(rows[2]));
			Assert.Equal("#FF5E5E", rows[2].Runs[0].Color);
		}
	}
}
