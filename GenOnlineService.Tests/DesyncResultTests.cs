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

using Xunit;

namespace GenOnlineService.Tests;

public class DesyncResultTests
{
	private const int Observer = Constants.OBSERVER_SIDE_VALUE, Player = 2;

	private static MatchdataMemberModel Member(int team, bool desynced, int side = Player)
		=> new MatchdataMemberModel { user_id = 100, side = side, team = team, desynced = desynced };

	private static bool Confirmed(params MatchdataMemberModel[] slots)
		=> MatchOutcomes.IsConfirmedDesync(slots.Select((m, i) => (i, m)).ToDictionary(p => p.i, p => p.m));

	[Fact]
	public void ALoneReportDoesNotVoidTheMatch()
	{
		Assert.False(Confirmed(Member(0, true), Member(0, false), Member(1, false), Member(1, false)));
	}

	[Fact]
	public void ReportsFromBothSidesVoidTheMatch()
	{
		Assert.True(Confirmed(Member(0, true), Member(0, false), Member(1, true), Member(1, false)));
	}

	[Fact]
	public void OneTeamAloneCannotVoidTheMatch()
	{
		Assert.False(Confirmed(Member(0, true), Member(0, true), Member(1, false), Member(1, false)));
	}

	[Fact]
	public void ObserversDoNotCount()
	{
		Assert.False(Confirmed(Member(0, true), Member(1, false), Member(-1, true, Observer), Member(-1, true, Observer)));
	}

	[Fact]
	public void AOneVersusOneNeedsBothPlayers()
	{
		Assert.False(Confirmed(Member(-1, true), Member(-1, false)));
		Assert.True(Confirmed(Member(-1, true), Member(-1, true)));
	}

	[Fact]
	public void PlayersWithoutATeamAreEachTheirOwnSide()
	{
		Assert.True(Confirmed(Member(-1, true), Member(-1, true), Member(-1, false)));
	}
}
