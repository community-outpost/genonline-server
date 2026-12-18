using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.Extensions.Configuration;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math.EC.Rfc8032;
using Org.BouncyCastle.Security;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace GenOnlineService.Tests
{
	public class ReleaseFeedTests
	{
		private const string ZeroHour = "genonline_zerohour";
		private const string Base = "https://cdn.example.org/";
		private const string Mirror = "https://mirror.example.org/";
		private const string PointerKey = "v1/channels/live/zerohour.json";

		private static readonly DateTime Start = new(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);
		private static readonly byte[] Executable = Encoding.ASCII.GetBytes("MZ" + String.Concat(Enumerable.Repeat("Generals Online release build. ", 40)));
		private const uint ExecutableCrc = 3458768475;

		private sealed class Clock(DateTime now) : TimeProvider
		{
			public DateTime Now = now;
			public override DateTimeOffset GetUtcNow() => new(Now);
		}

		// A signing key in the form the launcher configures: the base64 of a minisign public key file
		private sealed class Signer
		{
			private readonly byte[] m_secret = new byte[Ed25519.SecretKeySize];
			private readonly byte[] m_public = new byte[Ed25519.PublicKeySize];
			private readonly byte[] m_keyId = new byte[8];

			public Signer()
			{
				Ed25519.GeneratePrivateKey(new SecureRandom(), m_secret);
				Ed25519.GeneratePublicKey(m_secret, 0, m_public, 0);
				RandomNumberGenerator.Fill(m_keyId);
			}

			public string ContentKey
			{
				get
				{
					string file = "untrusted comment: minisign public key\n" + Convert.ToBase64String([.. "Ed"u8, .. m_keyId, .. m_public]) + "\n";
					return Convert.ToBase64String(Encoding.UTF8.GetBytes(file));
				}
			}

			private byte[] SignBytes(byte[] message)
			{
				byte[] signature = new byte[Ed25519.SignatureSize];
				Ed25519.Sign(m_secret, 0, message, 0, message.Length, signature, 0);
				return signature;
			}

			public string Sign(byte[] data, bool prehashed = true, string trustedComment = "timestamp:1766088000")
			{
				byte[] message = data;
				if (prehashed)
				{
					Blake2bDigest blake2b = new(512);
					blake2b.BlockUpdate(data, 0, data.Length);
					message = new byte[64];
					blake2b.DoFinal(message, 0);
				}
				byte[] signature = SignBytes(message);
				byte[] global = SignBytes([.. signature, .. Encoding.UTF8.GetBytes(trustedComment)]);
				return "untrusted comment: signature from minisign secret key\n"
					+ Convert.ToBase64String([.. (prehashed ? "ED"u8 : "Ed"u8), .. m_keyId, .. signature]) + "\n"
					+ "trusted comment: " + trustedComment + "\n"
					+ Convert.ToBase64String(global) + "\n";
			}
		}

		private sealed class FakeBucket : HttpMessageHandler
		{
			public readonly Dictionary<string, byte[]> Objects = new(StringComparer.Ordinal);
			public readonly List<string> Requests = [];
			public readonly HashSet<string> DownHosts = [];

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Uri uri = request.RequestUri!;
				Requests.Add(uri.ToString());
				if (DownHosts.Contains(uri.Host))
				{
					return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
				}
				return Task.FromResult(Objects.TryGetValue(uri.AbsolutePath.TrimStart('/'), out byte[]? bytes)
					? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
					: new HttpResponseMessage(HttpStatusCode.NotFound));
			}

			public int Count(string key) => Requests.Count(request => request.EndsWith("/" + key, StringComparison.Ordinal));
		}

		private sealed class Feed
		{
			public readonly Signer Signer = new();
			public readonly FakeBucket Bucket = new();
			public readonly Clock Clock = new(Start);
			public readonly IConfigurationRoot Config;
			public readonly ReleaseBuilds Builds;

			public Feed(params string[] bases)
			{
				List<KeyValuePair<string, string?>> settings = [new("ReleaseFeed:channel", "live"), new("ReleaseFeed:content_keys:0", Signer.ContentKey)];
				string[] urls = bases.Length > 0 ? bases : [Base];
				for (int i = 0; i < urls.Length; i++)
				{
					settings.Add(new("ReleaseFeed:base_urls:" + i, urls[i]));
				}
				Config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
				RegisteredClient client = new(1, ZeroHour, ClientKinds.Game, "zerohour", true, true, null, []);
				Builds = new ReleaseBuilds(Config, new HttpClient(Bucket), Clock, id => id == client.ClientID ? client : null);
			}

			public void Put(string key, byte[] bytes, Signer? signer = null)
			{
				Bucket.Objects[key] = bytes;
				Bucket.Objects[key + ".minisig"] = Encoding.UTF8.GetBytes((signer ?? Signer).Sign(bytes));
			}

			public string StoreKey(byte[] file) => "v1/store/" + Convert.ToHexStringLower(SHA256.HashData(file));

			// Publishes a release whose files are the executable of the client and a readme, and points the live channel at it
			public void Publish(string release, ulong sequence, byte[] executable, string? fileName = null)
			{
				byte[] readme = Encoding.UTF8.GetBytes("Release " + release);
				string files = String.Join(",", new[] { (fileName ?? ZeroHour + ".exe", executable), ("readme.txt", readme) }.Select(file =>
				{
					Bucket.Objects[StoreKey(file.Item2)] = new ZstdSharp.Compressor().Wrap(file.Item2).ToArray();
					return $"{{\"path\":\"{file.Item1}\",\"sha256\":\"{Convert.ToHexStringLower(SHA256.HashData(file.Item2))}\",\"size\":{file.Item2.Length}}}";
				}));
				byte[] manifest = Encoding.UTF8.GetBytes($"{{\"format\":1,\"game\":\"zerohour\",\"release\":\"{release}\",\"files\":[{files}]}}");
				Put($"v1/releases/zerohour/{release}/manifest.json", manifest);
				Put(PointerKey, Encoding.UTF8.GetBytes($"{{\"format\":1,\"release\":\"{release}\",\"manifest_sha256\":\"{Convert.ToHexString(SHA256.HashData(manifest))}\",\"sequence\":{sequence}}}"));
			}
		}

		[Fact]
		public async Task TheExecutableOfTheLiveReleaseIsRead()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.True(result.Ok);
			Assert.Equal(new ReleaseBuildResponse { Client = ZeroHour, FileName = "genonline_zerohour.exe", Size = Executable.Length, Crc = ExecutableCrc, Sha256 = Convert.ToHexStringLower(SHA256.HashData(Executable)) }, result.Data);
			Assert.Equal(1, feed.Bucket.Count(feed.StoreKey(Executable)));
		}

		[Fact]
		public async Task ANewReleaseIsPickedUpWhenThePointerIsReadAgain()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.Equal(ExecutableCrc, (await feed.Builds.GetAsync(ZeroHour)).Data!.Crc);

			byte[] next = Encoding.ASCII.GetBytes("MZ the next release");
			feed.Publish("2026.12.6", 7, next);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh - TimeSpan.FromSeconds(1);
			Assert.Equal(ExecutableCrc, (await feed.Builds.GetAsync(ZeroHour)).Data!.Crc);
			Assert.Equal(1, feed.Bucket.Count(PointerKey));

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);
			Assert.Equal(ReleaseBuilds.AddToCrc(0, next), result.Data!.Crc);
			Assert.Equal(2, feed.Bucket.Count(PointerKey));
		}

		[Fact]
		public async Task AnUnchangedPointerDoesNotReadTheExecutableAgain()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.Builds.GetAsync(ZeroHour)).Ok);

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Assert.True((await feed.Builds.GetAsync(ZeroHour)).Ok);

			Assert.Equal(2, feed.Bucket.Count(PointerKey));
			Assert.Equal(1, feed.Bucket.Count("v1/releases/zerohour/2026.12.5/manifest.json"));
			Assert.Equal(1, feed.Bucket.Count(feed.StoreKey(Executable)));
		}

		[Fact]
		public async Task ADocumentSignedByAnotherKeyIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.Put(PointerKey, feed.Bucket.Objects[PointerKey], new Signer());

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.False(result.Ok);
			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task AnObjectThatDoesNotMatchItsManifestEntryIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.Objects[feed.StoreKey(Executable)] = new ZstdSharp.Compressor().Wrap(Encoding.ASCII.GetBytes("MZ tampered")).ToArray();

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task AManifestWithoutTheExecutableOfTheClientIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable, "genonline_generals.exe");

			Assert.Equal(RestCodes.ServiceUnavailable, (await feed.Builds.GetAsync(ZeroHour)).Code);
		}

		[Fact]
		public async Task AChannelWithoutAPointerOrTurnedOffHasNoReleaseBuild()
		{
			Feed feed = new();
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour)).Code);

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			feed.Put(PointerKey, "{\"format\":2,\"disabled\":true,\"sequence\":8}"u8.ToArray());
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour)).Code);
		}

		[Fact]
		public async Task TheBuildReadLastStaysWhileTheFeedCannotBeRead()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.Builds.GetAsync(ZeroHour)).Ok);

			feed.Bucket.DownHosts.Add("cdn.example.org");
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.True(result.Ok);
			Assert.Equal(ExecutableCrc, result.Data!.Crc);
		}

		[Fact]
		public async Task TheNextHostIsTriedWhenOneFails()
		{
			Feed feed = new(Base, Mirror);
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.DownHosts.Add("cdn.example.org");

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.True(result.Ok);
			Assert.Contains(feed.Bucket.Requests, request => request.StartsWith(Mirror, StringComparison.Ordinal));
		}

		[Fact]
		public async Task AUrlInReleaseBuildsWinsOverTheFeed()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			byte[] pinned = Encoding.ASCII.GetBytes("MZ pinned by hand");
			feed.Bucket.Objects["pinned/genonline_zerohour.exe"] = pinned;
			feed.Config["ReleaseBuilds:" + ZeroHour] = Base + "pinned/genonline_zerohour.exe";

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour);

			Assert.Equal(ReleaseBuilds.AddToCrc(0, pinned), result.Data!.Crc);
			Assert.Equal(0, feed.Bucket.Count(PointerKey));
		}

		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void BothSignatureAlgorithmsOfMinisignAreAccepted(bool prehashed)
		{
			Signer signer = new();
			MinisignKey key = MinisignKey.Parse(signer.ContentKey)!;
			byte[] data = "pointer"u8.ToArray();
			string signature = signer.Sign(data, prehashed);

			Assert.True(MinisignKey.Verify([key], data, signature));
			Assert.False(MinisignKey.Verify([key], "pointer!"u8.ToArray(), signature));
			Assert.False(MinisignKey.Verify([key], data, signature.Replace("trusted comment: timestamp:1766088000", "trusted comment: timestamp:1766088001")));
		}
	}
}
