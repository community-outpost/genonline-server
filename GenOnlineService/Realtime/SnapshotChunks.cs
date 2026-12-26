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
	// A snapshot list has no size limit, and a client drops a record above 64 KB. A snapshot therefore goes out as parts
	// that each hold a bounded number of entries, and the client joins them.
	internal static class SnapshotChunks
	{
		// A client sends this header with the value 1 at connect when it joins the parts of a snapshot.
		public const string Header = "X-GenOnline-Chunked-Snapshots";

		// One part holds entries up to this cost. A member costs 1 and stays below 200 bytes.
		public const int Budget = 100;
		public const int MemberCost = 1;
		// A conversation carries its last message and two members.
		public const int ConversationCost = 3;
		// A group carries up to 100 members.
		public const int GroupCost = 30;
		public const int InviteCost = 2;

		public static bool Wanted(string? header) => header == "1";
		public static bool Wanted(UserSession session) => RealtimeOut.Sessions.GetWebSocketForSession(session)?.JoinsSnapshotParts ?? false;

		// The range of every list in each part, in list order. There is always one part, and an entry that costs more than the budget goes out alone.
		public static List<Range[]> Plan(int budget, params (int Count, int Weight)[] lists)
		{
			List<Range[]> parts = new();
			int[] sent = new int[lists.Length];
			int list = 0;
			do
			{
				Range[] part = sent.Select(start => start..start).ToArray();
				int left = budget;
				while (list < lists.Length)
				{
					int remaining = lists[list].Count - sent[list];
					if (remaining == 0)
					{
						list++;
						continue;
					}

					int take = Math.Min(remaining, left / lists[list].Weight);
					if (take == 0 && left == budget)
					{
						take = 1;
					}
					if (take == 0)
					{
						break;
					}

					part[list] = sent[list]..(sent[list] + take);
					sent[list] += take;
					left -= take * lists[list].Weight;
				}
				parts.Add(part);
			}
			while (list < lists.Length);
			return parts;
		}

		// A client that does not join parts gets the whole snapshot in one event.
		public static IReadOnlyList<FriendsEvent> Split(FriendsEvent e, bool parts)
		{
			if (!parts)
			{
				return [e];
			}
			List<Range[]> plan = Plan(Budget, (e.Friends.Count, MemberCost), (e.Incoming.Count, MemberCost), (e.Outgoing.Count, MemberCost), (e.Blocked.Count, MemberCost));
			return plan.Select((r, i) => new FriendsEvent { Friends = Slice(e.Friends, r[0]), Incoming = Slice(e.Incoming, r[1]), Outgoing = Slice(e.Outgoing, r[2]), Blocked = Slice(e.Blocked, r[3]), Part = i, More = i < plan.Count - 1 }).ToArray();
		}

		public static IReadOnlyList<ConversationsEvent> Split(ConversationsEvent e, bool parts)
		{
			if (!parts)
			{
				return [e];
			}
			List<Range[]> plan = Plan(Budget, (e.Conversations.Count, ConversationCost), (e.Groups.Count, GroupCost), (e.Invites.Count, InviteCost));
			return plan.Select((r, i) => new ConversationsEvent { Conversations = Slice(e.Conversations, r[0]), Groups = Slice(e.Groups, r[1]), Invites = Slice(e.Invites, r[2]), Part = i, More = i < plan.Count - 1 }).ToArray();
		}

		public static IReadOnlyList<ChannelMembersEvent> Split(ChannelMembersEvent e, bool parts)
		{
			if (!parts)
			{
				return [e];
			}
			List<Range[]> plan = Plan(Budget, (e.Members.Count, MemberCost));
			return plan.Select((r, i) => new ChannelMembersEvent { ChannelId = e.ChannelId, Members = Slice(e.Members, r[0]), Part = i, More = i < plan.Count - 1 }).ToArray();
		}

		private static IReadOnlyList<T> Slice<T>(IReadOnlyList<T> list, Range range) => list.Take(range).ToArray();
	}
}
