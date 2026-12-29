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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	[ApiFixture("get-lobbies.response")]
	public sealed record LobbyListResponse
	{
		public IReadOnlyList<LobbySummary> Lobbies { get; init; } = [];
	}

	// A read only lobby list; clients that need changes use the hub's WatchLobbyList
	[ApiController]
	[Authorize(Policy = AuthPolicies.PlayerSessionOrLobbiesRead)]
	[TokenRateLimit]
	public sealed class LobbiesController : ControllerBase
	{
		private readonly LobbyManager m_lobbyManager;
		private readonly SessionRegistry m_sessions;

		public LobbiesController(LobbyManager lobbyManager, SessionRegistry sessions)
		{
			m_sessions = sessions;
			m_lobbyManager = lobbyManager;
		}

		// A player connected to the hub sees the list WatchLobbyList gives them. A player without a hub connection sees every public custom
		// lobby in setup or countdown, of every build, with latency_ms 0; a lobbies.read token (the website) sees those and the matches
		// running in public custom lobbies too, with state in_game.
		[EndpointSummary("Lists the open lobbies.")]
		[ProducesResponseType<LobbyListResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/lobbies")]
		public IActionResult List()
		{
			UserSession? viewer = ViewerOf(User);
			bool bWebsite = ApiTokenPrincipals.HasPermission(User, Permissions.LobbiesRead);
			List<LobbySummary> lobbies = new();
			foreach (Lobby lobby in m_lobbyManager.GetLobbies())
			{
				if (viewer != null)
				{
					if (RealtimeLobbies.IsListedFor(lobby, viewer, m_lobbyManager))
					{
						lobbies.Add(RealtimeLobbies.SummaryOf(lobby, viewer));
					}
				}
				else if (bWebsite ? RealtimeLobbies.IsListedForWebsite(lobby) : RealtimeLobbies.IsPublicListed(lobby))
				{
					lobbies.Add(RealtimeLobbies.SummaryOf(lobby, null));
				}
			}
			return RestResults.Ok(new LobbyListResponse { Lobbies = lobbies.OrderBy(lobby => lobby.Id).ToArray() });
		}

		private UserSession? ViewerOf(System.Security.Claims.ClaimsPrincipal user)
		{
			EUserSessionType sessionType = RealtimeClaims.SessionType(user);
			long userID = RealtimeClaims.UserID(user);
			return sessionType == EUserSessionType.None || userID == -1 ? null : m_sessions.GetSessionFromUser(userID, sessionType);
		}
	}
}
