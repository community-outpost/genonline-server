using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests
{
	// The friend and block rules as the database keeps them, for players who are offline
	public class SocialServiceTests
	{
		// ids no other test puts online
		private static long s_nextID = 9_500_000;

		private static async Task<long> AddUser(ProbeDatabase probe, string name)
		{
			await using AppDbContext db = probe.Open();
			User user = new User { ID = Interlocked.Increment(ref s_nextID), Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
			db.Users.Add(user);
			await db.SaveChangesAsync();
			return user.ID;
		}

		private static async Task<(int Friendships, int Requests, int Blocks)> Rows(ProbeDatabase probe)
		{
			await using AppDbContext db = probe.Open();
			return (await db.Friendships.CountAsync(), await db.FriendRequests.CountAsync(), await db.Blocks.CountAsync());
		}

		[ProbeTheory]
		[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
		public async Task RequestsAreAcceptedDeclinedWithdrawnAndCrossed(string provider)
		{
			await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
			if (probe == null) return;
			SocialService social = Social(probe);
			long me = await AddUser(probe, "Asker");
			long other = await AddUser(probe, "Asked");

			Assert.Equal(ErrorCodes.InvalidArgument, (await social.SendFriendRequestAsync(me, me)).Code);
			Assert.Equal(ErrorCodes.NotFound, (await social.SendFriendRequestAsync(me, 1)).Code);
			Assert.Equal(ErrorCodes.NotFound, (await social.AcceptFriendRequestAsync(me, other)).Code);

			// a repeated request keeps one row; the target declines, then the sender withdraws a second one
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.Equal((0, 1, 0), await Rows(probe));
			Assert.True((await social.DeleteFriendRequestAsync(other, me)).Ok);
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.DeleteFriendRequestAsync(me, other)).Ok);
			Assert.Equal((0, 0, 0), await Rows(probe));
			Assert.Equal(ErrorCodes.NotFound, (await social.DeleteFriendRequestAsync(me, other)).Code);

			// a crossed request is an acceptance
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.SendFriendRequestAsync(other, me)).Ok);
			Assert.Equal((1, 0, 0), await Rows(probe));

			Assert.True((await social.RemoveFriendAsync(other, me)).Ok);
			Assert.Equal((0, 0, 0), await Rows(probe));
			Assert.Equal(ErrorCodes.NotFound, (await social.RemoveFriendAsync(me, other)).Code);
		}

		[ProbeTheory]
		[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
		public async Task ABlockEndsTheFriendshipAndRefusesRequestsUntilLifted(string provider)
		{
			await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
			if (probe == null) return;
			SocialService social = Social(probe);
			long me = await AddUser(probe, "Blocker");
			long other = await AddUser(probe, "Blocked");
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.AcceptFriendRequestAsync(other, me)).Ok);

			Assert.True((await social.BlockAsync(me, other)).Ok);
			Assert.True((await social.BlockAsync(me, other)).Ok);
			Assert.Equal((0, 0, 1), await Rows(probe));
			Assert.Equal(ErrorCodes.SocialBlocked, (await social.SendFriendRequestAsync(other, me)).Code);

			// asking for a friendship lifts the caller's own block
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.Equal((0, 1, 0), await Rows(probe));

			// a block drops the pending request too
			Assert.True((await social.BlockAsync(other, me)).Ok);
			Assert.Equal((0, 0, 1), await Rows(probe));
			Assert.True((await social.UnblockAsync(other, me)).Ok);
			Assert.True((await social.UnblockAsync(other, me)).Ok);
			Assert.Equal((0, 0, 0), await Rows(probe));
		}

		internal static SocialService Social(ProbeDatabase probe) => new(new ProbeFactory(probe), ProbeServices.Cards, ProbeServices.StaffRoleMap, new SocialRepository(), ProbeServices.UserRows, new Names.DisplayNameRepository(), ProbeServices.Sessions, ProbeServices.SocialSets, ProbeServices.Presence, new GenOnlineService.Realtime.RealtimeSocialNotices(ProbeServices.Cards, ProbeServices.Sessions, ProbeServices.SocialSets, ProbeServices.Presence));
	}
}
