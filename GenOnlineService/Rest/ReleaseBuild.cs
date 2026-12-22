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

using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;

namespace GenOnlineService.Rest
{
	[ApiFixture("get-release_build.response")]
	public sealed record ReleaseBuildResponse
	{
		public string Client { get; init; } = "";
		public string FileName { get; init; } = "";
		public long Size { get; init; }
		// The checksum of the file bytes alone, the game adds its version and SkirmishScripts.scb to it
		public uint Crc { get; init; }
		public string Sha256 { get; init; } = "";
	}

	// The executable of the Windows release of a game client, so a build for another platform presents the same checksum.
	// A URL in ReleaseBuilds names the file by hand. Without one, the release the launcher installs from the release feed is used.
	// A binary built for another platform is the client file of the live manifest of its platform folder in the feed, when that manifest is of the live Windows release.
	public sealed class ReleaseBuilds
	{
		public const string SettingsSection = "ReleaseBuilds";
		public const long MaxFileSize = 512L * 1024 * 1024;

		public static readonly TimeSpan FailurePause = TimeSpan.FromMinutes(1);
		public static readonly TimeSpan PointerRefresh = TimeSpan.FromMinutes(5);
		public static readonly TimeSpan MaxFailurePause = TimeSpan.FromMinutes(30);

		private static readonly ILogger s_log = AppLog.For(typeof(ReleaseBuilds));

		private static readonly Lazy<HttpClient> s_httpClient = new Lazy<HttpClient>(() => new HttpClient
		{
			Timeout = TimeSpan.FromMinutes(5)
		}, true);

		private readonly IConfiguration m_config;
		private readonly HttpClient m_http;
		private readonly TimeProvider m_time;
		private readonly Func<string, RegisteredClient?> m_findEnabled;
		private readonly ReleaseFeed m_feed;

		private readonly SemaphoreSlim m_readLock = new SemaphoreSlim(1, 1);
		private readonly ConcurrentDictionary<string, ReleaseBuildResponse> m_builds = new(StringComparer.Ordinal);
		private DateTime m_pausedUntil = DateTime.MinValue;
		private readonly ConcurrentDictionary<string, FeedState> m_feedStates = new(StringComparer.Ordinal);

		public ReleaseBuilds(IConfiguration config) : this(config, s_httpClient.Value, TimeProvider.System, id => ClientRegistry.FindEnabled(id))
		{
		}

		internal ReleaseBuilds(IConfiguration config, HttpClient http, TimeProvider time, Func<string, RegisteredClient?> findEnabled)
		{
			m_config = config;
			m_http = http;
			m_time = time;
			m_findEnabled = findEnabled;
			m_feed = new ReleaseFeed(http);
		}

		public static string? UrlOf(IConfiguration config, string clientID)
		{
			string? url = config.GetValue<string>(SettingsSection + ":" + clientID)?.Trim();
			return Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && parsed.Scheme == Uri.UriSchemeHttps ? url : null;
		}

		public static bool IsSha256(string? value)
		{
			return value != null && value.Length == 64 && value.All(Uri.IsHexDigit);
		}

		// Only a binary registered for the release gets its checksum
		public Task<Result<ReleaseBuildResponse>> GetAsync(string? clientID, string? sha256, CancellationToken cancellationToken = default)
		{
			if (!String.IsNullOrEmpty(clientID) && !IsSha256(sha256))
			{
				return Task.FromResult<Result<ReleaseBuildResponse>>(Result.Invalid("sha256"));
			}
			return GetBuildAsync(clientID, sha256?.ToLowerInvariant(), cancellationToken);
		}

		internal Task<Result<ReleaseBuildResponse>> GetBuildAsync(string? clientID, CancellationToken cancellationToken = default)
		{
			return GetBuildAsync(clientID, null, cancellationToken);
		}

		// Without a binary the build is returned to anyone, which only the tests ask for
		private async Task<Result<ReleaseBuildResponse>> GetBuildAsync(string? clientID, string? binary, CancellationToken cancellationToken)
		{
			if (String.IsNullOrEmpty(clientID))
			{
				return Result.Invalid("client");
			}

			RegisteredClient? client = m_findEnabled(clientID);
			if (client == null || client.Kind != ClientKinds.Game)
			{
				return Result.NotFound("client");
			}

			string? url = UrlOf(m_config, clientID);
			if (url == null)
			{
				return GetFromFeed(client, binary);
			}
			// A build named by URL has no platform feed, so no binary is registered for it
			if (binary != null)
			{
				return Result.NotFound("release_build");
			}

			string key = clientID + " " + url;
			if (m_builds.TryGetValue(key, out ReleaseBuildResponse? known))
			{
				return Result.Success(known);
			}

			await m_readLock.WaitAsync(cancellationToken);
			try
			{
				return await ReadOnceAsync(key, clientID, url);
			}
			finally
			{
				m_readLock.Release();
			}
		}

