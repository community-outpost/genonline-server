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
	public static class LinkTransports
	{
		public const string Direct = "direct";
		public const string Relay = "relay";
		public const string Turn = "turn";

		public static bool IsKnown(string? transport) => transport is Direct or Relay or Turn;
	}

	// One measured link as a client reports it
	public sealed record LinkMeasure(long PeerId, int RttMs, double? LossPercent, int? JitterMs, string Transport, bool Connected);
	public sealed record RefereeLinkMeasure(long UserId, LinkMeasure Link);

	// Quality of a link as 0 (not connected) or 1..5 bars, with the round trip bands of the client's connection rating
	public static class LinkScoring
	{
		public const int Disconnected = 0;
		public const int BestBars = 5;
		private static readonly double[] s_rttLimitsMs = [150, 225, 300, 500];
		private static readonly double[] s_lossLimitsPercent = [1, 3, 6, 20];
		private static readonly double[] s_jitterLimitsMs = [30, 60, 100, 200];

		public static int Bars(LinkMeasure link)
		{
			if (!link.Connected)
			{
				return Disconnected;
			}

			int bars = Band(link.RttMs, s_rttLimitsMs);
			if (link.LossPercent is double loss)
			{
				bars = Math.Min(bars, Band(loss, s_lossLimitsPercent));
			}
			if (link.JitterMs is int jitter)
			{
				bars = Math.Min(bars, Band(jitter, s_jitterLimitsMs));
			}
			return bars;
		}

		private static int Band(double value, double[] limits)
		{
			for (int i = 0; i < limits.Length; ++i)
			{
				if (value <= limits[i])
				{
					return BestBars - i;
				}
			}
			return 1;
		}
	}

	public static class LinkReports
	{
		// Entries about the caller, about non members or with a transport the service does not know are dropped, and out of range numbers are clamped
		public static IReadOnlyList<LinkMeasure> Measures(IEnumerable<LinkReport>? reports, long reporter, Func<long, bool> isMember)
		{
			List<LinkMeasure> measures = new();
			foreach (LinkReport r in (reports ?? []).Take(LinkHealthBoard.MaxLinksPerReport))
			{
				if (r == null || r.UserId == reporter || !isMember(r.UserId) || !LinkTransports.IsKnown(r.Transport))
				{
					continue;
				}
				double? loss = r.LossPercent is double l && !double.IsNaN(l) ? Math.Clamp(l, 0, 100) : null;
				measures.Add(new LinkMeasure(r.UserId, Math.Clamp(r.RttMs, 0, 60000), loss, r.JitterMs is int j ? Math.Clamp(j, 0, 60000) : null, r.Transport, r.Connected));
			}
			return measures;
		}
	}

	// The latest link summaries of one lobby, turned into one health per player
	public sealed class LinkHealthBoard
	{
		public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(45);
		public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);
		public static readonly TimeSpan MinReportSpacing = TimeSpan.FromSeconds(1);
		public const int MaxLinksPerReport = 16;

		private sealed record Entry(LinkMeasure Link, DateTimeOffset At);

		private readonly Dictionary<(long Reporter, long Peer), Entry> m_entries = new();
		private readonly Dictionary<long, (int Bars, bool Relayed)> m_sent = new();
		private readonly Dictionary<long, DateTimeOffset> m_lastReportBy = new();
		private DateTimeOffset m_lastSent = DateTimeOffset.MinValue;
		private readonly object m_gate = new();

		// False when the reporter sent again within the minimum spacing, the report is dropped then
		public bool Report(long reporter, IEnumerable<LinkMeasure> links, DateTimeOffset now)
		{
			lock (m_gate)
			{
				if (m_lastReportBy.TryGetValue(reporter, out DateTimeOffset last) && now - last < MinReportSpacing)
				{
					return false;
				}
				m_lastReportBy[reporter] = now;
				foreach (LinkMeasure link in links.Take(MaxLinksPerReport))
				{
					if (link.PeerId != reporter)
					{
						m_entries[(reporter, link.PeerId)] = new Entry(link, now);
					}
				}
				return true;
			}
		}

		// The players to send when a bucket changed or the last send is a refresh interval old, null when nothing is due
		public IReadOnlyList<PlayerHealth>? TakeBroadcast(IReadOnlySet<long> members, DateTimeOffset now)
		{
			lock (m_gate)
			{
				IReadOnlyList<PlayerHealth> players = Compute(members, now);
				bool changed = players.Count != m_sent.Count || players.Any(p => !m_sent.TryGetValue(p.UserId, out (int Bars, bool Relayed) sent) || sent != (p.Bars, p.Relayed));
				if (!changed && now - m_lastSent < RefreshInterval)
				{
					return null;
				}

				m_sent.Clear();
				foreach (PlayerHealth p in players)
				{
					m_sent[p.UserId] = (p.Bars, p.Relayed);
				}
				m_lastSent = now;
				return players;
			}
		}

		public IReadOnlyList<PlayerHealth> Snapshot(IReadOnlySet<long> members, DateTimeOffset now)
		{
			lock (m_gate)
			{
				return Compute(members, now);
			}
		}

		public IReadOnlyList<RefereeLinkMeasure> RefereeMeasures(IReadOnlySet<long> members, DateTimeOffset now)
		{
			lock (m_gate)
			{
				return m_entries.Where(pair => members.Contains(pair.Key.Reporter) && members.Contains(pair.Key.Peer)
					&& now - pair.Value.At <= MaxAge)
				.Select(pair => new RefereeLinkMeasure(pair.Key.Reporter, pair.Value.Link)).ToArray();
			}
		}

		// Both directions of a pair count and the worse one wins, so a client cannot make its own links look good
		private IReadOnlyList<PlayerHealth> Compute(IReadOnlySet<long> members, DateTimeOffset now)
		{
			foreach ((long Reporter, long Peer) key in m_entries.Keys.ToList())
			{
				if (now - m_entries[key].At > MaxAge || !members.Contains(key.Reporter) || !members.Contains(key.Peer))
				{
					m_entries.Remove(key);
				}
			}

			foreach (long reporter in m_lastReportBy.Keys.Where(id => !members.Contains(id)).ToList())
			{
				m_lastReportBy.Remove(reporter);
			}

			List<PlayerHealth> players = new();
			foreach (long user in members.Order())
			{
				List<PlayerLink> links = new();
				foreach (long peer in members.Order())
				{
					if (peer == user)
					{
						continue;
					}

					m_entries.TryGetValue((user, peer), out Entry? own);
					m_entries.TryGetValue((peer, user), out Entry? theirs);
					if (own == null && theirs == null)
					{
						continue;
					}

					int bars = Math.Min(own == null ? LinkScoring.BestBars : LinkScoring.Bars(own.Link), theirs == null ? LinkScoring.BestBars : LinkScoring.Bars(theirs.Link));
					LinkMeasure shown = (own ?? theirs)!.Link;
					string transport = shown.Transport;
					if (transport == LinkTransports.Direct && theirs != null)
					{
						transport = theirs.Link.Transport;
					}
					links.Add(new PlayerLink
					{
						UserId = peer,
						Bars = bars,
						RttMs = shown.RttMs,
						LossPercent = shown.LossPercent,
						JitterMs = shown.JitterMs,
						Transport = transport,
						Connected = bars != LinkScoring.Disconnected
					});
				}

				if (links.Count > 0)
				{
					players.Add(new PlayerHealth
					{
						UserId = user,
						Bars = links.Min(l => l.Bars),
						Relayed = links.Any(l => l.Transport != LinkTransports.Direct),
						Links = links
					});
				}
			}
			return players;
		}
	}
}
