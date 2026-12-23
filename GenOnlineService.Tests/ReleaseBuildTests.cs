using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.Extensions.Configuration;
using System.IO.Compression;
using System.Net;
using System.Text;
using Xunit;

namespace GenOnlineService.Tests
{
	public class ReleaseBuildTests
	{
		private const string ZeroHour = "genonline_zerohour";
		private const string ExeUrl = "https://cdn.example.org/2026.11.0/genonline_zerohour.exe";
		private const string ZipUrl = "https://cdn.example.org/2026.11.0/release.zip";

		private const uint ExecutableCrc = 3458768475;
		private const string ExecutableSha256 = "b85995548f58f0cb08e57dd9dcfee5f6ea2cf84516d4f21223875974fd49718b";

		private static readonly DateTime Start = new(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);
		private static readonly byte[] Executable = Encoding.ASCII.GetBytes("MZ" + String.Concat(Enumerable.Repeat("Generals Online release build. ", 40)));

		private sealed class Clock(DateTime now) : TimeProvider
		{
			public DateTime Now = now;
			public override DateTimeOffset GetUtcNow() => new(Now);
		}

		private sealed class FakeCdn : HttpMessageHandler
		{
			public readonly List<string> Requests = [];
			public Func<HttpRequestMessage, HttpResponseMessage> Answer = _ => File(Executable);

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add(request.RequestUri!.ToString());
				return Task.FromResult(Answer(request));
			}
		}

		private static HttpResponseMessage File(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

		private static RegisteredClient Client(string clientID, string kind) => new(1, clientID, kind, "zerohour", true, true, null, []);

		private static (ReleaseBuilds Builds, FakeCdn Cdn, Clock Clock, IConfigurationRoot Config) Create(string? url, RegisteredClient? client = null)
		{
			IConfigurationRoot config = new ConfigurationBuilder()
				.AddInMemoryCollection([new KeyValuePair<string, string?>("ReleaseBuilds:" + ZeroHour, url)])
				.Build();
			FakeCdn cdn = new();
			Clock clock = new(Start);
			RegisteredClient registered = client ?? Client(ZeroHour, ClientKinds.Game);
			return (new ReleaseBuilds(config, new HttpClient(cdn), clock, id => id == registered.ClientID ? registered : null), cdn, clock, config);
		}

		private static byte[] Zip(params (string Name, byte[] Bytes)[] files)
		{
			using MemoryStream stream = new();
			using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
			{
				foreach ((string name, byte[] bytes) in files)
				{
					using Stream entry = zip.CreateEntry(name).Open();
					entry.Write(bytes);
				}
			}
			return stream.ToArray();
		}

		[Fact]
		public void TheChecksumIsTheOneOfTheGame()
		{
			Assert.Equal(25541u, ReleaseBuilds.AddToCrc(0, "123456789"u8));
		}

		[Fact]
		public async Task AnExecutableIsReadAsItIs()
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(ExeUrl);

			Result<ReleaseBuildResponse> result = await builds.GetBuildAsync(ZeroHour);

			Assert.True(result.Ok);
			Assert.Equal(new ReleaseBuildResponse { Client = ZeroHour, FileName = "genonline_zerohour.exe", Size = Executable.Length, Crc = ExecutableCrc, Sha256 = ExecutableSha256 }, result.Data);
			Assert.Equal([ExeUrl], cdn.Requests);
		}

		[Fact]
		public async Task AReleaseArchiveIsSearchedForTheExecutableOfTheClient()
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(ZipUrl);
			byte[] archive = Zip(("readme.txt", "notes"u8.ToArray()), ("genonline_generals.exe", "MZ generals"u8.ToArray()), ("bin/GenOnline_ZeroHour.exe", Executable));
			cdn.Answer = _ => File(archive);

			Result<ReleaseBuildResponse> result = await builds.GetBuildAsync(ZeroHour);

