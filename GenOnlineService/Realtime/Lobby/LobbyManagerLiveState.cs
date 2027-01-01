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

using GenOnlineService.Realtime;
using System.Collections.Concurrent;

namespace GenOnlineService
{
	public partial class Lobby
	{
		// Only FromLive builds a lobby without a creating session
		private readonly SessionRegistry m_sessions;
		internal SessionRegistry Sessions => m_sessions;

		private readonly ILobbyClients m_clients;

		private readonly LobbyRecords m_records;
		internal LobbyRecords Records => m_records;

		private Lobby(SessionRegistry sessions, ILobbyClients clients, LobbyRecords? records = null)
		{
			m_sessions = sessions;
			m_clients = clients;
			// shortcut: a lobby that never writes (seats of another copy, the tests) gets no database, drop the default when they pass theirs
			m_records = records ?? new LobbyRecords(null!, new MatchRepository(), new AntiCheatRepository(), new Identity.UserRepository(new Names.DisplayNameRepository(), new SanctionRepository(new SanctionEvidenceRepository())), new Names.DisplayNameRepository(), new SocialRepository(), new SocialSets(sessions, new SocialRepository(), null), null!,
				new Service.MatchFileService(null!, new MatchRepository(), new MatchFileRepository()));
			GameClientOf = ClientOf;
		}

		private IRealtimeClient ClientOf(LobbyMember member) => m_clients.Of(member.GetSession().TryGetTarget(out UserSession? session) ? session : null);
	}

	// The restored lobbies of a copy that took over after an unplanned failover, until their members reconnect or the grace ends
	public partial class LobbyManager
	{
		// A leave from a lobby during its move, a kick, ban, logout, supersede or expiry, sent to the copy that takes the lobby
		internal static Action<long, long, bool>? MovingLeave { get; set; }

		// The lobbies that left this copy for another one, a matchmaking bucket of one of them is released without an abort
		private readonly ConcurrentDictionary<long, byte> m_movedAway = new();

		internal bool MovedAway(long lobbyID) => m_movedAway.ContainsKey(lobbyID);

		internal void ClearMovedAway() => m_movedAway.Clear();

		private readonly ConcurrentDictionary<long, long> m_restoredMembers = new();
		private long m_restoredDeadline;

		internal bool HasRestoredMembers => !m_restoredMembers.IsEmpty;

		// false when a lobby with that id is already here
		internal Lobby LobbyFromLive(Failover.LobbyLive live) => Lobby.FromLive(live, m_sessions, m_clients, m_records);

		internal bool AdoptRestoredLobby(Lobby lobby, long graceMs)
		{
			if (!m_dictLobbies.TryAdd(lobby.LobbyID, lobby))
			{
				Lobby? local = GetLobby(lobby.LobbyID);
				if (local == null)
				{
					return false;
				}

				// a lobby this copy was handing over stays here with its members
				if (local.IsMovingAway)
				{
					local.CancelMove();
					return true;
				}

				// any other local copy is stale next to the stored state of a newer owner epoch, its connected members keep their seats
				if (!m_dictLobbies.TryUpdate(lobby.LobbyID, lobby, local))
				{
					return false;
				}
				local.OnLobbyNeedsDestroyed -= HandleLobbyNeedsDestroyed;
				local.MarkReplaced();
				foreach (UserSession session in local.MemberSessions())
				{
					lobby.SeatLocked(session);
				}
				_logger.LogWarning("Lobby {LobbyId} replaced its stale local copy with the stored state", lobby.LobbyID);
			}

			lobby.OnLobbyNeedsDestroyed += HandleLobbyNeedsDestroyed;
			foreach (long userID in lobby.MembersWithoutSession())
			{
				// a claim of another restored lobby stays, the takeover already kept only the newest seat
				if (!m_restoredMembers.TryAdd(userID, lobby.LobbyID))
				{
					_logger.LogWarning("User {UserId} of restored lobby {LobbyId} already holds a seat in restored lobby {OtherLobbyId}", userID, lobby.LobbyID, m_restoredMembers.GetValueOrDefault(userID));
				}
			}
			Interlocked.Exchange(ref m_restoredDeadline, Environment.TickCount64 + graceMs);

			// the host of a restored or moved lobby has no session here yet, the list filter reads the sets kept for the lobby
			m_records.Sets.PrefetchHost(lobby.Owner, lobby.LobbyID, this);
			_ = Task.Run(() => SeatConnectedMembersAsync(lobby));
			return true;
		}

		// leaves without being finished, its members switch next
		internal void RemoveMovedLobby(Lobby lobby)
		{
			if (m_dictLobbies.TryRemove(new KeyValuePair<long, Lobby>(lobby.LobbyID, lobby)))
			{
				m_movedAway[lobby.LobbyID] = 0;
				lobby.OnLobbyNeedsDestroyed -= HandleLobbyNeedsDestroyed;
				lobby.MarkReplaced();
				LobbyListPublisher.MarkDirty(lobby.LobbyID);
			}
		}

		// A lobby another copy owns now leaves this copy without being finished, returns the sessions of its members to close
		internal IReadOnlyCollection<UserSession> DropLostLobby(long lobbyID)
		{
			Lobby? lobby = GetLobby(lobbyID);
			if (lobby == null || lobby.IsMovingAway)
			{
				return Array.Empty<UserSession>();
			}
			IReadOnlyCollection<UserSession> sessions = lobby.MemberSessions();
			RemoveMovedLobby(lobby);
			return sessions;
		}

		// A fenced copy owns nothing: every lobby leaves without being finished, the copy that took over carries them on
		internal void DropAllLocal()
		{
			foreach (Lobby lobby in m_dictLobbies.Values.ToArray())
			{
				RemoveMovedLobby(lobby);
			}
			m_restoredMembers.Clear();
		}

