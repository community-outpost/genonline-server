using System.Security.Cryptography;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
}

namespace GenOnlineService
{
	// Content probes ask every client of a match to hash the same slice of its loaded data and compare the answers, so no reference values are needed
	public static class ContentProbe
	{
		public const string MismatchReason = "Content probe mismatch";
		public const string TimeoutReason = "Content probe timeout";
		public const int Parts = 4;
		public const int NonceBytes = 16;
		public const Int64 TimeoutMs = 60000;
		public const int DefaultIntervalMinutes = 10;
		public const int MaxHashLength = 128;

		public static readonly IReadOnlyList<string> DefaultTables = new[] { "AudioEvent", "ParticleSystem" };

		public static bool Enabled(IConfiguration? ac) => ac?.GetValue<bool>("content_probes") ?? false;

		public static IReadOnlyList<string> Tables(IConfiguration? ac)
		{
			List<string>? tables = ac?.GetSection("content_probe_tables").Get<List<string>>();
			return tables == null || tables.Count == 0 ? DefaultTables : tables;
		}

		public static Int64 IntervalMs(IConfiguration? ac) => Math.Max(1, ac?.GetValue<int?>("content_probe_interval_minutes") ?? DefaultIntervalMinutes) * 60000L;

		// Spread around the interval so the clients cannot predict the next probe
		public static Int64 NextDelayMs(Int64 intervalMs, Random random) => random.NextInt64(intervalMs / 2, intervalMs * 3 / 2 + 1);

		public static ContentProbeSelector Pick(IReadOnlyList<string> tables, Random random)
			=> new() { Table = tables[random.Next(tables.Count)], Part = random.Next(Parts), Parts = Parts };

		public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(NonceBytes));

		// Missing answers are timeouts. Among the answers only a strict plurality counts as the truth, so a tie or a single answer flags nobody
		public static IReadOnlyList<(Int64 UserID, string Reason)> Verdicts(IReadOnlyCollection<Int64> asked, IReadOnlyDictionary<Int64, string> answers)
		{
			List<(Int64, string)> flags = new();
			flags.AddRange(asked.Where(user => !answers.ContainsKey(user)).Select(user => (user, TimeoutReason)));

			List<IGrouping<string, KeyValuePair<Int64, string>>> groups = answers
				.Where(a => asked.Contains(a.Key))
				.GroupBy(a => a.Value, StringComparer.OrdinalIgnoreCase)
				.OrderByDescending(g => g.Count())
				.ToList();
			if (groups.Count > 1 && groups[0].Count() > groups[1].Count())
			{
				flags.AddRange(groups.Skip(1).SelectMany(g => g).Select(a => (a.Key, MismatchReason)));
			}
			return flags;
		}
	}
}
