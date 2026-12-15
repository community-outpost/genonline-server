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

using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GenOnlineService.Tests
{
	public sealed class LeaderboardTlsTests : IDisposable
	{
		private const string Password = "pfx-pass-123";
		private readonly string m_dir = Directory.CreateTempSubdirectory("genonline-leaderboard-tls-").FullName;

		public void Dispose() => Directory.Delete(m_dir, recursive: true);

		private sealed class CaptureHandler : HttpMessageHandler
		{
			public readonly List<HttpRequestMessage> Requests = new();

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add(request);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
			}
		}

		private sealed class CaptureLogger : ILogger
		{
			public readonly List<string> Lines = new();
			public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
			public bool IsEnabled(LogLevel logLevel) => true;
			public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
				=> Lines.Add($"{formatter(state, exception)} {exception}");
		}

		private static X509Certificate2 Certificate(string subject, X509Certificate2? issuer = null, string? dns = null)
		{
			using RSA key = RSA.Create(2048);
			CertificateRequest request = new($"CN={subject}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			DateTimeOffset now = DateTimeOffset.UtcNow;
			if (issuer == null)
			{
				request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
				return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
			}

			if (dns != null)
			{
				SubjectAlternativeNameBuilder names = new();
				names.AddDnsName(dns);
				request.CertificateExtensions.Add(names.Build());
			}
			using X509Certificate2 signed = request.Create(issuer, now.AddDays(-1), now.AddDays(29), RandomNumberGenerator.GetBytes(8));
			return signed.CopyWithPrivateKey(key);
		}

		private string WritePfx(string name, X509Certificate2 certificate)
		{
			string path = Path.Combine(m_dir, name);
			File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, Password));
			return path;
		}

		private static IConfiguration Config(params (string Key, string? Value)[] tls)
		{
			var values = new Dictionary<string, string?>
			{
				["ExternalLeaderboards:PostUrl"] = "https://leaderboards.example/api/matches/ingest",
				["ExternalLeaderboards:GetUrl"] = "https://leaderboards.example/api/players/{playerId}/rating",
				["ExternalLeaderboards:PostToken"] = "post-token",
				["ExternalLeaderboards:GetToken"] = "get-token",
			};
			foreach ((string key, string? value) in tls)
				values["ExternalLeaderboards:Tls:" + key] = value;

			return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		}

		private static MatchHistory_Entry Match()
			=> new(42, 7, "lobby", true, "2026-12-01 10:00:00", "2026-12-01 10:20:00", "Tournament Desert", "maps/desert", "1v1",
				null, true, false, 10000, false, true, false, 310, 1, 2);

		[Fact]
		public void AConfiguredPfxCertificateIsOfferedByTheHandler()
		{
			using X509Certificate2 certificate = Certificate("genonline-client");
			IConfiguration config = Config(("ClientCertificatePath", WritePfx("client.pfx", certificate)), ("ClientCertificatePassword", Password));

			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(config);

			Assert.Equal(certificate.Thumbprint, Assert.Single(handler.SslOptions.ClientCertificates!.Cast<X509Certificate>()).GetCertHashString());
			X509Certificate selected = handler.SslOptions.LocalCertificateSelectionCallback!(this, "leaderboards.example", new X509CertificateCollection(), null, Array.Empty<string>());
			Assert.Equal(certificate.Thumbprint, selected.GetCertHashString());
			Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
		}

		[Fact]
		public void APemCertificateAndKeyAreOfferedByTheHandler()
		{
			using X509Certificate2 certificate = Certificate("genonline-client-pem");
			string certPath = Path.Combine(m_dir, "client.crt");
			string keyPath = Path.Combine(m_dir, "client.key");
			File.WriteAllText(certPath, certificate.ExportCertificatePem());
			File.WriteAllText(keyPath, certificate.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());

			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ClientCertificatePath", certPath), ("ClientKeyPath", keyPath)));

			X509Certificate offered = Assert.Single(handler.SslOptions.ClientCertificates!.Cast<X509Certificate>());
			Assert.Equal(certificate.Thumbprint, offered.GetCertHashString());
			Assert.True(((X509Certificate2)offered).HasPrivateKey);
		}

		[Fact]
		public void WithoutACertificateTheHandlerIsUnchanged()
		{
			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config());

			Assert.Null(handler.SslOptions.ClientCertificates);
			Assert.Null(handler.SslOptions.LocalCertificateSelectionCallback);
			Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
		}

		[Fact]
		public void AMissingCertificateFileFailsWithAClearError()
		{
			string missing = Path.Combine(m_dir, "missing.pfx");

			InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ClientCertificatePath", missing))));

			Assert.Contains("ExternalLeaderboards client certificate", error.Message);
			Assert.Contains(missing, error.Message);
		}

		[Fact]
		public void AWrongPasswordFailsWithAClearErrorThatHidesThePassword()
		{
			using X509Certificate2 certificate = Certificate("genonline-client");
			string path = WritePfx("client.pfx", certificate);

			InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ClientCertificatePath", path), ("ClientCertificatePassword", "wrong-pass-456"))));

			Assert.Contains("ExternalLeaderboards client certificate", error.Message);
			Assert.DoesNotContain("wrong-pass-456", error.ToString());
		}

		[Fact]
		public void ARewrittenCertificateFileIsPickedUpAndLoggedWithoutTheKey()
		{
			using X509Certificate2 first = Certificate("genonline-first");
			using X509Certificate2 second = Certificate("genonline-second");
			string path = WritePfx("client.pfx", first);
			var log = new CaptureLogger();
			LeaderboardClientCertificate certificate = LeaderboardClientCertificate.FromConfig(Config(("ClientCertificatePath", path), ("ClientCertificatePassword", Password)).GetSection("ExternalLeaderboards:Tls"), log)!;
			Assert.Equal(first.Thumbprint, certificate.Current.Thumbprint);

			WritePfx("client.pfx", second);

			Assert.Equal(second.Thumbprint, certificate.Current.Thumbprint);
			Assert.Contains(log.Lines, line => line.Contains(first.Thumbprint) && line.Contains("CN=genonline-first"));
			Assert.Contains(log.Lines, line => line.Contains(second.Thumbprint) && line.Contains("reloaded"));
			Assert.DoesNotContain(log.Lines, line => line.Contains(Password) || line.Contains("PRIVATE KEY"));
		}

		[Fact]
		public void ABrokenRewriteKeepsThePreviousCertificate()
		{
			using X509Certificate2 first = Certificate("genonline-first");
			string path = WritePfx("client.pfx", first);
			LeaderboardClientCertificate certificate = LeaderboardClientCertificate.FromConfig(Config(("ClientCertificatePath", path), ("ClientCertificatePassword", Password)).GetSection("ExternalLeaderboards:Tls"), new CaptureLogger())!;

			File.WriteAllText(path, "half written");

			Assert.Equal(first.Thumbprint, certificate.Current.Thumbprint);
		}

		[Fact]
		public void ARewriteWithTheSameFileTimeIsStillPickedUp()
		{
			using X509Certificate2 first = Certificate("genonline-first");
			using X509Certificate2 second = Certificate("genonline-second");
			string path = WritePfx("client.pfx", first);
			DateTime stamp = File.GetLastWriteTimeUtc(path);
			LeaderboardClientCertificate certificate = LeaderboardClientCertificate.FromConfig(Config(("ClientCertificatePath", path), ("ClientCertificatePassword", Password)).GetSection("ExternalLeaderboards:Tls"), new CaptureLogger())!;

			WritePfx("client.pfx", second);
			File.SetLastWriteTimeUtc(path, stamp);

			Assert.Equal(second.Thumbprint, certificate.Current.Thumbprint);
		}

		[Fact]
		public void ASecretMountSwapIsPickedUp()
		{
			// Kubernetes mounts tls.crt as a link to ..data/tls.crt and rotates by pointing ..data at a new directory.
			using X509Certificate2 first = Certificate("genonline-first");
			using X509Certificate2 second = Certificate("genonline-second");
			string mount = Path.Combine(m_dir, "mount");
			string firstDir = Path.Combine(mount, "..2026_12_01_first");
			string secondDir = Path.Combine(mount, "..2026_12_21_second");
			Directory.CreateDirectory(firstDir);
			Directory.CreateDirectory(secondDir);
			File.WriteAllBytes(Path.Combine(firstDir, "tls.pfx"), first.Export(X509ContentType.Pkcs12, Password));
			File.WriteAllBytes(Path.Combine(secondDir, "tls.pfx"), second.Export(X509ContentType.Pkcs12, Password));
			string data = Path.Combine(mount, "..data");
			string path = Path.Combine(mount, "tls.pfx");
			Directory.CreateSymbolicLink(data, firstDir);
			File.CreateSymbolicLink(path, Path.Combine("..data", "tls.pfx"));
			LeaderboardClientCertificate certificate = LeaderboardClientCertificate.FromConfig(Config(("ClientCertificatePath", path), ("ClientCertificatePassword", Password)).GetSection("ExternalLeaderboards:Tls"), new CaptureLogger())!;
			Assert.Equal(first.Thumbprint, certificate.Current.Thumbprint);

			Directory.Delete(data);
			Directory.CreateSymbolicLink(data, secondDir);

			Assert.Equal(second.Thumbprint, certificate.Current.Thumbprint);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task TheBearerHeaderIsTheSameWithOrWithoutACertificate(bool withCertificate)
		{
			using X509Certificate2 certificate = Certificate("genonline-client");
			IConfiguration config = withCertificate
				? Config(("ClientCertificatePath", WritePfx("client.pfx", certificate)), ("ClientCertificatePassword", Password))
				: Config();
			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(config);
			var capture = new CaptureHandler();
			using HttpClient client = new(capture);

			await ExternalLeaderboardsClient.PostMatchResultAsync(client, config, Match(), new Dictionary<long, int>());

			Assert.Equal(new AuthenticationHeaderValue("Bearer", "post-token"), Assert.Single(capture.Requests).Headers.Authorization);
		}

		[Fact]
		public void APinnedCaAcceptsOnlyServersItSigned()
		{
			using X509Certificate2 ca = Certificate("genonline-test-ca");
			using X509Certificate2 other = Certificate("other-ca");
			using X509Certificate2 server = Certificate("leaderboards.example", ca, "leaderboards.example");
			using X509Certificate2 stranger = Certificate("leaderboards.example", other, "leaderboards.example");
			string caPath = Path.Combine(m_dir, "ca.crt");
			File.WriteAllText(caPath, ca.ExportCertificatePem());

			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCaPath", caPath)));
			RemoteCertificateValidationCallback validate = handler.SslOptions.RemoteCertificateValidationCallback!;

			Assert.True(validate(this, server, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.False(validate(this, stranger, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.False(validate(this, server, null, SslPolicyErrors.RemoteCertificateNameMismatch));
			Assert.False(validate(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
		}

		// A self-signed server certificate as an integration would make it: no CA flag, its own host name only.
		private static X509Certificate2 SelfSignedServer(string dns)
		{
			using RSA key = RSA.Create(2048);
			CertificateRequest request = new($"CN={dns}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			SubjectAlternativeNameBuilder names = new();
			names.AddDnsName(dns);
			request.CertificateExtensions.Add(names.Build());
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			DateTimeOffset now = DateTimeOffset.UtcNow;
			return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(365));
		}

		private string WritePem(string name, params X509Certificate2[] certificates)
		{
			string path = Path.Combine(m_dir, name);
			File.WriteAllText(path, string.Concat(certificates.Select(c => c.ExportCertificatePem() + "\n")));
			return path;
		}

		[Fact]
		public void APinnedSelfSignedServerIsTheOnlyOneAccepted()
		{
			using X509Certificate2 pinned = SelfSignedServer("leaderboards.example");
			using X509Certificate2 stranger = SelfSignedServer("leaderboards.example");
			string path = WritePem("server.pem", pinned);

			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", path)));
			RemoteCertificateValidationCallback validate = handler.SslOptions.RemoteCertificateValidationCallback!;

			Assert.True(validate(this, pinned, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.True(validate(this, pinned, null, SslPolicyErrors.None));
			Assert.False(validate(this, stranger, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.False(validate(this, stranger, null, SslPolicyErrors.None));
			Assert.False(validate(this, pinned, null, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.False(validate(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
		}

		[Fact]
		public void TwoPinnedCertificatesOverlapDuringARotation()
		{
			using X509Certificate2 old = SelfSignedServer("leaderboards.example");
			using X509Certificate2 next = SelfSignedServer("leaderboards.example");
			string path = WritePem("server.pem", old);
			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", path)));
			RemoteCertificateValidationCallback validate = handler.SslOptions.RemoteCertificateValidationCallback!;
			Assert.False(validate(this, next, null, SslPolicyErrors.RemoteCertificateChainErrors));

			WritePem("server.pem", old, next);
			Assert.True(validate(this, old, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.True(validate(this, next, null, SslPolicyErrors.RemoteCertificateChainErrors));

			WritePem("server.pem", next);
			Assert.False(validate(this, old, null, SslPolicyErrors.RemoteCertificateChainErrors));
			Assert.True(validate(this, next, null, SslPolicyErrors.RemoteCertificateChainErrors));
		}

		[Fact]
		public void ABrokenPinRewriteKeepsThePreviousPins()
		{
			using X509Certificate2 pinned = SelfSignedServer("leaderboards.example");
			string path = WritePem("server.pem", pinned);
			using SocketsHttpHandler handler = ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", path)));

			File.WriteAllText(path, "half written");

			Assert.True(handler.SslOptions.RemoteCertificateValidationCallback!(this, pinned, null, SslPolicyErrors.RemoteCertificateChainErrors));
		}

		[Fact]
		public void PinsAndAServerCaTogetherFailWithAClearError()
		{
			using X509Certificate2 pinned = SelfSignedServer("leaderboards.example");
			string path = WritePem("server.pem", pinned);
			string caPath = WritePem("ca.crt", pinned);

			InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", path), ("ServerCaPath", caPath))));

			Assert.Contains("not both", error.Message);
		}

		[Fact]
		public void AnEmptyOrMissingPinFileFailsWithAClearError()
		{
			string empty = WritePem("server.pem");
			string missing = Path.Combine(m_dir, "missing.pem");

			Assert.Contains("hold no certificate", Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", empty)))).Message);
			Assert.Contains("could not be loaded", Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCertificatePath", missing)))).Message);
		}

		[Fact]
		public void AnEmptyCaFileFailsWithAClearError()
		{
			string caPath = Path.Combine(m_dir, "ca.crt");
			File.WriteAllText(caPath, "");

			InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ExternalLeaderboardsClient.CreateLeaderboardsHandler(Config(("ServerCaPath", caPath))));

			Assert.Contains("ExternalLeaderboards server CA", error.Message);
		}
	}
}
