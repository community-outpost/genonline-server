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

using GenOnlineService.Api;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	public sealed record FactionStat
	{
		public int Side { get; init; }
		public int Matches { get; init; }
		public int Wins { get; init; }
	}

	public sealed record QuickmatchPlaylistQueue
	{
		public int PlaylistId { get; init; }
		public int Players { get; init; }
	}

	public sealed record QuickmatchQueue
	{
		public int Players { get; init; }
		// every playlist of the catalog, an empty queue included
		public IReadOnlyList<QuickmatchPlaylistQueue> Playlists { get; init; } = [];
	}

	[ApiFixture("get-stats-global.response")]
	public sealed record GlobalStatsResponse
	{
		public int Players { get; init; }
		public int Lobbies { get; init; }
		public IReadOnlyList<FactionStat> Factions { get; init; } = [];
		// of the game of the army counts
		public int PlayersInMatch { get; init; }
		public int MatchesToday { get; init; }
		public QuickmatchQueue QuickmatchQueue { get; init; } = new QuickmatchQueue();
	}

	public static class GlobalStats
	{
		public static IReadOnlyList<FactionStat> FactionsOf(FactionStatsStructure stats)
		{
			return Enumerable.Range(0, FactionStatsStructure.numSides)
				.Select(index => new FactionStat { Side = FactionStatsRepository.FirstSide + index, Matches = stats.matches[index], Wins = stats.wins[index] })
				.ToList();
		}

		// Humans seated in a lobby whose match is running; a lobby from before games were told apart is Zero Hour
		public static int PlayersInMatch(IEnumerable<Lobby> lobbies, string game)
		{
			return lobbies.Where(lobby => lobby.State == ELobbyState.INGAME && ClientGames.RatedOf(lobby.Game) == game)
				.Sum(lobby => lobby.Members.Count(member => member.IsHuman()));
		}

		public static QuickmatchQueue QueueOf(IEnumerable<UserSession> queued, IEnumerable<UInt16> playlistIDs, string game)
		{
			Dictionary<UInt16, int> byPlaylist = queued.Where(session => ClientGames.RatedOf(session.MatchmakingBuild.Game) == game)
				.GroupBy(session => session.MatchmakingPlaylistID)
				.ToDictionary(group => group.Key, group => group.Count());
			return new QuickmatchQueue
			{
				Players = byPlaylist.Values.Sum(),
				Playlists = playlistIDs.Union(byPlaylist.Keys).Order()
					.Select(id => new QuickmatchPlaylistQueue { PlaylistId = id, Players = byPlaylist.GetValueOrDefault(id) })
					.ToList()
			};
		}

		public static IReadOnlyList<ActivityReading> ReadingsOf(int players, IReadOnlyCollection<Lobby> lobbies, IReadOnlyCollection<UserSession> queued)
		{
			return ClientGames.Rated
				.Select(game => new ActivityReading(game, players, lobbies.Count, PlayersInMatch(lobbies, game), QueueOf(queued, [], game).Players))
				.ToList();
		}
	}

	// The launcher shows these before sign-in, so the route is anonymous
	[ApiController]
	[AllowAnonymous]
	public sealed class GlobalStatsController : ControllerBase
	{
		private readonly LobbyManager m_lobbyManager;
		private readonly PlayerPresence m_presence;
		private readonly MatchmakingQueue m_matchmaking;
		private readonly GlobalStatsService m_stats;
		private readonly Identity.ClientRegistry m_clients;

		public GlobalStatsController(LobbyManager lobbyManager, PlayerPresence presence, MatchmakingQueue matchmaking, GlobalStatsService stats, Identity.ClientRegistry clients)
		{
			m_clients = clients;
			m_stats = stats;
			m_presence = presence;
			m_matchmaking = matchmaking;
			m_lobbyManager = lobbyManager;
		}

		// The army counts, the players in a match, the matches today and the queue are of one game; the players and
		// lobbies are shared by both
		[EndpointSummary("Reads the global player and match counts.")]
		[ApiQueryParameter("game", "string", "The game of the army counts, the caller's game or `zerohour` by default.", Enum = new[] { "zerohour", "generals" })]
		[ProducesResponseType<GlobalStatsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/stats/global")]
		public IActionResult Get()
		{
			(string? game, Failure? gameFailure) = LeaderboardArgs.ReadCallerGame(this, m_clients);
			if (gameFailure != null)
			{
				return RestResults.Fail(gameFailure.Value);
			}

			return RestResults.Ok(new GlobalStatsResponse
			{
				Players = m_presence.SessionCount,
				Lobbies = m_lobbyManager.GetNumLobbies(),
				Factions = GlobalStats.FactionsOf(m_stats.Current(game!)),
				PlayersInMatch = GlobalStats.PlayersInMatch(m_lobbyManager.GetLobbies(), game!),
				MatchesToday = m_stats.MatchesToday(game!),
				QuickmatchQueue = GlobalStats.QueueOf(m_matchmaking.QueuedSessions(), m_matchmaking.GetPlaylists().Keys, game!)
			});
		}
	}
}