		// A request never waits on the network: it gets the build read last while a background refresh keeps it current
		private Result<ReleaseBuildResponse> GetFromFeed(RegisteredClient client, string? binary)
		{
			ReleaseFeed.Settings settings = ReleaseFeed.Read(m_config);
			if (!settings.Usable || !ReleaseFeed.IsToken(client.Game))
			{
				return Result.NotFound("release_build");
			}

			FeedState state = m_feedStates.GetOrAdd(client.ClientID + " " + settings.Channel, _ => new FeedState());
			lock (state)
			{
				if (state.Refresh == null && m_time.GetUtcNow().UtcDateTime >= state.NextRefresh)
				{
					state.Refresh = Task.Run(() => RefreshFeedAsync(state, client, settings));
				}

				if (!state.Loaded)
				{
					return Result.Fail(RestCodes.ServiceUnavailable);
				}
				if (state.Build == null || (binary != null && !state.Binaries.Contains(binary)))
				{
					return Result.NotFound("release_build");
				}
				return Result.Success(state.Build);
			}
		}

		// Waits for the refreshes running now
		internal Task SettleAsync()
		{
			return Task.WhenAll(m_feedStates.Values.Select(state => { lock (state) { return state.Refresh ?? Task.CompletedTask; } }));
		}

		// The pointer is read again every few minutes, and the executable only when the pointer names another manifest.
		// Only a feed that was read and verified changes the build. Any other outcome keeps the build read last and retries after a growing pause.
		private async Task RefreshFeedAsync(FeedState state, RegisteredClient client, ReleaseFeed.Settings settings)
		{
			try
			{
				ReleaseFeed.Pointer? pointer = await m_feed.ReadPointerAsync(settings, client.Game);
				if (pointer == null)
				{
					// Not signed, so it clears nothing that was verified before
					if (state.Build != null)
					{
						throw new InvalidDataException($"The {settings.Channel} channel of {client.Game} has no pointer now");
					}
					Commit(state, null, state.Sequence);
					s_log.LogInformation("The {Channel} channel of {Game} has no pointer, so {ClientID} has no release build", settings.Channel, client.Game, client.ClientID);
					return;
				}
				if (pointer.Sequence < state.Sequence)
				{
					throw new InvalidDataException($"The pointer of {client.Game} has sequence {pointer.Sequence} after {state.Sequence}");
				}
				if (pointer.Expires <= m_time.GetUtcNow())
				{
					throw new InvalidDataException($"The pointer of {client.Game} expired at {pointer.Expires:u}");
				}
				if (pointer.Disabled)
				{
					Commit(state, null, pointer.Sequence);
					s_log.LogInformation("The {Channel} channel of {Game} is turned off, so {ClientID} has no release build", settings.Channel, client.Game, client.ClientID);
					return;
				}

				string buildKey = client.ClientID + " " + pointer.ManifestSha256.ToLowerInvariant();
				if (!m_builds.TryGetValue(buildKey, out ReleaseBuildResponse? build))
				{
					ReleaseFeed.Manifest manifest = await m_feed.ReadManifestAsync(settings, client.Game, pointer);
					string name = client.ClientID + ".exe";
					List<ReleaseFeed.FileEntry> entries = manifest.Files.Where(file => String.Equals(file.Path, name, StringComparison.OrdinalIgnoreCase)).ToList();
					if (entries.Count != 1)
					{
						throw new InvalidDataException($"The manifest of {client.Game} {pointer.Release} lists {entries.Count} files named {name}");
					}

					await using (Stream executable = await m_feed.ReadFileAsync(settings, entries[0], MaxFileSize))
					{
						build = Fingerprint(client.ClientID, entries[0].Path, executable);
					}
					m_builds[buildKey] = build;
					s_log.LogInformation("Release build of {ClientID} from release {Release} (sequence {Sequence}): {FileName}, {Size} bytes, CRC {Crc}, SHA-256 {Sha256}", client.ClientID, pointer.Release, pointer.Sequence, build.FileName, build.Size, build.Crc, build.Sha256);
				}

				Commit(state, build, pointer.Sequence, Registered(state, settings, pointer.Release));
				await RefreshPlatformsAsync(state, client, settings, pointer.Release);
			}
			catch (Exception ex)
			{
				TimeSpan pause;
				lock (state)
				{
					state.Failures++;
					pause = TimeSpan.FromTicks(Math.Min(FailurePause.Ticks << Math.Min(state.Failures - 1, 5), MaxFailurePause.Ticks));
					state.NextRefresh = m_time.GetUtcNow().UtcDateTime + pause;
				}
				// One line per attempt, and the attempts are spaced by the pause
				s_log.LogWarning(ex, "Could not read the release build of {ClientID} from the release feed, so the build read last stays and the next try is in {Pause}", client.ClientID, pause);
			}
			finally
			{
				lock (state)
				{
					state.Refresh = null;
				}
			}
		}

