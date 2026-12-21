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

using GenOnlineService.Rest;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class StaffMatchTypeTests
{
	private static StaffMatchSummary Summary(ELobbyType? type) =>
		StaffMatchActions.SummaryOf(new Database.StaffMatchRow(1, "m", type, "Map", null, false, DateTime.UtcNow, null, [], []));

	// the match page shows a match without a stored type as a custom lobby, so the list does too
	[Theory]
	[InlineData(null, LobbyType.Custom)]
	[InlineData(ELobbyType.CustomGame, LobbyType.Custom)]
	[InlineData(ELobbyType.QuickMatch, LobbyType.QuickMatch)]
	public void TheListShowsTheTypeTheMatchPageShows(ELobbyType? stored, LobbyType shown)
	{
		Assert.Equal(shown, Summary(stored).Type);
	}
}
