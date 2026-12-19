using System;
using System.Collections.Generic;
using System.Linq;

namespace GenOnlineService.Realtime;

public static class RefereeOrder
{
    public static IReadOnlyList<long> Rank(IReadOnlyCollection<long> players, IReadOnlyList<RefereeLinkMeasure> links, long matchId)
    {
        var reports = links.ToDictionary(entry => (entry.UserId, entry.Link.PeerId), entry => entry.Link);
        var scores = new Dictionary<long, (int Direct, double Rtt)>();
        foreach (long user in players)
        {
            int direct = 0;
            List<int> roundTrips = new();
            foreach (long peer in players)
            {
                if (peer == user || !reports.TryGetValue((user, peer), out var own)
                    || !reports.TryGetValue((peer, user), out var other) || !own.Connected || !other.Connected)
                    continue;

                // A single endpoint cannot promote itself by reporting a direct route or a lower RTT.
                if (own.Transport == LinkTransports.Direct && other.Transport == LinkTransports.Direct)
                    direct++;
                int rtt = Math.Max(own.RttMs, other.RttMs);
                if (rtt > 0) roundTrips.Add(rtt);
            }
            scores[user] = (direct, roundTrips.Count == 0 ? double.PositiveInfinity : roundTrips.Average());
        }
        return players.OrderByDescending(id => scores[id].Direct)
            .ThenBy(id => scores[id].Rtt)
            .ThenBy(id => TieKey(matchId, id))
            .ToArray();
    }

    private static ulong TieKey(long matchId, long userId)
    {
        ulong value = unchecked((ulong)matchId) ^ unchecked((ulong)userId + 0x9E3779B97F4A7C15UL);
        value ^= value >> 30;
        value *= 0xBF58476D1CE4E5B9UL;
        value ^= value >> 27;
        value *= 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }
}
