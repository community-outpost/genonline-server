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

using GenOnlineService.TextRules;
using System.Collections.Concurrent;

namespace GenOnlineService.Rules
{
	// Tells the automated rules that the text rules blocked or flagged a text, after the text is decided, with the kind and the word
	// counts but never the text. The rules decide about the player from there, for example a mute after several blocked lines.
	public sealed class RuleTextEvents(RuleEvents events)
	{
		public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(10);

		private const int PruneAbove = 10000;

		// shortcut: counted on this copy only, so a player who moves to another copy starts again from none; a table of text events would count across copies
		private readonly ConcurrentDictionary<(Int64 UserID, string Kind, string Trigger), Queue<DateTime>> m_recent = new();

		public void Raise(string kind, TextRuleDecision decision, TextRuleFacts facts, Int64 userID)
		{
			if (userID <= 0 || decision.Outcome == TextOutcomes.Allow)
			{
				return;
			}
			string trigger = decision.Outcome == TextOutcomes.Block ? RuleTriggers.TextBlocked : RuleTriggers.TextFlagged;
			int recent = Count(userID, kind, trigger, DateTime.UtcNow);
			var fields = new List<(string, object?)> { (RuleEventFields.TextKind, kind), (RuleEventFields.TextRecent, recent) };
			fields.AddRange(TextWordClasses.All.Select(c => (RuleEventFields.TextWords(c), (object?)TextWordClasses.CountOf(facts, c))));
			events.Raise(RuleEvent.Of(trigger, userID, null, fields.ToArray()));
		}

		public int Count(Int64 userID, string kind, string trigger, DateTime now)
		{
			if (m_recent.Count > PruneAbove)
			{
				foreach (var entry in m_recent)
				{
					lock (entry.Value)
					{
						if (entry.Value.Count == 0 || entry.Value.Last() <= now - RecentWindow)
						{
							m_recent.TryRemove(entry.Key, out _);
						}
					}
				}
			}
			Queue<DateTime> times = m_recent.GetOrAdd((userID, kind, trigger), _ => new Queue<DateTime>());
			lock (times)
			{
				while (times.Count > 0 && times.Peek() <= now - RecentWindow)
				{
					times.Dequeue();
				}
				times.Enqueue(now);
				return times.Count;
			}
		}
	}
}