		internal async Task AttachRestoredAsync(UserSession session)
		{
			if (session.GetSessionType() != EUserSessionType.GameClient || (m_restoredMembers.IsEmpty && !m_matchmaking.HasRestoredTickets))
			{
				return;
			}

			bool attached = false;
			using (await AcquireMembershipGateAsync(session.m_UserID))
			{
				if (!IsCurrentSession(session) || session.IsRetired)
				{
					return;
				}

				if (session.currentLobbyID == -1 && m_restoredMembers.TryRemove(session.m_UserID, out long lobbyID))
				{
					Lobby? lobby = GetLobby(lobbyID);
					attached = lobby != null && await lobby.AttachRestoredMemberAsync(session);
					if (attached)
					{
						_logger.LogInformation("User {UserId} took its seat again in restored lobby {LobbyId}", session.m_UserID, lobbyID);
					}
				}

				await m_matchmaking.ReattachRestoredTicketAsync(session, m_sessions);
			}

			if (attached)
			{
				m_clients.PresenceChanged(session.m_UserID);
			}
		}

		internal async Task DropUnclaimedRestoredMembersAsync()
		{
			if (m_restoredMembers.IsEmpty && !m_matchmaking.HasRestoredTickets)
			{
				return;
			}
			await ReattachConnectedTicketsAsync();
			if (Environment.TickCount64 < Interlocked.Read(ref m_restoredDeadline))
			{
				return;
			}

			m_matchmaking.DropExpiredRestoredTickets();
			foreach ((long userID, long lobbyID) in m_restoredMembers.ToArray())
			{
				if (!m_restoredMembers.TryRemove(new KeyValuePair<long, long>(userID, lobbyID)))
				{
					continue;
				}

				try
				{
					using (await AcquireMembershipGateAsync(userID))
					{
						Lobby? lobby = GetLobby(lobbyID);
						if (lobby != null && await SeatConnectedMemberAsync(lobby, userID))
						{
							_logger.LogInformation("User {UserId} was connected before restored lobby {LobbyId} arrived and took its seat", userID, lobbyID);
						}
						else if (lobby != null && !lobby.IsMovingAway && await lobby.DropRestoredMemberAsync(userID))
						{
							_logger.LogInformation("User {UserId} did not reconnect to restored lobby {LobbyId} and left it", userID, lobbyID);
						}

						// a player who never came back is offline for friends here, no other copy says so
						m_matchmaking.PublishPresence(userID);
					}
				}
				catch (Exception ex)
				{
					// The seat is tried again on the next tick, a seat already taken or dropped is left alone then
					m_restoredMembers.TryAdd(userID, lobbyID);
					_logger.LogWarning(ex, "Settling the restored seat of user {UserId} in lobby {LobbyId} failed", userID, lobbyID);
				}
			}
		}

		// Links the connected game client of a restored seat to it, false when the user has no such client or is in another lobby
		private async Task<bool> SeatConnectedMemberAsync(Lobby lobby, long userID)
		{
			UserSession? session = membershipConnections.GetSession(userID, EUserSessionType.GameClient);
			if (session == null || session.IsRetired || session.currentLobbyID != -1 || !await lobby.AttachRestoredMemberAsync(session))
			{
				return false;
			}

			await m_clients.EnterAsync(session, lobby.LobbyID);
			await RealtimeHub.ResumeLobbyAsync(lobby, session, m_clients.Of(session));
			return true;
		}

		// Players already connected when their restored tickets arrive get them back on the next tick, until the grace ends
		private async Task ReattachConnectedTicketsAsync()
		{
			// a queue that this copy is handing over forms no match, its tickets wait for the copy that takes it
			if (m_matchmaking.HoldFormation)
			{
				return;
			}

			foreach (long userID in m_matchmaking.RestoredTicketUsers())
			{
				try
				{
					// a connection still before its group joins would miss the queued status, its own connect hands the ticket back after the joins
					UserSession? session = membershipConnections.GetSession(userID, EUserSessionType.GameClient);
					if (session == null || session.IsRetired || m_sessions.GetWebSocketForSession(session)?.GroupsJoined != true)
					{
						continue;
					}

					using (await AcquireMembershipGateAsync(userID))
					{
						if (IsCurrentSession(session) && !session.IsRetired && await m_matchmaking.ReattachRestoredTicketAsync(session, m_sessions))
						{
							_logger.LogInformation("User {UserId} was connected when its restored matchmaking ticket arrived and got it back", userID);
						}
					}
				}
				catch (Exception ex)
				{
					_logger.LogWarning(ex, "Giving user {UserId} its restored matchmaking ticket back failed", userID);
				}
			}
		}

		// Players already connected when their restored lobby arrives take their seats at once, the grace end checks again for any missed here
		internal async Task SeatConnectedMembersAsync(Lobby lobby)
		{
			foreach (long userID in lobby.MembersWithoutSession())
			{
				try
				{
					bool seated = false;
					using (await AcquireMembershipGateAsync(userID))
					{
						if (m_restoredMembers.TryGetValue(userID, out long held) && held == lobby.LobbyID && await SeatConnectedMemberAsync(lobby, userID))
						{
							m_restoredMembers.TryRemove(new KeyValuePair<long, long>(userID, lobby.LobbyID));
							seated = true;
						}
					}

					if (seated)
					{
						_logger.LogInformation("User {UserId} was connected when restored lobby {LobbyId} arrived and took its seat", userID, lobby.LobbyID);
						m_clients.PresenceChanged(userID);
					}
				}
				catch (Exception ex)
				{
					_logger.LogWarning(ex, "Seating connected user {UserId} in restored lobby {LobbyId} failed, the grace end tries again", userID, lobby.LobbyID);
				}
			}
		}
	}
}
