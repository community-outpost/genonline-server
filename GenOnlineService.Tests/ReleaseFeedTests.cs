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
		private const string Mac = "darwin-aarch64";
		private const string Linux = "linux-x86_64";
		private const string Windows64 = "windows-x86_64";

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
			public HttpStatusCode? Status;
			public bool Timeout;
			public TaskCompletionSource? Gate;
			// Holds only this object behind the gate, when set
			public string? GatedKey;

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Uri uri = request.RequestUri!;
				Requests.Add(uri.ToString());
				if (Gate != null && (GatedKey == null || uri.AbsolutePath.TrimStart('/') == GatedKey))
				{
					await Gate.Task;
				}
				if (Timeout)
				{
					throw new TaskCanceledException("The request timed out");
				}
				if (Status != null)
				{
					return new HttpResponseMessage(Status.Value);
				}
				if (DownHosts.Contains(uri.Host))
				{
					return new HttpResponseMessage(HttpStatusCode.BadGateway);
				}
				return Objects.TryGetValue(uri.AbsolutePath.TrimStart('/'), out byte[]? bytes)
					? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
					: new HttpResponseMessage(HttpStatusCode.NotFound);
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
				settings.Add(new("ReleaseFeed:platforms:0", Mac));
				settings.Add(new("ReleaseFeed:platforms:1", Linux));
				settings.Add(new("ReleaseFeed:platforms:2", Windows64));
				Config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
				RegisteredClient client = new(1, ZeroHour, ClientKinds.Game, "zerohour", true, true, null, []);
				Builds = new ReleaseBuilds(Config, new HttpClient(Bucket), Clock, id => id == client.ClientID ? client : null);
			}

			// A request that returns at once, then lets the refresh it started finish, then returns what the refresh found
			public async Task<Result<ReleaseBuildResponse>> GetAsync()
			{
				await Builds.GetBuildAsync(ZeroHour);
				await Builds.SettleAsync();
				return await Builds.GetBuildAsync(ZeroHour);
			}

			public void Put(string key, byte[] bytes, Signer? signer = null)
			{
				Bucket.Objects[key] = bytes;
				Bucket.Objects[key + ".minisig"] = Encoding.UTF8.GetBytes((signer ?? Signer).Sign(bytes));
			}

			public string StoreKey(byte[] file) => "v1/store/" + Convert.ToHexStringLower(SHA256.HashData(file));

			// Publishes a release whose files are the executable of the client and a readme, and points the live channel at it
			public void Publish(string release, ulong sequence, byte[] executable, string? fileName = null, string? expires = null, int padding = 0)
			{
				byte[] readme = Encoding.UTF8.GetBytes("Release " + release);
				string files = String.Join(",", new[] { (fileName ?? ZeroHour + ".exe", executable), ("readme.txt", readme) }.Select(file =>
				{
					Bucket.Objects[StoreKey(file.Item2)] = new ZstdSharp.Compressor().Wrap(file.Item2).ToArray();
					return $"{{\"path\":\"{file.Item1}\",\"sha256\":\"{Convert.ToHexStringLower(SHA256.HashData(file.Item2))}\",\"size\":{file.Item2.Length}}}";
				}));
				byte[] manifest = Encoding.UTF8.GetBytes($"{{\"format\":1,\"game\":\"zerohour\",\"release\":\"{release}\",\"files\":[{files}]}}");
				Put($"v1/releases/zerohour/{release}/manifest.json", manifest);
				Put(PointerKey, Encoding.UTF8.GetBytes($"{{\"format\":1,\"release\":\"{release}\",\"manifest_sha256\":\"{Convert.ToHexString(SHA256.HashData(manifest))}\",\"sequence\":{sequence}{(expires != null ? $",\"expires\":\"{expires}\"" : "")}}}" + new string(' ', padding)));
			}

			// Publishes the client of another platform the way the launcher lays it out, in its platform folder with its own pointer
			public void PublishPlatform(string platform, string release, ulong sequence, byte[] binary)
			{
				string file = platform == Windows64 ? ZeroHour + ".exe" : ZeroHour;
				string sha256 = Convert.ToHexStringLower(SHA256.HashData(binary));
				Bucket.Objects[StoreKey(binary)] = new ZstdSharp.Compressor().Wrap(binary).ToArray();
				byte[] manifest = Encoding.UTF8.GetBytes($"{{\"format\":1,\"game\":\"zerohour\",\"release\":\"{release}\",\"files\":[{{\"path\":\"{file}\",\"sha256\":\"{sha256}\",\"size\":{binary.Length}}}]}}");
				Put($"v1/releases/{platform}/zerohour/{release}/manifest.json", manifest);
				Put($"v1/channels/live/{platform}/zerohour.json", Encoding.UTF8.GetBytes($"{{\"format\":1,\"release\":\"{release}\",\"manifest_sha256\":\"{Convert.ToHexString(SHA256.HashData(manifest))}\",\"sequence\":{sequence}}}"));
			}
		}

		private static readonly byte[] MacBinary = Encoding.ASCII.GetBytes("Mach-O Generals Online release build");
		private static readonly byte[] LinuxBinary = Encoding.ASCII.GetBytes("ELF Generals Online release build");

		private static string Sha256Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

		[Fact]
		public async Task TheBinaryOfAPlatformOnTheLiveReleaseGetsTheBuild()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			feed.PublishPlatform(Linux, "2026.12.5", 3, LinuxBinary);
			await feed.GetAsync();

			Result<ReleaseBuildResponse> mac = await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary));
			Result<ReleaseBuildResponse> linux = await feed.Builds.GetAsync(ZeroHour, Sha256Of(LinuxBinary).ToUpperInvariant());

			Assert.True(mac.Ok);
			Assert.Equal(ExecutableCrc, mac.Data!.Crc);
			Assert.True(linux.Ok);
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(Executable))).Code);
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, new string('2', 64))).Code);
		}

		[Fact]
		public async Task AWindowsBuildForAnotherProcessorGetsTheBuild()
		{
			byte[] binary = Encoding.ASCII.GetBytes("MZ Generals Online x64 release build");
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Windows64, "2026.12.5", 1, binary);
			await feed.GetAsync();

			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour, Sha256Of(binary));

			Assert.True(result.Ok);
			Assert.Equal(ExecutableCrc, result.Data!.Crc);
		}

		[Fact]
		public async Task APlatformThatIsNotConfiguredIsNotRead()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform("freebsd-x86_64", "2026.12.5", 1, MacBinary);
			await feed.GetAsync();

			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Code);
			Assert.Equal(0, feed.Bucket.Count("v1/channels/live/freebsd-x86_64/zerohour.json"));
		}

		[Fact]
		public async Task APlatformBuildPublishedLaterIsPickedUpWithItsPointer()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			await feed.GetAsync();
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Code);

			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			await feed.GetAsync();

			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Ok);
			Assert.Equal(1, feed.Bucket.Count(feed.StoreKey(Executable)));
		}

		[Fact]
		public async Task APlatformBuildOfAnotherReleaseGetsNoBuildUntilWindowsMovesToIt()
		{
			byte[] next = Encoding.ASCII.GetBytes("MZ the next release");
			byte[] nextMac = Encoding.ASCII.GetBytes("Mach-O the next release");
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			await feed.GetAsync();
			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Ok);

			feed.PublishPlatform(Mac, "2026.12.6", 2, nextMac);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			await feed.GetAsync();
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Code);
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(nextMac))).Code);

			feed.Publish("2026.12.6", 7, next);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh * 2;
			await feed.GetAsync();
			Result<ReleaseBuildResponse> result = await feed.Builds.GetAsync(ZeroHour, Sha256Of(nextMac));
			Assert.True(result.Ok);
			Assert.Equal(ReleaseBuilds.AddToCrc(0, next), result.Data!.Crc);
		}

		[Fact]
		public async Task AnUnreadablePlatformKeepsItsBinaryAndTheWindowsBuild()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			await feed.GetAsync();

			string platformPointer = $"v1/channels/live/{Mac}/zerohour.json";
			feed.Put(platformPointer, feed.Bucket.Objects[platformPointer], new Signer());
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> build = await feed.GetAsync();

			Assert.True(build.Ok);
			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Ok);
			Assert.Equal(2, feed.Bucket.Count(platformPointer));
		}

		[Fact]
		public async Task AnOlderPlatformPointerIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 4, MacBinary);
			await feed.GetAsync();

			feed.PublishPlatform(Mac, "2026.12.5", 3, LinuxBinary);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			await feed.GetAsync();

			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Ok);
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(LinuxBinary))).Code);
		}

		[Fact]
		public async Task ATurnedOffPlatformLosesItsBinary()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			await feed.GetAsync();

			feed.Put($"v1/channels/live/{Mac}/zerohour.json", "{\"format\":2,\"disabled\":true,\"sequence\":2}"u8.ToArray());
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			await feed.GetAsync();

			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Code);
		}

		[Fact]
		public async Task AStalledPlatformHoldsBackNeitherTheWindowsBuildNorTheOtherPlatforms()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			feed.PublishPlatform(Linux, "2026.12.5", 3, LinuxBinary);
			feed.Bucket.GatedKey = $"v1/channels/live/{Linux}/zerohour.json";
			feed.Bucket.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			Result<ReleaseBuildResponse> mac = await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary));
			for (int i = 0; i < 500 && !mac.Ok; i++)
			{
				await Task.Delay(10);
				mac = await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary));
			}

			Assert.True(mac.Ok);
			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(LinuxBinary))).Code);

			feed.Bucket.Gate.SetResult();
			await feed.Builds.SettleAsync();
			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(LinuxBinary))).Ok);
		}

		[Fact]
		public async Task ABuildNamedByUrlLaterGetsNoBinaryEvenWithTheSameExecutable()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.PublishPlatform(Mac, "2026.12.5", 1, MacBinary);
			await feed.GetAsync();
			Assert.True((await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Ok);

			feed.Bucket.Objects["pinned/genonline_zerohour.exe"] = Executable;
			feed.Config["ReleaseBuilds:" + ZeroHour] = Base + "pinned/genonline_zerohour.exe";

			Assert.Equal(ErrorCodes.NotFound, (await feed.Builds.GetAsync(ZeroHour, Sha256Of(MacBinary))).Code);
		}

		[Fact]
		public async Task TheExecutableOfTheLiveReleaseIsRead()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);

			Result<ReleaseBuildResponse> result = await feed.GetAsync();

			Assert.True(result.Ok);
			Assert.Equal(new ReleaseBuildResponse { Client = ZeroHour, FileName = "genonline_zerohour.exe", Size = Executable.Length, Crc = ExecutableCrc, Sha256 = Convert.ToHexStringLower(SHA256.HashData(Executable)) }, result.Data);
			Assert.Equal(1, feed.Bucket.Count(feed.StoreKey(Executable)));
		}

		[Fact]
		public async Task ANewReleaseIsPickedUpWhenThePointerIsReadAgain()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			byte[] next = Encoding.ASCII.GetBytes("MZ the next release");
			feed.Publish("2026.12.6", 7, next);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh - TimeSpan.FromSeconds(1);
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);
			Assert.Equal(1, feed.Bucket.Count(PointerKey));

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> result = await feed.GetAsync();
			Assert.Equal(ReleaseBuilds.AddToCrc(0, next), result.Data!.Crc);
			Assert.Equal(2, feed.Bucket.Count(PointerKey));
		}

		[Fact]
		public async Task AnUnchangedPointerDoesNotReadTheExecutableAgain()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.GetAsync()).Ok);

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Assert.True((await feed.GetAsync()).Ok);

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

			Result<ReleaseBuildResponse> result = await feed.GetAsync();

			Assert.False(result.Ok);
			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task AnObjectThatDoesNotMatchItsManifestEntryIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.Objects[feed.StoreKey(Executable)] = new ZstdSharp.Compressor().Wrap(Encoding.ASCII.GetBytes("MZ tampered")).ToArray();

			Result<ReleaseBuildResponse> result = await feed.GetAsync();

			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task AManifestWithoutTheExecutableOfTheClientIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable, "genonline_generals.exe");

			Assert.Equal(RestCodes.ServiceUnavailable, (await feed.GetAsync()).Code);
		}

		[Fact]
		public async Task AChannelWithoutAPointerOrTurnedOffHasNoReleaseBuild()
		{
			Feed feed = new();
			Assert.Equal(ErrorCodes.NotFound, (await feed.GetAsync()).Code);

			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			feed.Put(PointerKey, "{\"format\":2,\"disabled\":true,\"sequence\":8}"u8.ToArray());
			Assert.Equal(ErrorCodes.NotFound, (await feed.GetAsync()).Code);
		}

		[Fact]
		public async Task TheBuildReadLastStaysWhileTheFeedCannotBeRead()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.GetAsync()).Ok);

			feed.Bucket.DownHosts.Add("cdn.example.org");
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> result = await feed.GetAsync();

			Assert.True(result.Ok);
			Assert.Equal(ExecutableCrc, result.Data!.Crc);
		}

		[Theory]
		[InlineData("forbidden")]
		[InlineData("timeout")]
		[InlineData("signature")]
		[InlineData("manifest")]
		public async Task TheBuildReadLastStaysWhenAReadFails(string failure)
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			switch (failure)
			{
				case "forbidden":
					feed.Bucket.Status = HttpStatusCode.Forbidden;
					break;
				case "timeout":
					feed.Bucket.Timeout = true;
					break;
				case "signature":
					feed.Put(PointerKey, feed.Bucket.Objects[PointerKey], new Signer());
					break;
				default:
					feed.Publish("2026.12.6", 7, Encoding.ASCII.GetBytes("MZ the next release"));
					feed.Put("v1/releases/zerohour/2026.12.6/manifest.json", "{}"u8.ToArray());
					break;
			}
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Result<ReleaseBuildResponse> result = await feed.GetAsync();

			Assert.True(result.Ok);
			Assert.Equal(ExecutableCrc, result.Data!.Crc);
		}

		[Fact]
		public async Task AFailingFeedIsTriedAgainAfterAPauseAndNotOnEveryRequest()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.GetAsync()).Ok);

			feed.Bucket.Status = HttpStatusCode.Forbidden;
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			await feed.GetAsync();
			int attempts = feed.Bucket.Requests.Count;
			for (int i = 0; i < 5; i++)
			{
				await feed.GetAsync();
			}
			Assert.Equal(attempts, feed.Bucket.Requests.Count);

			feed.Bucket.Status = null;
			feed.Clock.Now += ReleaseBuilds.FailurePause;
			await feed.GetAsync();
			Assert.True(feed.Bucket.Requests.Count > attempts);
		}

		[Fact]
		public async Task ARequestDoesNotWaitForTheFeed()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			Task<Result<ReleaseBuildResponse>> first = feed.Builds.GetBuildAsync(ZeroHour);
			Assert.Same(first, await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(5))));
			Assert.Equal(RestCodes.ServiceUnavailable, first.Result.Code);

			feed.Bucket.Gate.SetResult();
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			feed.Bucket.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			feed.Bucket.Objects.Remove(PointerKey);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Task<Result<ReleaseBuildResponse>> second = feed.Builds.GetBuildAsync(ZeroHour);
			Assert.Same(second, await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(5))));
			Assert.Equal(ExecutableCrc, second.Result.Data!.Crc);
			feed.Bucket.Gate.SetResult();
			await feed.Builds.SettleAsync();
		}

		[Fact]
		public async Task APointerWithALowerSequenceIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.6", 7, Executable);
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			byte[] older = Encoding.ASCII.GetBytes("MZ the release before");
			feed.Publish("2026.12.5", 6, older);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			byte[] newer = Encoding.ASCII.GetBytes("MZ the release after");
			feed.Publish("2026.12.7", 8, newer);
			feed.Clock.Now = Start + 3 * ReleaseBuilds.PointerRefresh;
			Assert.Equal(ReleaseBuilds.AddToCrc(0, newer), (await feed.GetAsync()).Data!.Crc);
		}

		[Fact]
		public async Task AnExpiredPointerIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable, expires: "2026-12-19T00:00:00Z");
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			byte[] next = Encoding.ASCII.GetBytes("MZ the next release");
			feed.Publish("2026.12.6", 7, next, expires: "2026-12-18T20:00:00Z");
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Assert.Equal(ExecutableCrc, (await feed.GetAsync()).Data!.Crc);

			feed.Publish("2026.12.6", 7, next, expires: "2026-12-20T00:00:00Z");
			feed.Clock.Now = Start + 3 * ReleaseBuilds.PointerRefresh;
			Assert.Equal(ReleaseBuilds.AddToCrc(0, next), (await feed.GetAsync()).Data!.Crc);
		}

		[Fact]
		public async Task APointerLargerThanTheLimitIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable, padding: (int)ReleaseFeed.PointerLimit);

			Assert.Equal(RestCodes.ServiceUnavailable, (await feed.GetAsync()).Code);
		}

		// A zstd skippable frame is valid padding after the data frame
		private static byte[] SkippableFrame(int size) => [0x50, 0x2A, 0x4D, 0x18, .. BitConverter.GetBytes(size), .. new byte[size]];

		[Fact]
		public async Task AnObjectLargerThanItsManifestEntryIsRefused()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.Objects[feed.StoreKey(Executable)] = [.. new ZstdSharp.Compressor().Wrap(Executable).ToArray(), .. SkippableFrame(64 * 1024)];

			Assert.Equal(RestCodes.ServiceUnavailable, (await feed.GetAsync()).Code);
		}

		[Fact]
		public async Task AChannelTurnedOffClearsTheBuildOnlyWhenItIsSigned()
		{
			Feed feed = new();
			feed.Publish("2026.12.5", 6, Executable);
			Assert.True((await feed.GetAsync()).Ok);

			feed.Bucket.Objects.Remove(PointerKey);
			feed.Clock.Now = Start + ReleaseBuilds.PointerRefresh;
			Assert.True((await feed.GetAsync()).Ok);

			feed.Put(PointerKey, "{\"format\":2,\"disabled\":true,\"sequence\":8}"u8.ToArray());
			feed.Clock.Now = Start + 3 * ReleaseBuilds.PointerRefresh;
			Assert.Equal(ErrorCodes.NotFound, (await feed.GetAsync()).Code);
		}

		[Fact]
		public async Task TheNextHostIsTriedWhenOneFails()
		{
			Feed feed = new(Base, Mirror);
			feed.Publish("2026.12.5", 6, Executable);
			feed.Bucket.DownHosts.Add("cdn.example.org");

			Result<ReleaseBuildResponse> result = await feed.GetAsync();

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

			Result<ReleaseBuildResponse> result = await feed.GetAsync();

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
