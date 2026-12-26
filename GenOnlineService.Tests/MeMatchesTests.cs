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

using GenOnlineService.Contracts;
using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests;

public class MeMatchesTests
{
	private const long Me = 5, Foe = 6;

	internal static MatchPlayer Slot(short slot, long? user, string? result, string name = "", int side = 2, EPlayerType state = EPlayerType.SLOT_PLAYER, uint? duration = 600, bool desynced = false, short team = -1) =>
		new MatchPlayer
		{
			Slot = slot, UserId = user, Side = side, Color = slot, Team = team, Result = result, ClientId = "secret-client", ExeCrc = 0xABCD, AnticheatId = 9481, SessionEventId = 77,
			Details = Database.MatchHistory.WriteDetails(new MatchPlayerDetails
			{
				display_name = name, slot_state = state, duration = duration, desynced = desynced,
				metadata = [new MemberMetadataModel { file_name = "match.rep", file_type = EMetadataFileType.FILE_TYPE_REPLAY, file_key = "replays/secret.rep" }]
			})
		};

	private static MatchHistory_Entry Entry(params MatchPlayer[] players)
	{
		MatchHistory_Entry entry = new MatchHistory_Entry(40, Foe, "secret lobby", true, MatchSeed.Origin.ToString("O"), MatchSeed.Origin.AddMinutes(10).ToString("O"), "Tournament Desert", "maps/tournament desert/tournament desert.map",
			"1v1", ELobbyType.QuickMatch, true, false, 10000, false, true, false, 310, 0xABCD, 0xDCBA) { game = ClientGames.ZeroHour };
		entry.members.AddRange(players.Select(player => (MatchdataMemberModel?)Database.MatchHistory.ToMemberModel(player)));
		return entry;
	}

	private static MyMatchResponse Of(params MatchPlayer[] players) => MyMatchResponse.Of(Entry(players), new Dictionary<long, int> { [Me] = 42 }, Me);

	[Fact]
	public void TheMatchCarriesTheSlotOfTheCaller()
	{
		MyMatchResponse match = Of(Slot(0, Foe, MatchResults.Win, "Foe", side: 3, duration: 610), Slot(1, Me, MatchResults.Loss, "Me", side: 4, duration: 590, desynced: true, team: 1));

		Assert.Equal((40L, LobbyType.QuickMatch, ClientGames.ZeroHour, "1v1"), (match.Id, match.Type, match.Game, match.RosterType));
		Assert.Equal(new MapRef { Name = "Tournament Desert", Path = "maps/tournament desert/tournament desert.map", Official = true }, match.Map);
		Assert.Equal((MatchSeed.Origin, MatchSeed.Origin.AddMinutes(10)), (match.StartedAt, match.FinishedAt));
		Assert.Equal((4, MyMatchResult.Loss, 590u, true), (match.Side, match.Result, match.DurationS, match.Desynced));
		Assert.Equal(
			[
				new MyMatchPlayer { UserId = Foe, Name = "Foe", Side = 3, Color = 0, Result = MyMatchResult.Win },
				new MyMatchPlayer { UserId = Me, Name = "Me", Tag = "0042", Side = 4, Color = 1, Team = 1, Result = MyMatchResult.Loss }
			], match.Players);

		Assert.Equal(MyMatchResult.Win, Of(Slot(0, Me, MatchResults.Win)).Result);
	}

	[Fact]
	public void AMatchWithoutAStoredResultIsNotLost()
	{
		MyMatchResponse match = Of(Slot(0, Me, null, duration: null), Slot(1, Foe, null, duration: null));

		Assert.Null(match.Result);
		Assert.Null(match.DurationS);
		Assert.All(match.Players, player => Assert.Null(player.Result));
		Assert.Equal(2, match.Players.Count);
	}

	// An observer keeps side -2 until their game reports, which stores the observer template and a loss
	[Theory]
	[InlineData(-2, null)]
	[InlineData(1, MatchResults.Loss)]
	public void AnObserverNeverLost(int side, string? stored)
	{
		MyMatchResponse match = Of(Slot(0, Foe, MatchResults.Win), Slot(1, Me, stored, side: side));

		Assert.Equal(side, match.Side);
		Assert.Null(match.Result);
		Assert.Equal([MyMatchResult.Win, null], match.Players.Select(player => player.Result));
	}

	[Fact]
	public void OpenSlotsAreLeftOutAndAnAiHasNoUser()
	{
		MyMatchResponse match = Of(
			Slot(0, Me, MatchResults.Win, "Me"),
			Slot(1, null, null, state: EPlayerType.SLOT_OPEN),
			Slot(2, null, null, state: EPlayerType.SLOT_CLOSED),
			Slot(3, null, MatchResults.Loss, "Hard AI", state: EPlayerType.SLOT_BRUTAL_AI),
			Slot(4, null, MatchResults.Loss, "Not imported"),
			// an erased account keeps its id
			Slot(5, Foe, MatchResults.Loss));

		Assert.Equal(["Me", "Hard AI", "Not imported", ""], match.Players.Select(player => player.Name));
		Assert.Equal([false, true, false, false], match.Players.Select(player => player.Ai));
		Assert.Equal([Me, null, null, Foe], match.Players.Select(player => player.UserId));
	}

	[Fact]
	public void ACallerWithTwoSlotsAnswersTheFirst()
	{
		Assert.Equal((MyMatchResult.Win, 7), Of(Slot(0, Me, MatchResults.Win, side: 7), Slot(1, Me, MatchResults.Loss, side: 8)) is var match ? (match.Result, match.Side) : default);
	}

	[Fact]
	public void TheAnswerHoldsOnlyWhatAPlayerMaySee()
	{
		string json = JsonSerializer.Serialize(Of(Slot(0, Me, MatchResults.Win, "Me", team: 0), Slot(1, Foe, MatchResults.Loss, "Foe", team: 1)), ApiResults.Json);
		JsonElement match = JsonDocument.Parse(json).RootElement;

		Assert.Equal(["id", "type", "game", "roster_type", "map", "started_at", "finished_at", "duration_s", "side", "result", "desynced", "players"], match.EnumerateObject().Select(p => p.Name));
		Assert.Equal(["user_id", "name", "tag", "side", "color", "team", "ai", "result"], match.GetProperty("players")[0].EnumerateObject().Select(p => p.Name));
		Assert.Equal(["name", "path", "official"], match.GetProperty("map").EnumerateObject().Select(p => p.Name));
		Assert.Equal(("quick_match", "win"), (match.GetProperty("type").GetString(), match.GetProperty("result").GetString()));
		foreach (string hidden in new[] { "url", "files", "client_id", "exe_crc", "ini_crc", "anticheat", "session", "modules", "owner_id", "secret" })
		{
			Assert.DoesNotContain(hidden, json);
		}
	}
}
