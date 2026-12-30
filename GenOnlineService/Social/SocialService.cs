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
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// The friend and block lists of one user, members only for users that still exist
	public sealed record SocialLists(IReadOnlyList<FriendMember> Friends, IReadOnlyList<Member> Incoming, IReadOnlyList<Member> Outgoing, IReadOnlyList<Member> Blocked);

	// The friends page: the lists, the stored name of everyone in them and when each request was sent
	public sealed record FriendsOverview(SocialLists Lists, Dictionary<long, (string Name, int Tag)> Names, Dictionary<long, DateTime> IncomingAt, Dictionary<long, DateTime> OutgoingAt);

	// The blocked players page: the lists, the stored name of each blocked player and when they were blocked
	public sealed record BlockedOverview(SocialLists Lists, Dictionary<long, (string Name, int Tag)> Names, Dictionary<long, DateTime> BlockedAt);

	// Friends, friend requests and blocks. Tells the players it changes through the realtime senders, which stay static until phase 11
	public sealed class SocialService
	{
		public const int FriendsLimit = 200;

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly SocialRepository m_social;
		private readonly UserRepository m_users;
		private readonly Names.DisplayNameRepository m_names;
		private readonly SessionRegistry m_sessions;

		public SocialService(IDbContextFactory<AppDbContext> dbFactory, SocialRepository social, UserRepository users, Names.DisplayNameRepository names, SessionRegistry sessions)
		{
			m_dbFactory = dbFactory;
			m_social = social;
			m_users = users;
			m_names = names;
			m_sessions = sessions;
		}

		// The cached sets of a user online on this copy, the database for anyone else
		private async Task<long[]> FriendsOf(AppDbContext db, Int64 userID) => SocialState.Of(userID) != null ? SocialState.Snapshot(userID, c => c.Friends) : (await m_social.GetFriends(db, userID)).ToArray();
		private async Task<long[]> IncomingOf(AppDbContext db, Int64 userID) => SocialState.Of(userID) != null ? SocialState.Snapshot(userID, c => c.PendingRequests) : (await m_social.GetPendingFriendsRequests(db, userID)).ToArray();
		private async Task<long[]> BlockedOf(AppDbContext db, Int64 userID) => SocialState.Of(userID) != null ? SocialState.Snapshot(userID, c => c.Blocked) : (await m_social.GetBlocked(db, userID)).ToArray();

		// Friend, request and block decisions read the database, so a change made through another copy counts at once
		private Task<bool> HasFriendAsync(AppDbContext db, Int64 userID, Int64 otherID) => m_social.AreFriends(db, userID, otherID);
		private Task<bool> HasIncomingAsync(AppDbContext db, Int64 userID, Int64 fromID) => m_social.HasFriendRequest(db, fromID, userID);
		private Task<bool> HasBlockedAsync(AppDbContext db, Int64 userID, Int64 otherID) => m_social.IsBlocked(db, userID, otherID);

		public async Task<SocialLists> ListsAsync(Int64 me)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await ListsAsync(db, me);
		}

		public async Task<FriendsOverview> FriendsOverviewAsync(Int64 me)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			SocialLists lists = await ListsAsync(db, me);
			// the friends of the Friends event carry no tag
			List<long> everyone = lists.Friends.Select(f => f.Id).Concat(lists.Incoming.Select(m => m.Id)).Concat(lists.Outgoing.Select(m => m.Id)).Distinct().ToList();
			Dictionary<long, (string Name, int Tag)> names = await m_names.GetBulk(db, everyone);
			List<FriendRequest> requests = await m_social.RequestsOf(db, me);
			return new FriendsOverview(lists, names,
				requests.Where(r => r.ToUserId == me).ToDictionary(r => r.FromUserId, r => r.CreatedAt),
				requests.Where(r => r.FromUserId == me).ToDictionary(r => r.ToUserId, r => r.CreatedAt));
		}

		public async Task<BlockedOverview> BlockedOverviewAsync(Int64 me)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			SocialLists lists = await ListsAsync(db, me);
			Dictionary<long, (string Name, int Tag)> names = await m_names.GetBulk(db, lists.Blocked.Select(m => m.Id).ToList());
			return new BlockedOverview(lists, names, await m_social.BlockedAtOf(db, me));
		}

		public async Task<int> IncomingRequestCountAsync(Int64 me)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_social.IncomingRequestCount(db, me);
		}

		// The player a form's text names, null for nobody
		public async Task<long?> FindPlayerAsync(string? text)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await SocialPlayers.FindAsync(db, text);
		}

		private async Task<SocialLists> ListsAsync(AppDbContext db, Int64 me)
		{
			long[] friends = await FriendsOf(db, me);
			long[] incoming = await IncomingOf(db, me);
			long[] blocked = await BlockedOf(db, me);
			HashSet<long> outgoing = await m_social.GetOutgoingFriendRequests(db, me);
			List<long> everyone = friends.Concat(incoming).Concat(blocked).Concat(outgoing).Distinct().ToList();
			Dictionary<long, (string Name, int Tag)> names = await m_names.GetBulk(db, everyone);

			// online users show their live name, users without a row no longer exist and are left out
			Member? MemberOf(long userID)
			{
				SharedUserData? online = m_sessions.GetSharedDataForUser(userID);
				if (online != null)
				{
					return RealtimeMembers.Of(userID, online.m_strDisplayName, null, online.m_NameTag);
				}
				return names.TryGetValue(userID, out (string Name, int Tag) stored) ? RealtimeMembers.Of(userID, stored.Name, null, stored.Tag) : null;
			}

			List<FriendMember> friendList = new();
			foreach (long friendID in friends)
			{
				Member? member = MemberOf(friendID);
				if (member == null)
				{
					continue;
				}

				FriendPresenceEvent presence = RealtimePresence.Of(friendID);
				friendList.Add(new FriendMember { Id = member.Id, Name = member.Name, Tag = member.Tag, Badges = member.Badges, Online = presence.Online, Activity = presence.Activity, ChannelId = presence.ChannelId, Status = presence.Status, Clan = member.Clan });
			}

			return new SocialLists(
				friendList,
				incoming.Select(MemberOf).OfType<Member>().ToArray(),
				outgoing.Select(MemberOf).OfType<Member>().ToArray(),
				blocked.Select(MemberOf).OfType<Member>().ToArray());
		}

		public async Task<Result<Empty>> SendFriendRequestAsync(Int64 me, Int64 target)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Failure? invalid = await CheckTargetAsync(db, me, target);
			if (invalid != null)
			{
				return invalid.Value;
			}

			if (await HasFriendAsync(db, me, target))
			{
				return Result.Success();
			}

			if (await HasBlockedAsync(db, target, me))
			{
				return Result.Fail(ErrorCodes.SocialBlocked);
			}

			if (await FriendCountAsync(db, me) >= FriendsLimit)
			{
				return Result.Fail(ErrorCodes.SocialFriendListFull, new { Max = FriendsLimit });
			}

			// asking for a friendship lifts the caller's own block
			if (await HasBlockedAsync(db, me, target))
			{
				await m_social.RemoveBlock(db, me, target);
				await RealtimeBlocks.ChangedAsync(me, target, false);
			}

			// a crossed request means both want the friendship
			if (await HasIncomingAsync(db, me, target))
			{
				return await AcceptAsync(db, me, target);
			}

			if (await m_social.HasFriendRequest(db, me, target))
			{
				return Result.Success();
			}

			await m_social.AddPendingFriendRequest(db, me, target);
			SocialState.Update(target, c => c.PendingRequests.Add(me));
			await RealtimeBlocks.SocialChangedAsync(me, target);
			await RealtimeOut.User(target).FriendRequestReceived(new FriendRequestReceivedEvent { From = RealtimeMembers.Of(me) });
			return Result.Success();
		}

		public async Task<Result<Empty>> AcceptFriendRequestAsync(Int64 me, Int64 target)
		{
			if (target == me)
			{
				return Result.Invalid("user_id");
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await HasIncomingAsync(db, me, target))
			{
				return Result.NotFound("friend_request");
			}
			return await AcceptAsync(db, me, target);
		}

		public async Task<Result<Empty>> DeleteFriendRequestAsync(Int64 me, Int64 target)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (await HasIncomingAsync(db, me, target))
			{
				await m_social.RemoveFriendRequest(db, target, me);
				SocialState.Update(me, c => c.PendingRequests.Remove(target));
				await RealtimeBlocks.SocialChangedAsync(me, target);
				return Result.Success();
			}

			if (await m_social.HasFriendRequest(db, me, target))
			{
				await m_social.RemoveFriendRequest(db, me, target);
				SocialState.Update(target, c => c.PendingRequests.Remove(me));
				await RealtimeBlocks.SocialChangedAsync(me, target);
				return Result.Success();
			}

			return Result.NotFound("friend_request");
		}

		public async Task<Result<Empty>> RemoveFriendAsync(Int64 me, Int64 target)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await HasFriendAsync(db, me, target))
			{
				return Result.NotFound("friend");
			}

			await EndFriendshipAsync(db, me, target);
			return Result.Success();
		}

		public async Task<Result<Empty>> BlockAsync(Int64 me, Int64 target)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Failure? invalid = await CheckTargetAsync(db, me, target);
			if (invalid != null)
			{
				return invalid.Value;
			}

			// staff holding social.unblockable cannot be blocked
			if (StaffRoles.HasPermission(target, Permissions.SocialUnblockable))
			{
				return Result.Forbidden(Permissions.SocialUnblockable);
			}

			if (await HasBlockedAsync(db, me, target))
			{
				// a repeat publishes again, so a copy that missed the first message catches up
				await RealtimeBlocks.ChangedAsync(me, target, true);
				return Result.Success();
			}

			// the database decides, a friendship made through another copy ends too
			if ((await m_social.GetFriends(db, me)).Contains(target))
			{
				await EndFriendshipAsync(db, me, target);
			}

			await m_social.RemovePendingFriendRequest(db, me, target);
			SocialState.Update(me, c => c.PendingRequests.Remove(target));
			SocialState.Update(target, c => c.PendingRequests.Remove(me));

			await m_social.AddBlock(db, me, target);
			await RealtimeBlocks.ChangedAsync(me, target, true);
			return Result.Success();
		}

		public async Task<Result<Empty>> UnblockAsync(Int64 me, Int64 target)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await HasBlockedAsync(db, me, target))
			{
				await RealtimeBlocks.ChangedAsync(me, target, false);
				return Result.Success();
			}

			await m_social.RemoveBlock(db, me, target);
			await RealtimeBlocks.ChangedAsync(me, target, false);
			return Result.Success();
		}

		private async Task<Failure?> CheckTargetAsync(AppDbContext db, Int64 me, Int64 target)
		{
			if (target <= 0 || target == me)
			{
				return Result.Invalid("user_id");
			}
			if (!await m_users.Exists(db, target))
			{
				return Result.NotFound("user");
			}
			return null;
		}

		private async Task<int> FriendCountAsync(AppDbContext db, Int64 userID)
		{
			// the stored count, a friendship made through another copy counts toward the limit at once
			return await m_social.CountFriends(db, userID);
		}

		private async Task<Result<Empty>> AcceptAsync(AppDbContext db, Int64 me, Int64 target)
		{
			// a friendship adds an entry to both lists, so both need room
			if (await FriendCountAsync(db, me) >= FriendsLimit || await FriendCountAsync(db, target) >= FriendsLimit)
			{
				return Result.Fail(ErrorCodes.SocialFriendListFull, new { Max = FriendsLimit });
			}

			await m_social.RemovePendingFriendRequest(db, me, target);
			await m_social.CreateFriendship(db, me, target);
			SocialState.Update(me, c => { c.PendingRequests.Remove(target); c.Friends.Add(target); });
			SocialState.Update(target, c => { c.PendingRequests.Remove(me); c.Friends.Add(me); });
			await RealtimeBlocks.SocialChangedAsync(me, target);

			await RealtimeOut.User(target).FriendRequestAccepted(new FriendRequestAcceptedEvent { By = RealtimeMembers.Of(me) });
			await RealtimeOut.User(target).FriendPresence(RealtimePresence.Of(me));
			await RealtimeOut.User(me).FriendPresence(RealtimePresence.Of(target));
			return Result.Success();
		}

		private async Task EndFriendshipAsync(AppDbContext db, Int64 me, Int64 target)
		{
			await m_social.RemoveFriendship(db, me, target);
			SocialState.Update(me, c => c.Friends.Remove(target));
			SocialState.Update(target, c => c.Friends.Remove(me));
			await RealtimeBlocks.SocialChangedAsync(me, target);

			await RealtimeOut.User(me).FriendRemoved(new UserIdEvent { UserId = target });
			await RealtimeOut.User(target).FriendRemoved(new UserIdEvent { UserId = me });
		}
	}

	public static class SocialWiring
	{
		public static IServiceCollection AddSocial(this IServiceCollection services) => services
			.AddSingleton<SocialRepository>()
			.AddSingleton<SocialService>();
	}
}
