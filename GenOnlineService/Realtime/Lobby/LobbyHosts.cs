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

using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

namespace GenOnlineService.Realtime
{
	// Social sets of lobby hosts without a session on this copy (after a restore or a move), so the lobby list filter does not depend on the host being connected here
	internal sealed class LobbyHosts(SocialSets sets)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(LobbyHosts));
		private readonly ConcurrentDictionary<long, UserSocialContainer> m_hosts = new();
		private readonly ConcurrentDictionary<long, byte> m_loading = new();

		public UserSocialContainer? Of(long userID) => m_hosts.TryGetValue(userID, out UserSocialContainer? container) ? container : null;

		// The host's sets, null while those of a host without a session here load, after which the lobby is listed again
		public UserSocialContainer? For(Lobby lobby, LobbyManager lobbies)
		{
			UserSocialContainer? session = sets.OfSession(lobby.Owner);
			if (session != null)
			{
				// the session's sets follow every change, a kept copy of them would go stale
				m_hosts.TryRemove(lobby.Owner, out _);
				return session;
			}
			UserSocialContainer? container = Of(lobby.Owner);
			if (container == null)
			{
				Prefetch(lobby.Owner, lobby.LobbyID, lobbies);
			}
			return container;
		}

		public void Prefetch(long hostID, long lobbyID, LobbyManager lobbies)
		{
			if (sets.OfSession(hostID) != null || m_hosts.ContainsKey(hostID) || !m_loading.TryAdd(hostID, 0))
			{
				return;
			}
			RealtimeOut.Fire(LoadAsync(hostID, lobbyID, lobbies));
		}

		private async Task LoadAsync(long hostID, long lobbyID, LobbyManager lobbies)
		{
			try
			{
				if (!await sets.LoadHostAsync(hostID, stored => m_hosts[hostID] = stored))
				{
					return;
				}

				// lobbies whose host has a session again, or that left this copy, need no sets here
				HashSet<long> hosts = lobbies.GetLobbies().Select(lobby => lobby.Owner).ToHashSet();
				foreach (long userID in m_hosts.Keys)
				{
					if (!hosts.Contains(userID) || sets.OfSession(userID) != null)
					{
						m_hosts.TryRemove(userID, out _);
					}
				}
				LobbyListPublisher.MarkDirty(lobbyID);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Loading the social sets of lobby host {UserId} failed", hostID);
				m_loading.TryRemove(hostID, out _);

				// the next list flush tries the load again, so the hidden lobby does not stay hidden
				LobbyListPublisher.MarkDirty(lobbyID);
			}
			finally
			{
				m_loading.TryRemove(hostID, out _);
			}
		}
	}
}
