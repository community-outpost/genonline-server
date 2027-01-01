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

using System.Runtime.CompilerServices;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
	internal sealed class ChatRateLimiter
	{
		// Public channel chat
		public static readonly ChatRateLimiter Channel = new(RealtimeHub.ChatRateMessages, RealtimeHub.ChatRateWindowMs);

		// In-game match chat mirrored over REST, 20 lines per 10 s
		public static readonly ChatRateLimiter Match = new(20, 10_000);

		private readonly ConditionalWeakTable<object, Queue<long>> m_windows = new();
		private readonly int m_messages;
		private readonly long m_windowMs;

		public ChatRateLimiter(int messages, long windowMs)
		{
			m_messages = messages;
			m_windowMs = windowMs;
		}

		public bool TryConsume(object user, out long retryAfterMs)
		{
			Queue<long> window = m_windows.GetValue(user, _ => new Queue<long>());
			long now = Environment.TickCount64;

			lock (window)
			{
				while (window.TryPeek(out long sent) && now - sent >= m_windowMs)
				{
					window.Dequeue();
				}

				if (window.Count >= m_messages)
				{
					retryAfterMs = Math.Max(1, m_windowMs - (now - window.Peek()));
					return false;
				}

				window.Enqueue(now);
				retryAfterMs = 0;
				return true;
			}
		}
	}
	// One message per interval in a room with slow mode. The last send lives in memory on the copy of the connection,
	// so a restart lets a player post once at once.
	internal sealed class RoomSlowMode
	{
		public static readonly RoomSlowMode Rooms = new();

		private readonly ConditionalWeakTable<object, Dictionary<long, long>> m_lastSent = new();

		public bool TryConsume(object user, long roomID, int intervalS, out long retryAfterMs) => TryConsume(user, roomID, intervalS, Environment.TickCount64, out retryAfterMs);

		internal bool TryConsume(object user, long roomID, int intervalS, long now, out long retryAfterMs)
		{
			Dictionary<long, long> rooms = m_lastSent.GetValue(user, _ => new Dictionary<long, long>());
			lock (rooms)
			{
				long intervalMs = intervalS * 1000L;
				if (rooms.TryGetValue(roomID, out long sent) && now - sent < intervalMs)
				{
					retryAfterMs = intervalMs - (now - sent);
					return false;
				}
				rooms[roomID] = now;
				retryAfterMs = 0;
				return true;
			}
		}
	}
}
