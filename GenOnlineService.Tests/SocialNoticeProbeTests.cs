using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// What both players hear of a friend request, a friendship and a block, and what their cached lists hold afterwards
[Collection(AdminAreaCollection.Name)]
public class SocialNoticeProbeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task BothPlayersHearOfWhatChangedAndNobodyOfARefusal(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long me, other;
		await using (AppDbContext db = probe.Open())
		{
			// ids no other test puts online
			me = 9_600_001;
			other = 9_600_002;
			foreach ((long id, string name) in new[] { (me, "Asker"), (other, "Asked") })
			{
				db.Users.Add(new User { ID = id, Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
			}
			await db.SaveChangesAsync();
		}

		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		using IDisposable first = AgreementGateTests.Connected(me, "Asker"), second = AgreementGateTests.Connected(other, "Asked");
		try
		{
			SocialService social = SocialServiceTests.Social(probe);
			string Heard()
			{
				string heard = String.Join(" ", sent.Select(s => $"{(s.Group == RealtimeGroups.User(me) ? "me" : s.Group == RealtimeGroups.User(other) ? "other" : s.Group)}:{s.Method}:{About(s.Event)}"));
				sent.Clear();
				return heard;
			}
			string About(object? told) => Who(told switch
			{
				FriendRequestReceivedEvent e => e.From.Id,
				FriendRequestAcceptedEvent e => e.By.Id,
				FriendPresenceEvent e => e.UserId,
				UserIdEvent e => e.UserId,
				_ => -1
			});
			string Who(long id) => id == me ? "me" : id == other ? "other" : "?";
			(int, int, int) Lists(long user) => (ProbeServices.SocialSets.Snapshot(user, c => c.Friends).Length, ProbeServices.SocialSets.Snapshot(user, c => c.PendingRequests).Length, ProbeServices.SocialSets.Snapshot(user, c => c.Blocked).Length);

			Assert.False((await social.AcceptFriendRequestAsync(me, other)).Ok);
			Assert.False((await social.RemoveFriendAsync(me, other)).Ok);
			Assert.False((await social.DeleteFriendRequestAsync(me, other)).Ok);
			Assert.False((await social.BlockAsync(me, me)).Ok);
			Assert.Equal("", Heard());

			// a request reaches its target once, and withdrawing or declining it is silent
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.Equal("other:FriendRequestReceived:me", Heard());
			Assert.Equal(((0, 0, 0), (0, 1, 0)), (Lists(me), Lists(other)));
			Assert.True((await social.DeleteFriendRequestAsync(me, other)).Ok);
			Assert.Equal(((0, 0, 0), (0, 0, 0)), (Lists(me), Lists(other)));
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			sent.Clear();
			Assert.True((await social.DeleteFriendRequestAsync(other, me)).Ok);
			Assert.Equal("", Heard());
			Assert.Equal(((0, 0, 0), (0, 0, 0)), (Lists(me), Lists(other)));

			// the asker hears of the acceptance, then both see each other online
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			sent.Clear();
			Assert.True((await social.AcceptFriendRequestAsync(other, me)).Ok);
			Assert.Equal("me:FriendRequestAccepted:other me:FriendPresence:other other:FriendPresence:me", Heard());
			Assert.Equal(((1, 0, 0), (1, 0, 0)), (Lists(me), Lists(other)));

			// a block ends the friendship and is not told itself
			Assert.True((await social.BlockAsync(me, other)).Ok);
			Assert.Equal("me:FriendRemoved:other other:FriendRemoved:me", Heard());
			Assert.Equal(((0, 0, 1), (0, 0, 0)), (Lists(me), Lists(other)));
			Assert.Equal(ErrorCodes.SocialBlocked, (await social.SendFriendRequestAsync(other, me)).Code);
			Assert.Equal("", Heard());
			Assert.True((await social.UnblockAsync(me, other)).Ok);
			Assert.Equal((0, 0, 0), Lists(me));

			// a block drops the waiting request from the cached list too
			Assert.True((await social.SendFriendRequestAsync(me, other)).Ok);
			Assert.True((await social.BlockAsync(other, me)).Ok);
			Assert.Equal("other:FriendRequestReceived:me", Heard());
			Assert.Equal(((0, 0, 0), (0, 0, 1)), (Lists(me), Lists(other)));
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}
	}
}
