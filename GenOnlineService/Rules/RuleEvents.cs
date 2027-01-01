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

using System.Threading.Channels;

namespace GenOnlineService.Rules
{
	// The events waiting for the rules. A hook only queues its event, so a sign-in, a session, a join or a result never
	// waits for the rules or fails because of them. It knows nothing of the runner, so any service can raise events.
	public sealed class RuleEvents(RuleEngine engine)
	{
		public const int QueueLength = 10000;

		// the log category of the runner, as before the queue was a class of its own
		private static readonly ILogger s_log = AppLog.For(typeof(RuleRunner));
		private readonly Channel<RuleEvent> m_queue = Channel.CreateBounded<RuleEvent>(new BoundedChannelOptions(QueueLength) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

		private int m_pending;

		// Called by the hooks. It never throws and never waits for the evaluation.
		public void Raise(RuleEvent ev)
		{
			try
			{
				if (ev.UserID <= 0 || !engine.Current.Has(ev.Trigger))
				{
					return;
				}
				Interlocked.Increment(ref m_pending);
				if (!m_queue.Writer.TryWrite(ev))
				{
					Interlocked.Decrement(ref m_pending);
					s_log.LogWarning("The automated rules queue is full, a {Trigger} event of user {UserId} was dropped", ev.Trigger, ev.UserID);
					return;
				}
			}
			catch (Exception ex)
			{
				s_log.LogError(ex, "Queueing a {Trigger} event for the automated rules failed", ev.Trigger);
			}
		}

		internal async Task DrainAsync(TimeSpan timeout)
		{
			DateTime until = DateTime.UtcNow + timeout;
			while (Volatile.Read(ref m_pending) > 0 && DateTime.UtcNow < until)
			{
				await Task.Delay(10);
			}
		}

		internal IAsyncEnumerable<RuleEvent> ReadAllAsync() => m_queue.Reader.ReadAllAsync();

		// The runner is done with one event it read
		internal void Done() => Interlocked.Decrement(ref m_pending);
	}
}