		// Runs after the Windows build is committed, and a platform that cannot be read keeps the binary read last
		private async Task RefreshPlatformsAsync(FeedState state, RegisteredClient client, ReleaseFeed.Settings settings, string release)
		{
			foreach (string platform in settings.Platforms ?? [])
			{
				PlatformState known = state.Platforms.GetValueOrDefault(platform) ?? new PlatformState();
				try
				{
					state.Platforms[platform] = await ReadPlatformAsync(known, client, settings, platform);
				}
				catch (Exception ex)
				{
					s_log.LogWarning(ex, "Could not read the {Platform} client of {ClientID} from the release feed, so its binary read last stays", platform, client.ClientID);
					continue;
				}

				IReadOnlySet<string> binaries = Registered(state, settings, release);
				lock (state)
				{
					state.Binaries = binaries;
				}
			}
		}

		private static IReadOnlySet<string> Registered(FeedState state, ReleaseFeed.Settings settings, string release)
		{
			IReadOnlyList<string> platforms = settings.Platforms ?? [];
			return state.Platforms
				.Where(entry => platforms.Contains(entry.Key) && entry.Value.Binary != null && entry.Value.Release == release)
				.Select(entry => entry.Value.Binary!)
				.ToHashSet(StringComparer.Ordinal);
		}

		private async Task<PlatformState> ReadPlatformAsync(PlatformState known, RegisteredClient client, ReleaseFeed.Settings settings, string platform)
		{
			ReleaseFeed.Pointer? pointer = await m_feed.ReadPointerAsync(settings, client.Game, platform);
			if (pointer == null)
			{
				// Not signed, so it clears nothing that was verified before
				if (known.Binary != null)
				{
					throw new InvalidDataException($"The {settings.Channel} channel of {platform}/{client.Game} has no pointer now");
				}
				return known;
			}
			if (pointer.Sequence < known.Sequence)
			{
				throw new InvalidDataException($"The pointer of {platform}/{client.Game} has sequence {pointer.Sequence} after {known.Sequence}");
			}
			if (pointer.Expires <= m_time.GetUtcNow())
			{
				throw new InvalidDataException($"The pointer of {platform}/{client.Game} expired at {pointer.Expires:u}");
			}
			if (pointer.Disabled)
			{
				return new PlatformState { Sequence = pointer.Sequence };
			}
			if (String.Equals(known.ManifestSha256, pointer.ManifestSha256, StringComparison.OrdinalIgnoreCase))
			{
				return known with { Sequence = pointer.Sequence };
			}

			ReleaseFeed.Manifest manifest = await m_feed.ReadManifestAsync(settings, client.Game, pointer, platform);
			string name = platform.StartsWith("windows-", StringComparison.Ordinal) ? client.ClientID + ".exe" : client.ClientID;
			List<ReleaseFeed.FileEntry> entries = manifest.Files.Where(file => String.Equals(file.Path, name, StringComparison.OrdinalIgnoreCase)).ToList();
			if (entries.Count != 1 || !IsSha256(entries[0].Sha256))
			{
				throw new InvalidDataException($"The manifest of {platform}/{client.Game} {pointer.Release} lists {entries.Count} valid files named {name}");
			}

			string binary = entries[0].Sha256.ToLowerInvariant();
			s_log.LogInformation("{Platform} binary of {ClientID} from release {Release} (sequence {Sequence}): SHA-256 {Sha256}", platform, client.ClientID, pointer.Release, pointer.Sequence, binary);
			return new PlatformState { Sequence = pointer.Sequence, ManifestSha256 = pointer.ManifestSha256, Release = pointer.Release, Binary = binary };
		}

		private void Commit(FeedState state, ReleaseBuildResponse? build, ulong sequence, IReadOnlySet<string>? binaries = null)
		{
			lock (state)
			{
				state.Build = build;
				state.Binaries = binaries ?? FeedState.NoBinaries;
				state.Loaded = true;
				state.Sequence = sequence;
				state.Failures = 0;
				state.NextRefresh = m_time.GetUtcNow().UtcDateTime + PointerRefresh;
			}
		}

		private sealed class FeedState
		{
			public static readonly IReadOnlySet<string> NoBinaries = new HashSet<string>();

			public ReleaseBuildResponse? Build;
			// The platform binaries registered for the release of Build
			public IReadOnlySet<string> Binaries = NoBinaries;
			public bool Loaded;
			// The highest sequence of a verified pointer, which no later pointer may fall below
			public ulong Sequence;
			public DateTime NextRefresh = DateTime.MinValue;
			public int Failures;
			public Task? Refresh;
			// Only the refresh running now reads and writes it
			public readonly Dictionary<string, PlatformState> Platforms = new(StringComparer.Ordinal);
		}

