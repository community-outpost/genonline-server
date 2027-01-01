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
	public sealed class RealtimeSocialNotices : ISocialNotices
	{
		public async Task RequestSentAsync(long from, long to)
		{
			SocialState.Update(to, c => c.PendingRequests.Add(from));
			await RealtimeBlocks.SocialChangedAsync(from, to);
			await RealtimeOut.User(to).FriendRequestReceived(new FriendRequestReceivedEvent { From = RealtimeMembers.Of(from) });
		}

		public Task RequestRemovedAsync(long from, long to)
		{
			SocialState.Update(to, c => c.PendingRequests.Remove(from));
			return RealtimeBlocks.SocialChangedAsync(from, to);
		}

		public void RequestsDropped(long userID, long otherID)
		{
			SocialState.Update(userID, c => c.PendingRequests.Remove(otherID));
			SocialState.Update(otherID, c => c.PendingRequests.Remove(userID));
		}

		public async Task FriendsAsync(long acceptedBy, long askedBy)
		{
			SocialState.Update(acceptedBy, c => { c.PendingRequests.Remove(askedBy); c.Friends.Add(askedBy); });
			SocialState.Update(askedBy, c => { c.PendingRequests.Remove(acceptedBy); c.Friends.Add(acceptedBy); });
			await RealtimeBlocks.SocialChangedAsync(acceptedBy, askedBy);

			await RealtimeOut.User(askedBy).FriendRequestAccepted(new FriendRequestAcceptedEvent { By = RealtimeMembers.Of(acceptedBy) });
			await RealtimeOut.User(askedBy).FriendPresence(RealtimePresence.Of(acceptedBy));
			await RealtimeOut.User(acceptedBy).FriendPresence(RealtimePresence.Of(askedBy));
		}

		public async Task FriendRemovedAsync(long userID, long otherID)
		{
			SocialState.Update(userID, c => c.Friends.Remove(otherID));
			SocialState.Update(otherID, c => c.Friends.Remove(userID));
			await RealtimeBlocks.SocialChangedAsync(userID, otherID);

			await RealtimeOut.User(userID).FriendRemoved(new UserIdEvent { UserId = otherID });
			await RealtimeOut.User(otherID).FriendRemoved(new UserIdEvent { UserId = userID });
		}

		public Task BlockChangedAsync(long userID, long otherID, bool blocked) => RealtimeBlocks.ChangedAsync(userID, otherID, blocked);
	}
}
