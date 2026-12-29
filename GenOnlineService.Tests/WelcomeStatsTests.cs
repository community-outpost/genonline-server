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

using Database;
using GenOnlineService.Failover;
using GenOnlineService.Rest;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class WelcomeStatsTests
{
	private static Lobby LobbyOf(ELobbyState state, string game, int humans, int ai = 0) => ProbeServices.LobbyOf(new LobbyLive
	{
		Id = 10,
		Owner = 1,
		Name = "lobby",
		State = (int)state,
		Build = new LiveBuild { Game = game },
		Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive
		{
			SlotIndex = index,
			UserId = index < humans ? index + 1 : 0,
			SlotState = (int)(index < humans ? EPlayerType.SLOT_PLAYER : index < humans + ai ? EPlayerType.SLOT_BRUTAL_AI : EPlayerType.SLOT_OPEN)
		}).ToList()
	});

	[Fact]
	public void PlayersInMatchCountsTheHumansOfRunningMatchesOfTheGame()
	{
		Lobby[] lobbies =
		[
			LobbyOf(ELobbyState.INGAME, ClientGames.ZeroHour, humans: 2, ai: 2),
			LobbyOf(ELobbyState.INGAME, ClientGames.ZeroHour, humans: 3),
			LobbyOf(ELobbyState.INGAME, ClientGames.Generals, humans: 4),
			LobbyOf(ELobbyState.GAME_SETUP, ClientGames.ZeroHour, humans: 6),
			LobbyOf(ELobbyState.COUNTDOWN, ClientGames.Generals, humans: 2),
			// a lobby from before games were told apart is Zero Hour
			LobbyOf(ELobbyState.INGAME, String.Empty, humans: 1)
		];

		Assert.Equal(6, GlobalStats.PlayersInMatch(lobbies, ClientGames.ZeroHour));
		Assert.Equal(4, GlobalStats.PlayersInMatch(lobbies, ClientGames.Generals));
		Assert.Equal(0, GlobalStats.PlayersInMatch([], ClientGames.ZeroHour));
	}

	private static UserSession Queued(long user, ushort playlist, string game) => new UserSession(user, EUserSessionType.GameClient, "client", "", "", 0, 0)
	{
		MatchmakingPlaylistID = playlist,
		MatchmakingBuild = new GameBuild(game, 0, 0, EKnownAnticheatID.NONE)
	};

	[Fact]
	public void TheQueueIsCountedPerPlaylistOfTheGame()
	{
		UserSession[] queued =
		[
			Queued(1, 1, ClientGames.ZeroHour), Queued(2, 1, ClientGames.ZeroHour), Queued(3, 3, ClientGames.ZeroHour),
			Queued(4, 1, ClientGames.Generals)
		];

		QuickmatchQueue zeroHour = GlobalStats.QueueOf(queued, [1, 2, 3], ClientGames.ZeroHour);
		Assert.Equal(3, zeroHour.Players);
		Assert.Equal([(1, 2), (2, 0), (3, 1)], zeroHour.Playlists.Select(p => (p.PlaylistId, p.Players)));

		QuickmatchQueue generals = GlobalStats.QueueOf(queued, [1, 2, 3], ClientGames.Generals);
		Assert.Equal(1, generals.Players);
		Assert.Equal([(1, 1), (2, 0), (3, 0)], generals.Playlists.Select(p => (p.PlaylistId, p.Players)));

		// a queue on a playlist the catalog dropped still shows
		Assert.Equal([(1, 2), (3, 1)], GlobalStats.QueueOf(queued, [], ClientGames.ZeroHour).Playlists.Select(p => (p.PlaylistId, p.Players)));
	}

	[Fact]
	public void TheNewCountsGoOutUnderTheirWireNames()
	{
		var response = new GlobalStatsResponse
		{
			Players = 41, Lobbies = 9, PlayersInMatch = 18, MatchesToday = 127,
			QuickmatchQueue = new QuickmatchQueue { Players = 5, Playlists = [new QuickmatchPlaylistQueue { PlaylistId = 1, Players = 5 }] }
		};

		Assert.Equal("""{"players":41,"lobbies":9,"factions":[],"players_in_match":18,"matches_today":127,"quickmatch_queue":{"players":5,"playlists":[{"playlist_id":1,"players":5}]}}""",
			JsonSerializer.Serialize(response, RealtimeJson.Create()));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task MatchesTodayCountsWhatFinishedSinceMidnightUtcPerGame(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		DateTime now = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
		DateTime midnight = now.Date;

		MatchSeed.Add(db, 1, now.AddHours(-1), game: ClientGames.ZeroHour);
		MatchSeed.Add(db, 2, midnight, game: ClientGames.ZeroHour);
		// stored before its game was recorded: Zero Hour
		MatchSeed.Add(db, 3, now.AddHours(-2));
		MatchSeed.Add(db, 4, now.AddHours(-3), game: ClientGames.Generals);
		MatchSeed.Add(db, 5, midnight.AddSeconds(-1), game: ClientGames.ZeroHour);
		MatchSeed.Add(db, 6, midnight.AddDays(-1), game: ClientGames.Generals);
		// a match with AI is a recorded match too
		MatchSeed.Add(db, 7, now.AddMinutes(-5), game: ClientGames.Generals);
		db.ChangeTracker.Entries<Match>().Single(e => e.Entity.Id == 7).Entity.HasAi = true;
		// still running
		db.Matches.Add(new Match { Id = 8, Name = "m8", MapName = "map", RosterType = "1v1", Game = ClientGames.ZeroHour, StartedAt = now.AddMinutes(-2) });
		await db.SaveChangesAsync();

		Assert.Equal(3, await ProbeServices.FactionRows.CountToday(db, now, ClientGames.ZeroHour));
		Assert.Equal(2, await ProbeServices.FactionRows.CountToday(db, now, ClientGames.Generals));

		GlobalStatsService stats = ProbeServices.GlobalStats(new ProbeFactory(probe));
		await stats.RefreshAsync(now);
		Assert.Equal((3, 2), (stats.MatchesToday(ClientGames.ZeroHour), stats.MatchesToday(ClientGames.Generals)));
	}
}
