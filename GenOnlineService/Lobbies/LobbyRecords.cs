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

using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// What the lobbies store and read: the match a lobby starts, the players who fail its checks, and the names and favourites of its players
	public sealed class LobbyRecords
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly MatchRepository m_matches;
		private readonly AntiCheatRepository m_antiCheat;
		private readonly MatchIdGenerator m_matchIds;

		public LobbyRecords(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, PlayerCards cards, MatchRepository matches, AntiCheatRepository antiCheat, UserRepository users, DisplayNameRepository names, SocialRepository social, SocialSets sets, MatchIdGenerator matchIds, Service.MatchFileService files, AccessControl access,
			Func<IEnumerable<Rest.ILinkedAccountProvider>> linkedAccounts, ClientRegistry clients)
		{
			Cards = cards;
			StaffRoles = staffRoles;
			Clients = clients;
			m_dbFactory = dbFactory;
			m_matches = matches;
			m_antiCheat = antiCheat;
			m_matchIds = matchIds;
			Users = users;
			Names = names;
			Social = social;
			Sets = sets;
			Files = files;
			Access = access;
			LinkedAccounts = linkedAccounts;
		}

		internal PlayerCards Cards { get; }
		internal StaffRoleMap StaffRoles { get; }
		internal UserRepository Users { get; }
		internal DisplayNameRepository Names { get; }
		internal SocialRepository Social { get; }
		internal SocialSets Sets { get; }
		internal Service.MatchFileService Files { get; }
		internal AccessControl Access { get; }
		internal ClientRegistry Clients { get; }

		// Asked for on use, because a provider needs the lobby manager, which needs these records
		internal Func<IEnumerable<Rest.ILinkedAccountProvider>> LinkedAccounts { get; }

		// Gives the lobby the id of the stored match, a failed write is logged and leaves it as it was
		internal async Task StartMatchAsync(Lobby lobby)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await m_matches.CreatePlaceholderMatchHistory(db, lobby, m_matchIds);
		}

		internal async Task FlagSuspectsAsync(ulong matchID, params IEnumerable<(long UserID, string Reason)> suspects)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			foreach ((long userID, string reason) in suspects)
			{
				await m_antiCheat.FlagAccountForReview_SuspectProbes(db, userID, matchID, reason);
			}
		}
	}
}
