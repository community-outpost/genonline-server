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
			if (!session.TryUpdateSessionNetworkRoom((Int16)request.ChannelId))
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
			SharedUserData? authorData = WebSocketManager.GetSharedDataForUser(author);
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
			Func<AppDbContext, Task<ChatMessage>> store;
			Func<Message, Task> deliver;
			Func<IEnumerable<Int64>> mentionable;
			long[] mentions = [];
			Int64? staffRecipient = null;
			// channel lines reach every staff reader, lobby lines only the staff among the members
			IEnumerable<long>? translationAudience = null;
			switch (kind)
			{
				case "channel":
				{
					Int16 channelID = session.networkRoomID;
					if (channelID < 0 || targetID != channelID)
					{
						return Result.NotFound("channel");
					}

					store = db => Database.Chat.InsertChannelMessage(db, channelID, author, storedType, content, mentions);
					// an invisible member is not in the channel list of the author, so a bare @name does not find them either
					mentionable = () => RealtimeAudience.AllSessions().Where(s => s.networkRoomID == channelID && RealtimeAudience.ConnectionOf(s) != null
						&& ChannelVisibleTo(author, s.m_UserID, RealtimePresence.StatusOf(s.m_UserID))).Select(s => s.m_UserID);
					if (RealtimeFanout.IsShared)
					{
						long[] skipped = await BlockedEitherWayOfAsync(author);
						deliver = message => RealtimeFanout.SendAsync(RealtimeGroups.Channel(channelID), message, skipped);
					}
					else
					{
						List<string> excluded = BlockedConnections(author, RealtimeAudience.AllSessions().Where(s => s.networkRoomID == channelID));
						deliver = message => RealtimeOut.GroupExcept(RealtimeGroups.Channel(channelID), excluded).MessageCreate(message);
					}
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
						UserSession? memberSession = member != null && member.IsHuman() ? WebSocketManager.GetSessionFromUser(member.UserID, EUserSessionType.GameClient) : null;
						if (memberSession != null)
						{
							memberSessions.Add(memberSession);
						}
					}

					Int64? matchID = lobby.MatchID == 0 ? null : (Int64)lobby.MatchID;
					store = db => Database.Chat.InsertLobbyMessage(db, targetID, matchID, author, storedType, content, mentions);
					mentionable = () => memberIDs;
					translationAudience = memberIDs;
					Func<Message, Task> send;
					if (RealtimeFanout.IsShared)
					{
						long[] skipped = await BlockedEitherWayOfAsync(author);
						send = message => RealtimeFanout.SendAsync(RealtimeGroups.Lobby(targetID), message, skipped);
					}
					else
					{
						List<string> excluded = BlockedConnections(author, memberSessions);
						send = message => RealtimeOut.GroupExcept(RealtimeGroups.Lobby(targetID), excluded).MessageCreate(message);
					}
					deliver = message =>
					{
						// lets members who leave later still report what they received
						LobbyChatAudience.Record(targetID, memberIDs);
						return send(message);
					};
					break;
				}
				case "dm":
				{
					if (targetID <= 0 || targetID == author)
					{
						return Result.Invalid("channel_id");
					}

					DirectAccess access = await DirectAccessAsync(author, targetID);
					if (access == DirectAccess.UnknownUser)
					{
						return Result.NotFound("user");
					}
					if (CurrentLobby()?.InStartedMatchWith(author, targetID) == true)
					{
						return Result.Fail(ErrorCodes.ChatSameMatch);
					}
					if (access == DirectAccess.Denied)
					{
						return Result.Fail(ErrorCodes.ChatNotFriends);
					}
					if (access == DirectAccess.Staff)
					{
						staffRecipient = targetID;
					}

					Int64 recipient = targetID;
					store = db => Database.Chat.InsertDirectMessage(db, author, recipient, storedType, content, mentions);
					mentionable = () => [author, recipient];

					// each side sees the conversation as dm:<the other user>
					deliver = async message =>
					{
						await RealtimeOut.User(author).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(recipient) });
						await RealtimeOut.User(recipient).MessageCreate(message with { ChannelId = Database.Chat.DirectConversationKey(author) });
					};
					break;
				}
				default:
				{
					// group:<id>, members who block each other stay in the group and never receive each other's messages
					Int64 groupID = targetID;
					Int64[] recipients;
					Int64[] groupMembers;
					await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
					{
						Database.GroupInfo? group = await Database.Chat.GetGroup(db, groupID);
						if (group == null || !GroupAudience.Contains(group, author))
						{
							return Result.Fail(ErrorCodes.GroupNotMember);
						}

						// a staff group reaches the holders of its linked roles as well
						IReadOnlyList<long> audience = GroupAudience.Of(group);
						HashSet<long> blocked = await BlockedEitherWayAsync(db, author);
						IEnumerable<long> reachable = CurrentLobby()?.OutsideStartedMatchOf(author, audience) ?? audience;
						recipients = reachable.Where(id => id == author || !blocked.Contains(id)).ToArray();
						groupMembers = audience.ToArray();
					}

					store = db => Database.Chat.InsertGroupMessage(db, groupID, author, storedType, content, mentions);
					mentionable = () => groupMembers;
					deliver = message => RealtimeOut.Users(recipients).MessageCreate(message);
					break;
				}
			}

			Sanction? mute;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				mute = await Database.Moderation.GetActiveMute(db, author)
					?? (kind == "channel" ? await Database.Moderation.GetActiveRoomMute(db, author, targetID) : null);
			}
			if (mute != null)
			{
				return MutedFailure(mute);
			}

			if (kind == "channel" && RoomRefusal(RoomCatalog.Of(targetID), author, authorData, Environment.TickCount64) is Failure roomRefused)
			{
				return roomRefused;
			}

			// only the public channel chat is rate limited, lobby hosts can kick and direct and group messages go to friends
			if (kind == "channel" && !ChatRateLimiter.Channel.TryConsume(authorData, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.ChatRateLimited, new { RetryAfterMs = retryAfterMs });
			}

			// the text rules may block the message, the text itself is stored and delivered as written
			if (TextRules.TextChecks.ChatRefusal(content, author) is Failure refused)
			{
				return refused;
			}

			// stored before delivery, so the wire id and created_at are the stored ones and history never misses a delivered message
			ChatMessage stored;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				// mentions resolve on the text as stored and delivered
				mentions = await ChatMentions.ResolveAsync(db, content, mentionable(), outsidersByTag: kind == "channel");
				stored = await store(db);

				// ids only, the audit row never holds the chat text
				if (staffRecipient is Int64 staffTarget)
				{
					await Database.Moderation.LogAction(db, Actor(), ModerationActions.StaffMessage, AuditTargetKinds.User, staffTarget, null, new { message_id = stored.ID });
				}
			}

			string messageID = stored.ID.ToString(CultureInfo.InvariantCulture);
			Message message = new Message
			{
				Id = messageID,
				ChannelId = ConversationIDOf(stored, author),
				Type = request.Type,
				Author = RealtimeMembers.Of(author, authorData.m_strDisplayName, null, authorData.m_NameTag),
				Content = content,
				Mentions = ChatMentions.OrNull(mentions),
				CreatedAt = stored.CreatedAt
			};
			await deliver(message);

			if (kind == "channel" || kind == "lobby")
			{
				ChatTranslator.Fire(stored, translationAudience);
			}

			if (kind == "channel" && mentions.Length > 0)
			{
				await NotifyMentionedAsync(author, targetID, message, mentions);
			}

			if (kind == "channel" && Program.g_Discord != null)
			{
				RealtimeOut.Fire(Program.g_Discord.SendNetworkRoomChat((int)targetID, author, authorData.m_strDisplayName, content));
			}

			return Result.Success(new SendMessageData { MessageId = messageID });
		}

		// MentionCreate for the mentioned users outside the channel; the message is already stored and delivered, so a failure loses only the notice
		private async Task NotifyMentionedAsync(Int64 author, Int64 channelID, Message message, long[] mentions)
		{
			try
			{
				// every outsider spends the author's budget; the block read is spent only when someone could be notified
				Dictionary<long, MentionPresence> presence = mentions.Where(id => id != author).Distinct().ToDictionary(id => id, id => MentionNotices.PresenceOf(id, channelID));
				if (presence.Values.All(p => p == MentionPresence.InChannel))
				{
					return;
				}

				HashSet<long> blocked = presence.Values.Any(p => p == MentionPresence.Outside) ? (await BlockedEitherWayOfAsync(author)).ToHashSet() : new HashSet<long>();
				long[] recipients = MentionNotices.Recipients(author, channelID, mentions, id => presence.GetValueOrDefault(id, MentionPresence.InChannel), blocked, MentionNotices.Throttle);
				await MentionNotices.SendAsync(message, recipients, RealtimeOut.User);
			}
			catch (Exception ex)
			{
				m_log.LogWarning(ex, "MentionCreate for message {MessageId} failed", message.Id);
			}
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
		private static async Task LeaveChannelOnCloseAsync(UserSession session)
		{
			// a newer connection of the same session took over and stays in the channel
			if (WebSocketManager.GetWebSocketForSession(session) != null)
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

			foreach (UserSession remaining in WebSocketManager.GetAllDataFromUser(leaving.m_UserID))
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
		private static async Task AnnounceChannelStatusAsync(Int64 userID)
		{
			foreach (UserSession session in WebSocketManager.GetAllDataFromUser(userID))
			{
				if (session.networkRoomID < 0 || RealtimeAudience.ConnectionOf(session) == null)
				{
					continue;
				}

				await RealtimeOut.Group(RealtimeGroups.Channel(session.networkRoomID)).MemberUpdate(new MemberUpdateEvent { Member = RealtimeMembers.Of(session) });
			}
		}

		private static async Task AnnounceChannelVisibilityAsync(Int64 userID, bool visible)
		{
			List<string> own = new();
			foreach (UserSession session in WebSocketManager.GetAllDataFromUser(userID))
			{
				string? connectionID = RealtimeAudience.ConnectionOf(session);
				if (connectionID != null)
				{
					own.Add(connectionID);
				}
			}

			foreach (UserSession session in WebSocketManager.GetAllDataFromUser(userID))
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

		private enum DirectAccess { Denied, UnknownUser, Friend, Staff, Reply }

		// Mutual friends without a block, staff holding chat.message_anyone to anyone, and a user answering staff who wrote to them
		private async Task<DirectAccess> DirectAccessAsync(Int64 author, Int64 recipient)
		{
			Int64 low = Math.Min(author, recipient);
			Int64 high = Math.Max(author, recipient);
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();

			bool friends = await db.Friendships.AnyAsync(f => f.UserIdLow == low && f.UserIdHigh == high);
			bool blocked = await db.Blocks.AnyAsync(b => (b.UserId == author && b.BlockedUserId == recipient) || (b.UserId == recipient && b.BlockedUserId == author));
			if (friends && !blocked)
			{
				return DirectAccess.Friend;
			}

			if (await RequirePermissionAsync(Permissions.ChatMessageAnyone) == null)
			{
				return await Database.Users.Exists(db, recipient) ? DirectAccess.Staff : DirectAccess.UnknownUser;
			}

			// the user answers staff for as long as the conversation holds a stored message from them
			if (!blocked && StaffRoles.HasPermission(recipient, Permissions.ChatMessageAnyone) && await Database.Chat.HasDirectMessage(db, recipient, author))
			{
				return DirectAccess.Reply;
			}
			return DirectAccess.Denied;
		}

		// Users blocked either way with the author, read from the database so a block made through any copy counts on every copy
		private async Task<long[]> BlockedEitherWayOfAsync(Int64 author)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return (await BlockedEitherWayAsync(db, author)).ToArray();
		}

		// Connections of the given sessions whose user blocked the author or was blocked by them, exact for one copy only
		private static List<string> BlockedConnections(Int64 author, IEnumerable<UserSession> sessions)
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
		internal static Failure? RoomRefusal(RoomCatalogEntry? room, Int64 author, SharedUserData authorData, long now)
		{
			if (room == null || (!room.Locked && room.SlowModeS == 0) || Permissions.AnyNeedsTwoFactor(StaffRoles.PermissionsOf(author)))
			{
				return null;
			}
			if (room.Locked)
			{
				return Result.Fail(ErrorCodes.ChatRoomLocked);
			}
			return RoomSlowMode.Rooms.TryConsume(authorData, room.ID, room.SlowModeS, now, out long retryAfterMs)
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
