using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests
{
	public class FriendConversationsTests
	{
		private static readonly DateTime Since = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void FriendsWithoutConversationGetEmptyOnes()
		{
			Dictionary<long, DateTime> friends = new() { [2] = Since, [3] = Since.AddDays(1), [4] = Since, [5] = Since };
			Dictionary<long, (string Name, int Tag)> names = new() { [2] = ("two", 0), [3] = ("three", 7), [4] = ("four", 0) };

			// 2 already has a conversation, 4 is blocked, 5 no longer exists
			var entries = RealtimeHub.EmptyFriendConversations(ProbeServices.Cards, friends, new HashSet<long> { 2 }, new HashSet<long> { 4 }, names).ToList();

			var entry = Assert.Single(entries);
			Assert.Equal(Since.AddDays(1), entry.Activity);
			Assert.Equal("dm:3", entry.Info.ChannelId);
			Assert.Equal(0, entry.Info.Unread);
			Assert.Null(entry.Info.Last);
			Assert.Equal(Since.AddDays(1), entry.Info.Since);
			Assert.Equal(3, entry.Info.Peer!.Id);
		}

		[Fact]
		public void TheAuthorOfTheNewestDirectMessageIsLookedUpToo()
		{
			const long me = 1;
			Database.DirectConversation[] direct = [new(2, 0, new ChatMessage { SenderID = me }), new(3, 1, new ChatMessage { SenderID = 3 })];

			Assert.Equal([me, 2, 3], RealtimeHub.PeopleOf(direct).Distinct().Order());
		}
	}
}
