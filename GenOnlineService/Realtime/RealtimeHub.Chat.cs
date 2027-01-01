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
					route = await m_sending.ChannelAsync(channelID, author, storedType, content);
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

					List<Int64> memberIDs = lobby.Members.ToArray().Where(m => m != null && m.IsHuman()).Select(m => m!.UserID).ToList();
					route = await m_sending.LobbyAsync(targetID, lobby.MatchID == 0 ? null : (Int64)lobby.MatchID, author, storedType, content, memberIDs);
					break;
				}
				case "dm":
				{
					(ChatRoute? direct, Failure? refused) = await m_sending.DirectAsync(targetID, author, storedType, content, CurrentLobby(), RequirePermissionAsync);
					if (refused != null)
					{
						return refused.Value;
					}
					route = direct!;
					break;
				}
				default:
				{
					(ChatRoute? group, Failure? refused) = await m_sending.GroupAsync(targetID, author, storedType, content, CurrentLobby());
					if (refused != null)
					{
						return refused.Value;
					}
					route = group!;
					break;
				}
			}
			return await m_sending.SendAsync(route, author, authorData.m_strDisplayName, authorData.m_NameTag, request.Type, content, ChatSending.LimitKey(author, authorData));
		}

		private partial async Task RestoreChannelAsync(UserSession session)
		{
			Int16 channelID = session.networkRoomID;
			if (channelID < 0)
			{
				return;
			}

			string channel = RealtimeGroups.Channel(channelID);
			await m_members.JoinAsync(session, channelID);
			await Groups.AddToGroupAsync(Context.ConnectionId, channel);
			await m_members.SendAsync(Clients.Caller, session, channelID);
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
				await m_members.LeaveAsync(session, channelID);
			}
		}

		private async Task ChangeChannelAsync(UserSession session, Int16 oldChannel, Int16 newChannel)
		{
			if (oldChannel != newChannel)
			{
				if (oldChannel >= 0)
				{
					await Groups.RemoveFromGroupAsync(Context.ConnectionId, RealtimeGroups.Channel(oldChannel));
					await m_members.LeaveAsync(session, oldChannel);
				}

				if (newChannel >= 0)
				{
					await m_members.JoinAsync(session, newChannel);
					await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeGroups.Channel(newChannel));
				}

				m_presence.Publish(session.m_UserID);
			}

			if (newChannel >= 0)
			{
				await m_members.SendAsync(Clients.Caller, session, newChannel);
				await SendChannelHistoryAsync(newChannel);
			}
		}

		// An invisible user shows in the channel list of no one but themselves
		internal static bool ChannelVisibleTo(Int64 viewerID, Int64 memberID, PresenceStatus status) => memberID == viewerID || status != PresenceStatus.Invisible;

		// Staff run a locked or slow room, so its rules hold for players only. A slow room answers like the channel rate limit.
		internal static Failure? RoomRefusal(StaffRoleMap staffRoles, RoomCatalogEntry? room, Int64 author, object limitKey, long now)
		{
			if (room == null || (!room.Locked && room.SlowModeS == 0) || Permissions.AnyNeedsTwoFactor(staffRoles.PermissionsOf(author)))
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
