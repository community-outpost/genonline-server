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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	public static class OnlinePlayers
	{
		// One member per connected user; with several sessions the game session names the client, then the launcher, then chat
		public static IEnumerable<Member> Members(SessionRegistry registry)
		{
			EUserSessionType[] priority = [EUserSessionType.GameClient, EUserSessionType.GameLauncher, EUserSessionType.ChatClient];
			var sessions = registry.GetUserDataCache();
			HashSet<long> seen = new();
			foreach (EUserSessionType sessionType in priority)
			{
				if (!sessions.TryGetValue(sessionType, out var byUser))
				{
					continue;
				}
				foreach (long userID in byUser.Keys)
				{
					SharedUserData? shared = registry.GetSharedDataForUser(userID);
					if (shared != null && shared.PresenceStatus != PresenceStatus.Invisible && seen.Add(userID))
					{
						yield return RealtimeMembers.Of(userID, shared.m_strDisplayName, RealtimeMembers.ClientOf(sessionType), shared.m_NameTag);
					}
				}
			}
		}

		// Where the player is, from every session they have: one in a lobby wins over one in the menus, as in UserPresence.
		// Null when the last session ended since the member was listed
		public static OnlinePlayer? ViewOf(Member member, IReadOnlyList<UserSession> sessions, Func<long, Lobby?> lobbyOf)
		{
			if (sessions.Count == 0)
			{
				return null;
			}

			long lobbyID = sessions.Select(session => session.currentLobbyID).FirstOrDefault(id => id != -1, -1);
			Lobby? lobby = lobbyID == -1 ? null : lobbyOf(lobbyID);
			return new OnlinePlayer
			{
				Id = member.Id,
				Name = member.Name,
				Tag = member.Tag,
				Badges = member.Badges,
				Client = member.Client,
				Clan = member.Clan,
				Activity = ActivityOf(lobbyID, lobby),
				LobbyType = lobby == null ? null : lobby.LobbyType == ELobbyType.QuickMatch ? LobbyType.QuickMatch : LobbyType.Custom,
				LobbyName = lobby != null && RealtimeLobbies.IsNamePublic(lobby) ? lobby.Name : null
			};
		}

		// A session still pointing at a lobby that is gone counts as in a lobby, as UserPresence does
		private static PlayerActivity ActivityOf(long lobbyID, Lobby? lobby)
		{
			if (lobbyID == -1)
			{
				return PlayerActivity.Menus;
			}
			return lobby?.State is ELobbyState.INGAME or ELobbyState.COMPLETE ? PlayerActivity.Match : PlayerActivity.Lobby;
		}
	}

	// Apart from PlayersController, whose routes are for the sessions of players only: this route also answers a token
	// with players.read, which reads the connected players (online=true) and nothing else
	[ApiController]
	[Tags("Players")]
	[Authorize(Policy = AuthPolicies.PlayerSessionOrPlayersRead)]
	[TokenRateLimit]
	public sealed class PlayerListController : ControllerBase
	{
		private const string TokenDescription = "A `gopat-` token with `players.read` reads the connected players only: `online=true` is required, and a name search alone is refused. "
			+ "Its answer is the second form: each player also has `activity` (`menus`, `lobby` or `match`), `lobby_type` when in a lobby, "
			+ "`lobby_name` when the lobby is a custom game that is not friends-only (also while its match runs; never for quick match). It may ask for up to 1000 players per page.\n\n"
			+ "Players who appear invisible are left out for every caller. The paging headers are `X-Total`, `X-Page`, `X-Per-Page`, `X-Next-Page` and `Link`.";

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly SessionRegistry m_sessions;
		private readonly Func<long, Lobby?> m_lobbyOf;

		public PlayerListController(IDbContextFactory<AppDbContext> dbFactory, LobbyManager lobbyManager, SessionRegistry sessions) : this(dbFactory, lobbyManager.GetLobby, sessions)
		{
		}

		internal PlayerListController(IDbContextFactory<AppDbContext> dbFactory, Func<long, Lobby?> lobbyOf, SessionRegistry sessions)
		{
			m_dbFactory = dbFactory;
			m_sessions = sessions;
			m_lobbyOf = lobbyOf;
		}

		[EndpointSummary("Lists connected players or searches players by name.")]
		[EndpointDescription(TokenDescription)]
		[ApiQueryParameter("online", "boolean", "`true` lists the connected players. Without it `search` is required.")]
		[ApiQueryParameter("search", "string", "The start of a name, 2 characters or more, or `Name#tag` for one player. With `online=true` it narrows the connected players.")]
		[ApiQueryParameter("page", "integer", "The page, 1 by default.", Minimum = 1)]
		[ApiQueryParameter("per_page", "integer", "Players per page, 20 by default and 100 at most; 1000 at most for a token with `players.read`.", Minimum = 1, Maximum = PlayerArgs.MaxOnlinePerPageWithToken)]
		[ProducesResponseType<PlayerListResponse>(StatusCodes.Status200OK)]
		[ApiAlternateResponse(typeof(OnlinePlayerListResponse))]
		[HttpGet("~/api/v1/players")]
		public async Task<IActionResult> List()
		{
			// The scheme of the request makes the caller a session or a token, never both
			bool withToken = ApiTokenPrincipals.HasPermission(User, Permissions.PlayersRead);

			(PlayerListArgs args, Failure? failure) = PlayerArgs.ReadList(Request.Query);
			if (failure == null && withToken && !args.Online)
			{
				// the answer of the policy to a token on any other player route
				failure = Result.Fail(ErrorCodes.Forbidden);
			}
			if (failure == null)
			{
				(OffsetPage page, Failure? pageFailure) = Paging.ReadOffset(Request, withToken ? PlayerArgs.MaxOnlinePerPageWithToken : OffsetPage.MaxPerPage);
				if (pageFailure == null)
				{
					return args.Online ? ListOnline(args.Search, args.Tag, page, withToken) : await SearchAsync(args.Search!, args.Tag, page);
				}
				failure = pageFailure;
			}
			return RestResults.Fail(failure.Value);
		}

		private IActionResult ListOnline(string? search, int? tag, OffsetPage page, bool withToken)
		{
			string? prefix = search == null ? null : NameNormalizer.Normalize(search);
			List<Member> online = OnlinePlayers.Members(m_sessions)
				.Where(member => prefix == null || (tag == null
					? NameNormalizer.Normalize(member.Name).StartsWith(prefix, StringComparison.Ordinal)
					: NameNormalizer.Normalize(member.Name) == prefix && member.Tag == Database.DisplayNames.FormatTag(tag.Value)))
				.OrderBy(member => NameNormalizer.Normalize(member.Name), StringComparer.Ordinal)
				.ThenBy(member => member.Id)
				.ToList();

			Paging.WriteOffsetHeaders(HttpContext, page, online.Count);
			IEnumerable<Member> shown = online.Skip(page.Skip).Take(page.PerPage);
			if (!withToken)
			{
				return RestResults.Ok(new PlayerListResponse { Players = shown.ToArray() });
			}
			return RestResults.Ok(new OnlinePlayerListResponse
			{
				Players = shown.Select(member => OnlinePlayers.ViewOf(member, m_sessions.GetAllDataFromUser(member.Id), m_lobbyOf)).OfType<OnlinePlayer>().ToArray()
			});
		}

		private async Task<IActionResult> SearchAsync(string search, int? tag, OffsetPage page)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			(int total, List<Database.PublicPlayer> players) = tag == null
				? await Database.PublicPlayers.Search(db, search, page.Skip, page.PerPage)
				: await PlayerSearch.ByNameAndTag(db, search, tag.Value, page.Skip, page.PerPage);

			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(new PlayerListResponse { Players = players.Select(player => RealtimeMembers.Of(player.ID, player.Name, null, player.NameTag)).ToArray() });
		}
	}
}