			Assert.True(result.Ok);
			Assert.Equal("GenOnline_ZeroHour.exe", result.Data!.FileName);
			Assert.Equal(ExecutableCrc, result.Data.Crc);
			Assert.Equal(ExecutableSha256, result.Data.Sha256);
		}

		[Fact]
		public async Task AnArchiveWithoutTheExecutableIsRefused()
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(ZipUrl);
			byte[] archive = Zip(("genonline_generals.exe", Executable));
			cdn.Answer = _ => File(archive);

			Result<ReleaseBuildResponse> result = await builds.GetBuildAsync(ZeroHour);

			Assert.False(result.Ok);
			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task AFileThatIsNotAWindowsExecutableIsRefused()
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(ExeUrl);
			cdn.Answer = _ => File("<html>Not found</html>"u8.ToArray());

			Result<ReleaseBuildResponse> result = await builds.GetBuildAsync(ZeroHour);

			Assert.False(result.Ok);
			Assert.Equal(RestCodes.ServiceUnavailable, result.Code);
		}

		[Fact]
		public async Task TheFileIsReadOnceForEveryUrl()
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, IConfigurationRoot config) = Create(ExeUrl);

			Assert.True((await builds.GetBuildAsync(ZeroHour)).Ok);
			Assert.True((await builds.GetBuildAsync(ZeroHour)).Ok);
			Assert.Single(cdn.Requests);

			config["ReleaseBuilds:" + ZeroHour] = "https://cdn.example.org/2026.12.0/genonline_zerohour.exe";
			Assert.True((await builds.GetBuildAsync(ZeroHour)).Ok);
			Assert.Equal(2, cdn.Requests.Count);
		}

		[Fact]
		public async Task AFailedReadPausesTheReadsForAMinute()
		{
			(ReleaseBuilds builds, FakeCdn cdn, Clock clock, _) = Create(ExeUrl);
			cdn.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

			Assert.Equal(RestCodes.ServiceUnavailable, (await builds.GetBuildAsync(ZeroHour)).Code);
			cdn.Answer = _ => File(Executable);
			Assert.Equal(RestCodes.ServiceUnavailable, (await builds.GetBuildAsync(ZeroHour)).Code);
			Assert.Single(cdn.Requests);

			clock.Now = Start + ReleaseBuilds.FailurePause;
			Assert.True((await builds.GetBuildAsync(ZeroHour)).Ok);
			Assert.Equal(2, cdn.Requests.Count);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("http://cdn.example.org/genonline_zerohour.exe")]
		[InlineData("genonline_zerohour.exe")]
		public async Task WithoutAnHttpsUrlThereIsNoReleaseBuild(string? url)
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(url);

			Result<ReleaseBuildResponse> result = await builds.GetBuildAsync(ZeroHour);

			Assert.Equal(ErrorCodes.NotFound, result.Code);
			Assert.Empty(cdn.Requests);
		}

		[Fact]
		public async Task OnlyAnEnabledGameClientHasAReleaseBuild()
		{
			(ReleaseBuilds launcher, _, _, _) = Create(ExeUrl, Client(ZeroHour, ClientKinds.Launcher));
			(ReleaseBuilds game, _, _, _) = Create(ExeUrl);

			Assert.Equal(ErrorCodes.NotFound, (await launcher.GetBuildAsync(ZeroHour)).Code);
			Assert.Equal(ErrorCodes.NotFound, (await game.GetBuildAsync("genonline_unknown")).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await game.GetBuildAsync(null)).Code);
		}

		[Fact]
		public async Task ABuildNamedByUrlHasNoManifestSoNoBinaryGetsIt()
		{
			(ReleaseBuilds builds, _, _, _) = Create(ExeUrl);

			Assert.Equal(ErrorCodes.NotFound, (await builds.GetAsync(ZeroHour, ExecutableSha256)).Code);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("0d1e2f3a")]
		[InlineData("zz1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e")]
		[InlineData("0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e00")]
		public async Task AMissingOrMalformedHashIsInvalid(string? sha256)
		{
			(ReleaseBuilds builds, FakeCdn cdn, _, _) = Create(ExeUrl);

			Result<ReleaseBuildResponse> result = await builds.GetAsync(ZeroHour, sha256);

			Assert.Equal(ErrorCodes.InvalidArgument, result.Code);
			Assert.Empty(cdn.Requests);
		}
	}
}
