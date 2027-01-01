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
using System.Text.Json;
using GenOnlineService.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService.Realtime
{
	// Presence of a user from their sessions, an abandoned session in its reconnect grace still counts
	public sealed class RealtimePresence(SessionRegistry sessions, SocialSets sets)
	{
		// What friends see, an invisible user looks exactly like an offline one
		public FriendPresenceEvent Of(Int64 userID) => ForFriends(Real(userID), StatusOf(userID));

		public void Publish(Int64 userID)
		{
			FriendPresenceEvent presence = Of(userID);
			IReadOnlyCollection<Int64> friends = FriendsToTell(userID);
			if (friends.Count > 0)
			{
				RealtimeOut.Fire(RealtimeOut.Users(friends).FriendPresence(presence));
			}
		}

		// The user's own cache when they are online, which reaches friends on every copy, otherwise every user on this copy who lists them as a friend
		private IReadOnlyCollection<Int64> FriendsToTell(Int64 userID)
		{
			if (sets.OfSession(userID) != null)
			{
				return sets.Snapshot(userID, c => c.Friends);
			}

			return sessions.AllSessions().Select(s => s.m_UserID).Distinct().Where(id => sets.HasFriend(id, userID)).ToArray();
		}

		public PresenceStatus StatusOf(Int64 userID) => sessions.GetSharedDataForUser(userID)?.PresenceStatus ?? PresenceStatus.Online;

		public static bool TryParseStatus(string? value, out PresenceStatus status)
		{
			foreach (PresenceStatus candidate in Enum.GetValues<PresenceStatus>())
			{
				if (value == JsonNamingPolicy.SnakeCaseLower.ConvertName(candidate.ToString()))
				{
					status = candidate;
					return true;
				}
			}
			status = default;
			return false;
		}

		public static FriendPresenceEvent ForFriends(FriendPresenceEvent real, PresenceStatus status) =>
			status == PresenceStatus.Invisible ? new FriendPresenceEvent { UserId = real.UserId } : real with { Status = status };

		private FriendPresenceEvent Real(Int64 userID)
		{
			List<UserSession> own = sessions.GetAllDataFromUser(userID);
			PresenceActivity activity = PresenceActivity.Offline;
			Int64? channelID = null;
			foreach (UserSession session in own)
			{
				PresenceActivity sessionActivity = ActivityOf(session);
				if (Rank(sessionActivity) > Rank(activity))
				{
					activity = sessionActivity;
				}
				// the game client's channel wins when the sessions sit in different channels
				if (session.networkRoomID >= 0 && (channelID == null || session.GetSessionType() == EUserSessionType.GameClient))
				{
					channelID = session.networkRoomID;
				}
			}

			return new FriendPresenceEvent
			{
				UserId = userID,
				Online = own.Count > 0,
				Clients = own.Select(s => RealtimeMembers.ClientOf(s.GetSessionType())).Distinct().OrderBy(c => c).ToArray(),
				Activity = activity,
				ChannelId = channelID
			};
		}

		private PresenceActivity ActivityOf(UserSession session)
		{
			if (session.currentLobbyID != -1)
			{
				Lobby? lobby = sessions.Lobbies.GetLobby(session.currentLobbyID);
				return lobby?.State == ELobbyState.INGAME ? PresenceActivity.InGame : PresenceActivity.Lobby;
			}

			if (session.IsRegisteredForMatchmaking)
			{
				return PresenceActivity.Matchmaking;
			}

			return session.networkRoomID >= 0 ? PresenceActivity.Channel : PresenceActivity.Menu;
		}

		private static int Rank(PresenceActivity activity) => activity switch
		{
			PresenceActivity.InGame => 5,
			PresenceActivity.Lobby => 4,
			PresenceActivity.Matchmaking => 3,
			PresenceActivity.Channel => 2,
			PresenceActivity.Menu => 1,
			_ => 0
		};
	}

	public static class PresenceWiring
	{
		// The session registry comes from the host
		public static IServiceCollection AddPresence(this IServiceCollection services)
		{
			services.TryAddSingleton<PlayerPresence>();
			services.TryAddSingleton<SocialRepository>();
			services.TryAddSingleton<SocialSets>();
			services.TryAddSingleton<RealtimePresence>();
			services.TryAddSingleton<RoomMembers>();
			services.TryAddSingleton<Names.DisplayNameRepository>();
			services.TryAddSingleton<Names.LiveNames>();
			services.TryAddSingleton<Names.INameNotices, RealtimeNameNotices>();
			return services;
		}
	}
}
