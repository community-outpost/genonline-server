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
using System.Globalization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
	public sealed partial class RealtimeHub
	{
		public async Task<Result<Empty>> JoinChannel(JoinChannelRequest request)
		{
			if (request.ChannelId < 0 || request.ChannelId > Int16.MaxValue)
			{
				return Result.Fail(ErrorCodes.ChannelUnavailable);
			}

			UserSession session = Session;
			Int16 oldChannel = session.networkRoomID;
			if (!session.TryUpdateSessionNetworkRoom((Int16)request.ChannelId, m_rooms.Current))
			{
				return Result.Fail(ErrorCodes.ChannelUnavailable);
			}

			await ChangeChannelAsync(session, oldChannel, session.networkRoomID);
			return Result.Success();
		}

		public async Task<Result<Empty>> LeaveChannel(Empty request)
		{
			UserSession session = Session;
			Int16 oldChannel = session.networkRoomID;
			session.ClearSessionNetworkRoom();
			await ChangeChannelAsync(session, oldChannel, -1);
			return Result.Success();
		}

		public async Task<Result<SendMessageData>> SendMessage(SendMessageRequest request)
		{
			string content = request.Content ?? String.Empty;
			if (content.Length == 0)
			{
				return Result.Invalid("content");
			}
			if (content.Length > ChatMaxLength)
			{
				return Result.Fail(ErrorCodes.ChatTooLong, new { Max = ChatMaxLength });
			}

			UserSession session = Session;
			Int64 author = UserID;
			SharedUserData? authorData = m_sessions.GetSharedDataForUser(author);
			if (authorData == null)
			{
				return Result.NotFound("user");
			}

			if (!TryParseChannel(request.ChannelId, out string kind, out Int64 targetID) || IsMirrorOnly(kind))
			{
				return Result.Invalid("channel_id");
			}

			if (request.Type == MessageType.Announcement && kind != "lobby")
			{
				return Result.Invalid("type");
			}

			// the audience is resolved before any limit is spent
			string storedType = StoredType(request.Type);
			ChatRoute route;
			switch (kind)
			{
				case "channel":
				{
					Int16 channelID = session.networkRoomID;
					if (channelID < 0 || targetID != channelID)
					{
						return Result.NotFound("channel");
					}
					route = await ChatSending.ChannelAsync(m_dbFactory, channelID, author, storedType, content);
					break;
				}
				case "lobby":
				{
					Lobby? lobby = session.currentLobbyID == targetID ? m_lobbyManager.GetLobby(targetID) : null;
					if (lobby == null)
					{
						return Result.NotFound("channel");
					}
					if (request.Type == MessageType.Announcement)
					{
						if (lobby.Owner != author)
						{
							return Result.Fail(ErrorCodes.LobbyNotHost);
						}
					}

					List<UserSession> memberSessions = new();
					List<Int64> memberIDs = new();
					foreach (LobbyMember? member in lobby.Members.ToArray())
					{
						if (member != null && member.IsHuman())
						{
							memberIDs.Add(member.UserID);
						}
						UserSession? memberSession = member != null && member.IsHuman() ? m_sessions.GetSessionFromUser(member.UserID, EUserSessionType.GameClient) : null;
						if (memberSession != null)
						{
							memberSessions.Add(memberSession);
						}
					}

					Int64? matchID = lobby.MatchID == 0 ? null : (Int64)lobby.MatchID;
					Func<Message, Task> send;
					if (RealtimeFanout.IsShared)
					{
						long[] skipped = await ChatSending.BlockedOfAsync(m_dbFactory, author);
						send = message => RealtimeFanout.SendAsync(RealtimeGroups.Lobby(targetID), message, skipped);
					}
					else
					{
						List<string> excluded = BlockedConnections(author, memberSessions);
						send = message => RealtimeOut.GroupExcept(RealtimeGroups.Lobby(targetID), excluded).MessageCreate(message);
					}
					// lobby lines are translated for the staff among the members only
					route = new ChatRoute(kind, targetID, (db, mentions) => m_chat.InsertLobbyMessage(db, targetID, matchID, author, storedType, content, mentions),
						message =>
						{
							// lets members who leave later still report what they received
							LobbyChatAudience.Record(targetID, memberIDs);
							return send(message);
						},
						() => memberIDs, TranslationAudience: memberIDs);
					break;
				}
				case "dm":
				{
					(ChatRoute? direct, Failure? refused) = await ChatSending.DirectAsync(m_dbFactory, targetID, author, storedType, content, CurrentLobby(), RequirePermissionAsync);
					if (refused != null)
					{
						return refused.Value;
					}
					route = direct!;
					break;
				}
				default:
				{
					(ChatRoute? group, Failure? refused) = await ChatSending.GroupAsync(m_dbFactory, targetID, author, storedType, content, CurrentLobby());
					if (refused != null)
					{
						return refused.Value;
					}
					route = group!;
					break;
				}
			}
			return await ChatSending.SendAsync(m_dbFactory, m_rooms, m_textRules.Current, m_translation, m_log, route, author, authorData.m_strDisplayName, authorData.m_NameTag, request.Type, content, ChatSending.LimitKey(author, authorData));
		}

		private partial async Task RestoreChannelAsync(UserSession session)
		{
			Int16 channelID = session.networkRoomID;
			if (channelID < 0)
			{
				return;
			}

			string channel = RealtimeGroups.Channel(channelID);
			await AnnounceChannelJoinAsync(session, channelID);
			await Groups.AddToGroupAsync(Context.ConnectionId, channel);
			await SendChannelMembersAsync(Clients.Caller, session, channelID);
			await SendChannelHistoryAsync(channelID);
		}

		// A dropped connection leaves its channel for the others, the session keeps the channel for RestoreChannelAsync
		private async Task LeaveChannelOnCloseAsync(UserSession session)
		{
			// a newer connection of the same session took over and stays in the channel
			if (m_sessions.GetWebSocketForSession(session) != null)
			{
				return;
			}

			Int16 channelID = session.networkRoomID;
			if (channelID >= 0)
			{
				await AnnounceChannelLeaveAsync(session, channelID);
			}
		}

		private async Task ChangeChannelAsync(UserSession session, Int16 oldChannel, Int16 newChannel)
		{
			if (oldChannel != newChannel)
			{
				if (oldChannel >= 0)
				{
					await Groups.RemoveFromGroupAsync(Context.ConnectionId, RealtimeGroups.Channel(oldChannel));
					await AnnounceChannelLeaveAsync(session, oldChannel);
				}

				if (newChannel >= 0)
				{
					await AnnounceChannelJoinAsync(session, newChannel);
					await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeGroups.Channel(newChannel));
				}

				PublishPresence(session.m_UserID);
			}

			if (newChannel >= 0)
			{
				await SendChannelMembersAsync(Clients.Caller, session, newChannel);
				await SendChannelHistoryAsync(newChannel);
			}
		}

		// MemberRemove carries only the user id, so the user's sessions still in the channel are added again
		private static async Task AnnounceChannelLeaveAsync(UserSession leaving, Int16 channelID)
		{
			// an invisible user was never announced to the others
			if (RealtimePresence.StatusOf(leaving.m_UserID) == PresenceStatus.Invisible)
			{
				return;
			}

			string channel = RealtimeGroups.Channel(channelID);
			IRealtimeClient audience = RealtimeOut.Group(channel);
			await audience.MemberRemove(new MemberRemoveEvent { ChannelId = channel, UserId = leaving.m_UserID });

			foreach (UserSession remaining in RealtimeOut.Sessions.GetAllDataFromUser(leaving.m_UserID))
			{
				if (!ReferenceEquals(remaining, leaving) && remaining.networkRoomID == channelID && RealtimeAudience.ConnectionOf(remaining) != null)
				{
					await audience.MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(remaining) });
				}
			}
		}

		// An invisible user shows in the channel list of no one but themselves
		internal static bool ChannelVisibleTo(Int64 viewerID, Int64 memberID, PresenceStatus status) => memberID == viewerID || status != PresenceStatus.Invisible;

		private static async Task AnnounceChannelJoinAsync(UserSession session, Int16 channelID)
		{
			if (RealtimePresence.StatusOf(session.m_UserID) != PresenceStatus.Invisible)
			{
				string channel = RealtimeGroups.Channel(channelID);
				await RealtimeOut.Group(channel).MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(session) });
			}
		}

		// Going invisible removes the user from the lists of the others and coming back adds them again, their own connections keep their list
		private async Task AnnounceChannelStatusAsync(Int64 userID)
		{
			foreach (UserSession session in m_sessions.GetAllDataFromUser(userID))
			{
				if (session.networkRoomID < 0 || RealtimeAudience.ConnectionOf(session) == null)
				{
					continue;
				}

				await RealtimeOut.Group(RealtimeGroups.Channel(session.networkRoomID)).MemberUpdate(new MemberUpdateEvent { Member = RealtimeMembers.Of(session) });
			}
		}

		private async Task AnnounceChannelVisibilityAsync(Int64 userID, bool visible)
		{
			List<string> own = new();
			foreach (UserSession session in m_sessions.GetAllDataFromUser(userID))
			{
				string? connectionID = RealtimeAudience.ConnectionOf(session);
				if (connectionID != null)
				{
					own.Add(connectionID);
				}
			}

			foreach (UserSession session in m_sessions.GetAllDataFromUser(userID))
			{
				if (session.networkRoomID < 0 || RealtimeAudience.ConnectionOf(session) == null)
				{
					continue;
				}

				string channel = RealtimeGroups.Channel(session.networkRoomID);
				IRealtimeClient audience = RealtimeOut.GroupExcept(channel, own);
				if (visible)
				{
					await audience.MemberAdd(new MemberAddEvent { ChannelId = channel, Member = RealtimeMembers.Of(session) });
				}
				else
				{
					await audience.MemberRemove(new MemberRemoveEvent { ChannelId = channel, UserId = userID });
				}
			}
		}

		private static async Task SendChannelMembersAsync(IRealtimeClient client, UserSession session, Int16 channelID)
		{
			foreach (ChannelMembersEvent part in SnapshotChunks.Split(BuildChannelMembers(channelID, session.m_UserID), SnapshotChunks.Wanted(session)))
			{
				await client.ChannelMembers(part);
			}
		}

		private static ChannelMembersEvent BuildChannelMembers(Int16 channelID, Int64 viewerID)
		{
			List<Member> members = new();
			foreach (UserSession session in RealtimeAudience.AllSessions())
			{
				if (session.networkRoomID == channelID && RealtimeAudience.ConnectionOf(session) != null
					&& ChannelVisibleTo(viewerID, session.m_UserID, RealtimePresence.StatusOf(session.m_UserID)))
				{
					members.Add(RealtimeMembers.Of(session));
				}
			}

			return new ChannelMembersEvent { ChannelId = channelID, Members = members };
		}

		// Connections of the given sessions whose user blocked the author or was blocked by them, exact for one copy only
		internal static List<string> BlockedConnections(Int64 author, IEnumerable<UserSession> sessions)
		{
			List<string> excluded = new();
			foreach (UserSession session in sessions)
			{
				if (session.m_UserID == author || !RealtimeAudience.BlockedEitherWay(author, session.m_UserID))
				{
					continue;
				}

				string? connectionID = RealtimeAudience.ConnectionOf(session);
				if (connectionID != null)
				{
					excluded.Add(connectionID);
				}
			}
			return excluded;
		}

		// Staff run a locked or slow room, so its rules hold for players only. A slow room answers like the channel rate limit.
		internal static Failure? RoomRefusal(RoomCatalogEntry? room, Int64 author, object limitKey, long now)
		{
			if (room == null || (!room.Locked && room.SlowModeS == 0) || Permissions.AnyNeedsTwoFactor(StaffRoles.PermissionsOf(author)))
			{
				return null;
			}
			if (room.Locked)
			{
				return Result.Fail(ErrorCodes.ChatRoomLocked);
			}
			return RoomSlowMode.Rooms.TryConsume(limitKey, room.ID, room.SlowModeS, now, out long retryAfterMs)
				? null
				: Result.Fail(ErrorCodes.ChatRateLimited, new { RetryAfterMs = retryAfterMs });
		}

		internal static Failure MutedFailure(Sanction mute)
		{
			return mute.ExpiresAt == null ? Result.Fail(ErrorCodes.ChatMuted) : Result.Fail(ErrorCodes.ChatMuted, new { ExpiresAt = mute.ExpiresAt.Value });
		}

		// Match lines reach the service over REST only, the realtime hub neither sends nor serves them
		internal static bool IsMirrorOnly(string kind) => kind == "match";

		internal static bool TryParseChannel(string? channelID, out string kind, out Int64 id)
		{
			kind = String.Empty;
			id = -1;
			int separator = channelID?.IndexOf(':') ?? -1;
			if (channelID == null || separator <= 0)
			{
				return false;
			}

			kind = channelID.Substring(0, separator);
			return (kind == "channel" || kind == "lobby" || kind == "dm" || kind == "group" || kind == "match")
				&& Int64.TryParse(channelID.Substring(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out id);
		}
	}
}
