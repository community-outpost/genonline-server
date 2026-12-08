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

namespace GenOnlineService.Tests;

public class PortalOffencesTests
{
	[Fact]
	public void TheSuggestionLineCountsTheOffenceAboutToBeGiven()
	{
		var suggestion = new PortalOffenceSuggestion { Count = 2, LookbackDays = 180, Suggested = new PortalOffenceStep { Type = "mute", DurationS = 7 * 86400 } };

		Assert.Equal("3rd chat abuse in 180 days, suggested mute 7 days", PortalOffences.SuggestionLine("Chat abuse", suggestion));
	}

	[Theory]
	[InlineData(1, "1st")]
	[InlineData(2, "2nd")]
	[InlineData(11, "11th")]
	[InlineData(12, "12th")]
	[InlineData(13, "13th")]
	[InlineData(21, "21st")]
	public void OrdinalsFollowEnglish(int n, string expected)
	{
		Assert.Equal(expected, PortalOffences.Ordinal(n));
	}

	[Fact]
	public void AStepReadsAsItsOutcome()
	{
		Assert.Equal("ban permanently", PortalOffences.StepText(new PortalOffenceStep { Type = "ban", Permanent = true }));
		Assert.Equal("mute 1 hour", PortalOffences.StepText(new PortalOffenceStep { Type = "mute", DurationS = 3600 }));
		Assert.Equal("kick", PortalOffences.StepText(new PortalOffenceStep { Type = "kick" }));
		Assert.Equal("warn", PortalOffences.StepText(new PortalOffenceStep { Type = "warn" }));
		Assert.Equal("", PortalOffences.DurationField(new PortalOffenceStep { Type = "warn" }));
		Assert.Equal("", PortalOffences.DurationField(new PortalOffenceStep { Type = "ban", Permanent = true }));
		Assert.Equal("604800", PortalOffences.DurationField(new PortalOffenceStep { Type = "ban", DurationS = 604800 }));
	}
}
