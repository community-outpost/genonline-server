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
using StackExchange.Redis;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
	// The friends, requests and blocks this copy keeps for its players and its lobby hosts, kept current across copies.
	// The kept lists decide for the lobby list and matchmaking pairing, the database for joins and formed matches
	public sealed class SocialSets
	{
		private static readonly ILogger s_log = AppLog.For("GenOnlineService.Realtime.RealtimeBlocks"); // the category these messages had before
		private static readonly RedisChannel s_channel = RedisChannel.Literal("realtime.blocks");
		private static readonly RedisChannel s_socialChannel = RedisChannel.Literal("realtime.social");
		private readonly SessionRegistry m_sessions;
		private readonly SocialRepository m_rows;
		private readonly IDbContextFactory<AppDbContext>? m_dbFactory;
		private readonly LobbyHosts m_hosts;
		private BlockFanout? m_fanout;
		private SocialFanout? m_socialFanout;

		// Without a database nothing is read, as in tests
		public SocialSets(SessionRegistry sessions, SocialRepository rows, IDbContextFactory<AppDbContext>? dbFactory)
		{
			m_sessions = sessions;
			m_rows = rows;
			m_dbFactory = dbFactory;
			m_hosts = new LobbyHosts(this);
			Local = new BlockCaches(userID => OfSession(userID) ?? m_hosts.Of(userID), rows);
		}

		internal BlockCaches Local { get; }

		internal long Sequence => Local.Sequence;

		// The sets of a user with a session on this copy
		internal UserSocialContainer? OfSession(long userID) => m_sessions.GetSharedDataForUser(userID)?.GetSocialContainer();

		// Of the online users only: false and empty for anyone else
		internal bool HasFriend(long userID, long otherID) => Read(userID, c => c.Friends.Contains(otherID));

		// True when either user blocked the other
		internal bool BlockedEitherWay(long userA, long userB) => Read(userA, c => c.Blocked.Contains(userB)) || Read(userB, c => c.Blocked.Contains(userA));

		internal long[] Snapshot(long userID, Func<UserSocialContainer, HashSet<long>> set)
		{
			UserSocialContainer? container = OfSession(userID);
			if (container == null)
			{
				return Array.Empty<long>();
			}

			lock (container)
			{
				return set(container).ToArray();
			}
		}

		private bool Read(long userID, Func<UserSocialContainer, bool> read)
		{
			UserSocialContainer? container = OfSession(userID);
			if (container == null)
			{
				return false;
			}

			lock (container)
			{
				return read(container);
			}
		}

		// The host's sets, null while those of a host without a session here load, after which the lobby is listed again
		internal UserSocialContainer? OfHost(Lobby lobby, LobbyManager lobbies) => m_hosts.For(lobby, lobbies);

		internal void PrefetchHost(long hostID, long lobbyID, LobbyManager lobbies) => m_hosts.Prefetch(hostID, lobbyID, lobbies);

		internal async Task StartAsync(ISubscriber subscriber)
		{
			BlockFanout fanout = await BlockFanout.StartAsync(subscriber, s_channel, Local, m_dbFactory!);
			SocialFanout social = await SocialFanout.StartAsync(subscriber, s_socialChannel, Local, m_dbFactory!);
			Volatile.Write(ref m_fanout, fanout);
			Volatile.Write(ref m_socialFanout, social);
		}

		// Also updates the sets kept for the user as a lobby host, and moves the sequence so a database read that raced the change reads again
		internal void Update(Int64 userID, Action<UserSocialContainer> update)
		{
			Local.Touch();
			foreach (UserSocialContainer? container in new[] { OfSession(userID), m_hosts.Of(userID) })
			{
				if (container == null)
				{
					continue;
				}

				lock (container)
				{
					update(container);
				}
			}
		}

		// with the Redis backplane every copy reads both users' sets again
		public async Task SocialChangedAsync(long userID, long otherID)
		{
			SocialFanout? fanout = Volatile.Read(ref m_socialFanout);
			if (fanout == null)
			{
				return;
			}
			try
			{
				await fanout.PublishAsync(new SocialChange { UserIds = new[] { userID, otherID } });
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Publishing a social change of user {UserId} failed, other copies correct it at the next decision that reads the database", userID);
			}
		}

		public async Task ChangedAsync(long userID, long otherID, bool blocked)
		{
			BlockChange change = new BlockChange { UserId = userID, OtherId = otherID, Blocked = blocked };
			Local.Apply(change);

			BlockFanout? fanout = Volatile.Read(ref m_fanout);
			if (fanout == null)
			{
				return;
			}
			try
			{
				await fanout.PublishAsync(change);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Publishing a block change of user {UserId} failed, other copies correct it at the next lobby join or match that reads the database", userID);
			}
		}

		// Adds the sets only once read, a change that arrived during the read found no set to update, so the guarded reload reads again; false without a database
		internal async Task<bool> LoadHostAsync(long hostID, Action<UserSocialContainer> keep)
		{
			if (m_dbFactory == null)
			{
				return false;
			}
			long before = Sequence;
			UserSocialContainer stored;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				stored = await m_rows.SetsOf(db, hostID);
			}
			keep(stored);
			if (Sequence != before)
			{
				await ReloadAsync(hostID);
			}
			return true;
		}

		public Task ReloadAsync(long userID) => m_dbFactory == null ? Task.CompletedTask : Local.ReloadAsync(m_dbFactory, userID);

		// null when the read failed and the caches decide alone
		public async Task<HashSet<long>?> BlockersAsync(AppDbContext db, long targetID, IReadOnlyCollection<long> userIDs)
		{
			try
			{
				return await m_rows.BlockersOf(db, targetID, userIDs);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Reading the blockers of user {UserId} failed, the cached block lists decide", targetID);
				return null;
			}
		}

		// null when the read failed and the caches decide alone
		public async Task<HashSet<long>?> FriendsAmongAsync(AppDbContext db, long userID, IReadOnlyCollection<long> userIDs)
		{
			try
			{
				return await m_rows.FriendsAmong(db, userID, userIDs);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Reading the friends of user {UserId} failed, the cached friend lists decide", userID);
				return null;
			}
		}

		// null when the read failed and the caches decide alone
		public async Task<List<(long UserId, long BlockedUserId)>?> BlocksAmongAsync(AppDbContext db, IReadOnlyCollection<long> userIDs)
		{
			try
			{
				return await m_rows.BlocksAmong(db, userIDs);
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Reading the blocks among {Count} matched players failed, the cached block lists decide", userIDs.Count);
				return null;
			}
		}

		// A cached answer the database contradicts was missed or raced, the reload makes the cache agree again
		public void Resync(long userID)
		{
			if (Local.Of(userID) == null)
			{
				return;
			}
			RealtimeOut.Fire(ReloadAsync(userID));
		}
	}
}