		private sealed record PlatformState
		{
			public ulong Sequence { get; init; }
			public string? ManifestSha256 { get; init; }
			public string? Release { get; init; }
			public string? Binary { get; init; }
		}

		// The download serves every waiting request, so the cancellation of one request never stops it
		private async Task<Result<ReleaseBuildResponse>> ReadOnceAsync(string key, string clientID, string url)
		{
			if (m_builds.TryGetValue(key, out ReleaseBuildResponse? known))
			{
				return Result.Success(known);
			}

			DateTime now = m_time.GetUtcNow().UtcDateTime;
			if (now < m_pausedUntil)
			{
				return Result.Fail(RestCodes.ServiceUnavailable);
			}

			try
			{
				ReleaseBuildResponse build = await ReadAsync(clientID, url);
				m_builds[key] = build;
				s_log.LogInformation("Release build of {ClientID}: {FileName}, {Size} bytes, CRC {Crc}, SHA-256 {Sha256}", clientID, build.FileName, build.Size, build.Crc, build.Sha256);
				return Result.Success(build);
			}
			catch (Exception ex)
			{
				m_pausedUntil = now + FailurePause;
				s_log.LogWarning(ex, "Could not read the release build of {ClientID} from {Url}", clientID, url);
				return Result.Fail(RestCodes.ServiceUnavailable);
			}
		}

		private async Task<ReleaseBuildResponse> ReadAsync(string clientID, string url)
		{
			using HttpResponseMessage response = await m_http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
			response.EnsureSuccessStatusCode();
			if (response.Content.Headers.ContentLength > MaxFileSize)
			{
				throw new InvalidDataException($"The release file is larger than {MaxFileSize} bytes");
			}

			await using FileStream file = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
			await using (Stream body = await response.Content.ReadAsStreamAsync())
			{
				await CopyAsync(body, file);
			}
			file.Position = 0;

			return IsZip(file) ? FromZip(clientID, file) : Fingerprint(clientID, Path.GetFileName(new Uri(url).AbsolutePath), file);
		}

		private static async Task CopyAsync(Stream source, Stream destination)
		{
			byte[] buffer = new byte[81920];
			int read;
			while ((read = await source.ReadAsync(buffer)) > 0)
			{
				if (destination.Length + read > MaxFileSize)
				{
					throw new InvalidDataException($"The release file is larger than {MaxFileSize} bytes");
				}
				await destination.WriteAsync(buffer.AsMemory(0, read));
			}
		}

		private static bool IsZip(Stream file)
		{
			Span<byte> magic = stackalloc byte[4];
			int read = file.Read(magic);
			file.Position = 0;
			return read == 4 && magic[0] == (byte)'P' && magic[1] == (byte)'K' && magic[2] == 3 && magic[3] == 4;
		}

		// A release archive carries the executable under the name of its client, in any folder
		internal static ReleaseBuildResponse FromZip(string clientID, Stream archive)
		{
			string name = clientID + ".exe";
			using ZipArchive zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
			List<ZipArchiveEntry> entries = zip.Entries.Where(entry => String.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
			if (entries.Count != 1)
			{
				throw new InvalidDataException($"The release archive holds {entries.Count} files named {name}");
			}
			if (entries[0].Length > MaxFileSize)
			{
				throw new InvalidDataException($"{name} in the release archive is larger than {MaxFileSize} bytes");
			}

			using Stream executable = entries[0].Open();
			return Fingerprint(clientID, entries[0].Name, executable);
		}

		internal static ReleaseBuildResponse Fingerprint(string clientID, string fileName, Stream executable)
		{
			using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			byte[] buffer = new byte[81920];
			byte[] header = new byte[2];
			long size = 0;
			uint crc = 0;
			int read;
			while ((read = executable.Read(buffer, 0, buffer.Length)) > 0)
			{
				for (int i = 0; i < read && size + i < header.Length; i++)
				{
					header[size + i] = buffer[i];
				}
				crc = AddToCrc(crc, buffer.AsSpan(0, read));
				sha256.AppendData(buffer, 0, read);
				size += read;
			}

			if (size < header.Length || header[0] != (byte)'M' || header[1] != (byte)'Z')
			{
				throw new InvalidDataException($"{fileName} is not a Windows executable");
			}

			return new ReleaseBuildResponse
			{
				Client = clientID,
				FileName = fileName,
				Size = size,
				Crc = crc,
				Sha256 = Convert.ToHexStringLower(sha256.GetHashAndReset())
			};
		}

		// CRC::computeCRC of the game
		internal static uint AddToCrc(uint crc, ReadOnlySpan<byte> bytes)
		{
			foreach (byte value in bytes)
			{
				crc = (crc << 1) + value + (crc >> 31);
			}
			return crc;
		}
	}
}
