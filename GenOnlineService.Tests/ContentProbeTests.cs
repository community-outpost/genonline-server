using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests
{
	public class ContentProbeTests
	{
		private static IConfiguration Config(params (string, string)[] values)
			=> new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build();

		[Fact]
		public void OffByDefaultAndWhenMissing()
		{
			Assert.False(ContentProbe.Enabled(null));
			Assert.False(ContentProbe.Enabled(Config()));
			Assert.False(ContentProbe.Enabled(Config(("content_probes", "false"))));
			Assert.True(ContentProbe.Enabled(Config(("content_probes", "true"))));
		}

		[Fact]
		public void TablesAndIntervalFallBackToDefaults()
		{
			Assert.Equal(ContentProbe.DefaultTables, ContentProbe.Tables(Config()));
			Assert.Equal(new[] { "Weapon" }, ContentProbe.Tables(Config(("content_probe_tables:0", "Weapon"))));
			Assert.Equal(10 * 60000, ContentProbe.IntervalMs(Config()));
			Assert.Equal(3 * 60000, ContentProbe.IntervalMs(Config(("content_probe_interval_minutes", "3"))));
		}

		[Fact]
		public void PickedSelectorsStayInBoundsAndVary()
		{
			var random = new Random(3);
			var picks = Enumerable.Range(0, 500).Select(_ => ContentProbe.Pick(ContentProbe.DefaultTables, random)).ToArray();
			Assert.All(picks, p =>
			{
				Assert.Contains(p.Table, ContentProbe.DefaultTables);
				Assert.InRange(p.Part, 0, ContentProbe.Parts - 1);
				Assert.Equal(ContentProbe.Parts, p.Parts);
			});
			Assert.Equal(ContentProbe.DefaultTables.Count * ContentProbe.Parts, picks.Select(p => (p.Table, p.Part)).Distinct().Count());
		}

		[Fact]
		public void DelayStaysAroundTheInterval()
		{
			var random = new Random(4);
			Assert.All(Enumerable.Range(0, 500), _ => Assert.InRange(ContentProbe.NextDelayMs(600000, random), 300000, 900000));
		}

		[Fact]
		public void NonceIsFreshBase64()
		{
			string a = ContentProbe.NewNonce(), b = ContentProbe.NewNonce();
			Assert.NotEqual(a, b);
			Assert.Equal(ContentProbe.NonceBytes, Convert.FromBase64String(a).Length);
		}

		[Fact]
		public void AgreeingAnswersFlagNobody()
		{
			var answers = new Dictionary<long, string> { [1] = "aa", [2] = "AA", [3] = "aa" };
			Assert.Empty(ContentProbe.Verdicts(new long[] { 1, 2, 3 }, answers));
		}

		[Fact]
		public void TheMinorityIsFlaggedAsMismatch()
		{
			var answers = new Dictionary<long, string> { [1] = "aa", [2] = "bb", [3] = "aa" };
			Assert.Equal(new[] { (2L, ContentProbe.MismatchReason) }, ContentProbe.Verdicts(new long[] { 1, 2, 3 }, answers));
		}

		[Fact]
		public void MissingAnswersAreTimeouts()
		{
			var answers = new Dictionary<long, string> { [1] = "aa", [2] = "aa" };
			Assert.Equal(new[] { (3L, ContentProbe.TimeoutReason) }, ContentProbe.Verdicts(new long[] { 1, 2, 3 }, answers));
		}

		[Fact]
		public void TiesAndSingleAnswersFlagNoMismatch()
		{
			Assert.Empty(ContentProbe.Verdicts(new long[] { 1, 2 }, new Dictionary<long, string> { [1] = "aa", [2] = "bb" }));
			Assert.Empty(ContentProbe.Verdicts(new long[] { 1 }, new Dictionary<long, string> { [1] = "aa" }));
		}

		[Fact]
		public void AnswersFromPlayersNotAskedAreIgnored()
		{
			var answers = new Dictionary<long, string> { [1] = "aa", [2] = "aa", [9] = "zz" };
			Assert.Empty(ContentProbe.Verdicts(new long[] { 1, 2 }, answers));
		}

		[Fact]
		public void WireShapesUseSnakeCase()
		{
			JsonSerializerOptions options = RealtimeJson.Create();
			string json = JsonSerializer.Serialize(new ContentProbeRequestEvent { ProbeId = "c-1", Nonce = "n", Selector = new ContentProbeSelector { Table = "AudioEvent", Part = 1, Parts = 4 } }, options);
			Assert.Equal("{\"probe_id\":\"c-1\",\"nonce\":\"n\",\"selector\":{\"table\":\"AudioEvent\",\"part\":1,\"parts\":4}}", json);
			ContentProbeResponseRequest response = JsonSerializer.Deserialize<ContentProbeResponseRequest>("{\"probe_id\":\"c-1\",\"hash\":\"ab\"}", options)!;
			Assert.Equal("c-1", response.ProbeId);
			Assert.Equal("ab", response.Hash);
		}
	}
}
