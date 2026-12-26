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

using Database;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// The stored messages and read markers
[Collection(AdminAreaCollection.Name)]
public class ChatRepositoryTests
{
	private readonly ChatRepository m_chat = new();

	private static string[] Texts(ChatPage page) => page.Messages.Select(m => m.Content).ToArray();

	private static Task<long> User(AppDbContext db, string name, int tag) => LiveControlsRoomProbeTests.AddUser(db, name, tag);

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AHistoryPageIsTheNewestLinesOldestFirst(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long ann = await User(db, "Ann", 3001);
		long bob = await User(db, "Bob", 3002);

		List<long> ids = [];
		foreach ((long sender, string text) in new[] { (ann, "one"), (bob, "two"), (ann, "three"), (bob, "four") })
		{
			ids.Add((await m_chat.InsertChannelMessage(db, 1, sender, "chat", text)).ID);
		}
		await m_chat.InsertChannelMessage(db, 2, ann, "chat", "elsewhere");

		ChatPage newest = await m_chat.GetChannelHistory(db, 1, null, 2);
		Assert.Equal((true, "three four"), (newest.HasMore, String.Join(' ', Texts(newest))));
		ChatPage older = await m_chat.GetChannelHistory(db, 1, ids[2], 2);
		Assert.Equal((false, "one two"), (older.HasMore, String.Join(' ', Texts(older))));
		Assert.Equal(["one", "three"], Texts(await m_chat.GetChannelHistory(db, 1, null, 50, [bob])));
		Assert.Equal(["four"], Texts(await m_chat.GetChannelHistory(db, 1, null, 0)));

		// a lobby id is used again, so its history starts with the lobby
		long old = (await m_chat.InsertLobbyMessage(db, 7, null, ann, "chat", "last lobby")).ID;
		await db.ChatMessages.Where(m => m.ID == old).ExecuteUpdateAsync(u => u.SetProperty(m => m.CreatedAt, DateTime.UtcNow.AddHours(-1)));
		await m_chat.InsertLobbyMessage(db, 7, null, bob, "chat", "this lobby");
		Assert.Equal(["this lobby"], Texts(await m_chat.GetLobbyHistory(db, 7, DateTime.UtcNow.AddMinutes(-1), null, 50)));

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => m_chat.InsertChannelMessage(db, 1, ann, "chat", ""));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => m_chat.InsertChannelMessage(db, 1, ann, "chat", new string('a', 513)));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task DirectConversationsCountTheUnreadLinesOfTheOtherSide(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long ann = await User(db, "Ann", 3001);
		long bob = await User(db, "Bob", 3002);
		long cid = await User(db, "Cid", 3003);
		string withBob = Chat.DirectConversationKey(bob);

		Assert.False(await m_chat.MarkConversationRead(db, ann, withBob));
		long first = (await m_chat.InsertDirectMessage(db, bob, ann, "chat", "hi")).ID;
		await m_chat.InsertDirectMessage(db, ann, bob, "chat", "hello");
		long gone = (await m_chat.InsertDirectMessage(db, bob, ann, "chat", "oops")).ID;
		await m_chat.InsertDirectMessage(db, bob, ann, "chat", "how are you");
		await m_chat.InsertDirectMessage(db, ann, cid, "chat", "psst");
		Assert.Equal((false, true), ((await m_chat.TombstoneMessage(db, gone)).AlreadyDeleted, (await m_chat.TombstoneMessage(db, gone)).AlreadyDeleted));

		async Task<string> Listed(long user, Func<long, bool>? include = null, int max = 50) =>
			String.Join(", ", (await m_chat.GetDirectConversations(db, user, max, include)).Select(c => $"{c.OtherUserID}:{c.Unread}:{c.Last.Content}"));
		Assert.Equal($"{cid}:0:psst, {bob}:2:how are you", await Listed(ann));
		Assert.Equal($"{cid}:0:psst", await Listed(ann, max: 1));
		Assert.Equal($"{bob}:2:how are you", await Listed(ann, id => id == bob, 1));
		Assert.Equal(["hi", "hello", "oops", "how are you"], Texts(await m_chat.GetDirectHistory(db, ann, bob, null, 50)));
		Assert.Equal((true, false), (await m_chat.HasDirectMessage(db, ann, cid), await m_chat.HasDirectMessage(db, cid, ann)));

		// a marker only moves forward, and only to a message of its conversation
		Assert.True(await m_chat.SetReadMarker(db, ann, withBob, first));
		Assert.Equal($"{bob}:1:how are you", await Listed(ann, id => id == bob));
		Assert.False(await m_chat.SetReadMarker(db, cid, withBob, first));
		Assert.True(await m_chat.MarkConversationRead(db, ann, withBob));
		Assert.False(await m_chat.MarkConversationRead(db, ann, withBob));
		Assert.False(await m_chat.SetReadMarker(db, ann, withBob, first));
		Assert.Equal($"{bob}:0:how are you", await Listed(ann, id => id == bob));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task GroupConversationsLeaveOutTheHiddenSenders(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long ann = await User(db, "Ann", 3001);
		long bob = await User(db, "Bob", 3002);
		long cid = await User(db, "Cid", 3003);
		long group = (await ProbeServices.GroupChanges.CreateGroup(db, ann, "Crew", [ann, bob, cid])).Group.ID;
		long quiet = (await ProbeServices.GroupChanges.CreateGroup(db, ann, "Quiet", [ann, bob, cid])).Group.ID;

		await m_chat.InsertGroupMessage(db, group, bob, "chat", "one");
		await m_chat.InsertGroupMessage(db, group, ann, "chat", "two", [bob]);
		await m_chat.InsertGroupMessage(db, group, cid, "chat", "three");

		async Task<string> Listed(params long[] hidden) =>
			String.Join(", ", (await m_chat.GetGroupConversations(db, ann, [group, quiet], hidden)).Select(c => $"{c.Unread}:{c.Last?.Content}"));
		Assert.Equal("2:three, 0:", await Listed());
		Assert.Equal("1:two, 0:", await Listed(cid));
		Assert.Equal(["one", "two"], Texts(await m_chat.GetGroupHistory(db, group, null, 50, [cid])));
		Assert.True(await m_chat.MarkConversationRead(db, ann, Chat.GroupConversationKey(group)));
		Assert.Equal("0:three, 0:", await Listed());
	}
}
