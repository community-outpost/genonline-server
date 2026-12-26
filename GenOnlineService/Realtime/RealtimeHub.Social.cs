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

using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
	// Friends snapshot and presence; friend and block changes are REST (SocialActions)
	public sealed partial class RealtimeHub
	{
		private partial async Task SendFriendsSnapshotAsync(UserSession session)
		{
			SocialLists lists;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				lists = await SocialActions.ListsAsync(db, session.m_UserID);
			}

			FriendsEvent snapshot = new FriendsEvent { Friends = lists.Friends, Incoming = lists.Incoming, Outgoing = lists.Outgoing, Blocked = lists.Blocked };
			foreach (FriendsEvent part in SnapshotChunks.Split(snapshot, SnapshotChunks.Wanted(session)))
			{
				await Clients.Caller.Friends(part);
			}
		}

		private partial Task OnConnectionOpenedAsync(UserSession session)
		{
			PublishPresence(session.m_UserID);
			return Task.CompletedTask;
		}

		private partial Task OnConnectionClosedAsync(UserSession session) => LeaveChannelOnCloseAsync(session);

		public async Task<Result<Empty>> SetPresenceStatus(SetPresenceStatusRequest request)
		{
			SharedUserData? user = m_sessions.GetSharedDataForUser(Session.m_UserID);
			if (user == null || !RealtimePresence.TryParseStatus(request.Status, out PresenceStatus status))
			{
				return Result.Invalid("status");
			}

			PresenceStatus previous = user.PresenceStatus;
			user.PresenceStatus = status;
			switch (ChannelChangeOf(previous, status))
			{
				case ChannelChange.Visibility:
					await AnnounceChannelVisibilityAsync(user.m_UserID, visible: status != PresenceStatus.Invisible);
					break;
				case ChannelChange.Status:
					await AnnounceChannelStatusAsync(user.m_UserID);
					break;
			}
			PublishPresence(user.m_UserID);
			return Result.Success();
		}

		// Each change writes a row and fans out to everyone who sees the player
		internal static readonly ChatRateLimiter UndercoverLimiter = new(5, 60_000);

		// Saved first, so a failed save changes nothing; then everyone who sees the player gets the member without or with the tags
		public async Task<Result<UndercoverState>> SetUndercover(SetUndercoverRequest request)
		{
			SharedUserData? user = m_sessions.GetSharedDataForUser(Session.m_UserID);
			if (user != null && !UndercoverLimiter.TryConsume(user, out long retryAfterMs))
			{
				return Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs });
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(Context.ConnectionAborted);
			if (!await Database.Users.SetUndercover(db, Session.m_UserID, request.Enabled))
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.ServiceUnavailable);
			}

			UndercoverDirectory.Set(Session.m_UserID, request.Enabled);
			RealtimeNames.RefreshMember(Session.m_UserID);
			return Result.Success(new UndercoverState { Enabled = request.Enabled });
		}

		public enum ChannelChange { None, Visibility, Status }

		// Becoming or leaving invisible removes or adds the member, any other change of a visible status updates it
		internal static ChannelChange ChannelChangeOf(PresenceStatus previous, PresenceStatus status) =>
			(previous == PresenceStatus.Invisible) != (status == PresenceStatus.Invisible) ? ChannelChange.Visibility
			: previous != status && status != PresenceStatus.Invisible ? ChannelChange.Status
			: ChannelChange.None;

		internal static void PublishPresence(Int64 userID)
		{
			FriendPresenceEvent presence = RealtimePresence.Of(userID);
			IReadOnlyCollection<Int64> friends = FriendsToTell(userID);
			if (friends.Count > 0)
			{
				RealtimeOut.Fire(RealtimeOut.Users(friends).FriendPresence(presence));
			}
		}

		// The user's own cache when they are online, which reaches friends on every copy, otherwise every user on this copy who lists them as a friend
		private static IReadOnlyCollection<Int64> FriendsToTell(Int64 userID)
		{
			if (SocialState.Of(userID) != null)
			{
				return SocialState.Snapshot(userID, c => c.Friends);
			}

			return RealtimeAudience.AllSessions().Select(s => s.m_UserID).Distinct().Where(id => SocialState.HasFriend(id, userID)).ToArray();
		}
	}
}
