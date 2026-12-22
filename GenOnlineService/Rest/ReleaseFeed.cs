/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2026  GeneralsOnline Development Team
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


using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math.EC.Rfc8032;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	// The bucket the launcher installs releases from: a signed pointer per channel names a release, its signed manifest lists
	// the files, and each file is a zstd object named by its SHA-256
	public sealed class ReleaseFeed
	{
		public const string SettingsSection = "ReleaseFeed";
		public const string Prefix = "v1";
		public const int Format = 1;
		public const int DisabledFormat = 2;
		// The limits of the launcher for a channel pointer, a release manifest and a signature
		public const long PointerLimit = 64 * 1024;
		public const long ManifestLimit = 16L * 1024 * 1024;
		public const long SignatureLimit = 16 * 1024;

		public TimeSpan DocumentTimeout { get; init; } = TimeSpan.FromSeconds(15);
		public TimeSpan ObjectTimeout { get; init; } = TimeSpan.FromMinutes(2);

		private readonly HttpClient m_http;

		public ReleaseFeed(HttpClient http)
		{
			m_http = http;
		}

		// Platforms names the platform folders of the clients built for another system, such as darwin-aarch64
		public sealed record Settings(IReadOnlyList<Uri> BaseUrls, string Channel, IReadOnlyList<MinisignKey> Keys, IReadOnlyList<string>? Platforms = null)
		{
			public bool Usable => BaseUrls.Count > 0 && Keys.Count > 0;
		}

		public static Settings Read(IConfiguration config)
		{
			IConfigurationSection section = config.GetSection(SettingsSection);
			List<Uri> bases = [];
			foreach (string? url in section.GetSection("base_urls").Get<string?[]>() ?? [])
			{
				string trimmed = url?.Trim() ?? "";
				if (trimmed.Length == 0)
				{
					continue;
				}
				if (!trimmed.EndsWith('/'))
				{
					trimmed += "/";
				}
				if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed) && parsed.Scheme == Uri.UriSchemeHttps && !bases.Contains(parsed))
				{
					bases.Add(parsed);
				}
			}

			List<MinisignKey> keys = [];
			foreach (string? key in section.GetSection("content_keys").Get<string?[]>() ?? [])
			{
				MinisignKey? parsed = MinisignKey.Parse(key);
				if (parsed != null)
				{
					keys.Add(parsed);
				}
			}

			List<string> platforms = [];
			foreach (string? platform in section.GetSection("platforms").Get<string?[]>() ?? [])
			{
				string trimmed = platform?.Trim() ?? "";
				if (IsToken(trimmed) && !platforms.Contains(trimmed))
				{
					platforms.Add(trimmed);
				}
			}

			string channel = section.GetValue<string>("channel")?.Trim() ?? "";
			return new Settings(bases, IsToken(channel) ? channel : "live", keys, platforms);
		}

		public sealed record Pointer
		{
			[JsonPropertyName("format")]
			public int Format { get; init; }
			[JsonPropertyName("release")]
			public string Release { get; init; } = "";
			[JsonPropertyName("manifest_sha256")]
			public string ManifestSha256 { get; init; } = "";
			[JsonPropertyName("sequence")]
			public ulong Sequence { get; init; }
			[JsonPropertyName("disabled")]
			public bool Disabled { get; init; }
			// The time after which the pointer is no longer valid, when the publisher sets one
			[JsonPropertyName("expires")]
			public DateTimeOffset? Expires { get; init; }
		}

		public sealed record FileEntry
		{
			[JsonPropertyName("path")]
			public string Path { get; init; } = "";
			[JsonPropertyName("sha256")]
			public string Sha256 { get; init; } = "";
			[JsonPropertyName("size")]
			public long Size { get; init; }
		}

		public sealed record Manifest
		{
			[JsonPropertyName("format")]
			public int Format { get; init; }
			[JsonPropertyName("game")]
			public string Game { get; init; } = "";
			[JsonPropertyName("release")]
			public string Release { get; init; } = "";
			[JsonPropertyName("files")]
			public List<FileEntry> Files { get; init; } = [];
		}

		// No content host has the object
		public sealed class NotPublishedException(string key) : Exception($"{key} is not published");

		// The documents of the Windows client have no platform folder
		private static string FolderOf(string? platform)
		{
			return platform == null ? "" : platform + "/";
		}

		// The pointer of the channel of a game, or null when the channel has none. A turned off channel has a pointer with Disabled set.
		public async Task<Pointer?> ReadPointerAsync(Settings settings, string game, string? platform = null)
		{
			byte[] bytes;
			try
			{
				bytes = await ReadSignedAsync(settings, $"{Prefix}/channels/{settings.Channel}/{FolderOf(platform)}{game}.json", PointerLimit);
			}
			catch (NotPublishedException)
			{
				return null;
			}

			Pointer pointer = JsonSerializer.Deserialize<Pointer>(bytes) ?? throw new InvalidDataException("The channel pointer is empty");
			if (pointer.Format == DisabledFormat && pointer.Disabled)
			{
				return pointer;
			}
			if (pointer.Format != Format || !IsToken(pointer.Release) || !IsSha256(pointer.ManifestSha256))
			{
				throw new InvalidDataException($"The channel pointer of {game} is not valid");
			}
			return pointer;
		}

		public async Task<Manifest> ReadManifestAsync(Settings settings, string game, Pointer pointer, string? platform = null)
		{
			byte[] bytes = await ReadSignedAsync(settings, $"{Prefix}/releases/{FolderOf(platform)}{game}/{pointer.Release}/manifest.json", ManifestLimit);
			if (!String.Equals(Convert.ToHexString(SHA256.HashData(bytes)), pointer.ManifestSha256, StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException($"The manifest of {game} {pointer.Release} is not the one its pointer names");
			}

			Manifest manifest = JsonSerializer.Deserialize<Manifest>(bytes) ?? throw new InvalidDataException("The manifest is empty");
			if (manifest.Format != Format || manifest.Game != game || manifest.Release != pointer.Release)
			{
				throw new InvalidDataException($"The manifest of {game} {pointer.Release} is not valid");
			}
			return manifest;
		}

		// The file of a manifest entry, unpacked from its zstd object into a stream that deletes itself on close
		public async Task<Stream> ReadFileAsync(Settings settings, FileEntry entry, long maxSize)
		{
			if (!IsSha256(entry.Sha256) || entry.Size < 0 || entry.Size > maxSize)
			{
				throw new InvalidDataException($"The manifest entry of {entry.Path} is not valid");
			}

			string key = $"{Prefix}/store/{entry.Sha256.ToLowerInvariant()}";
			// A zstd object is never much larger than its content, so the object is capped by the manifest size
			long packedLimit = Math.Min(maxSize, entry.Size + (entry.Size >> 7) + 1024);
			await using FileStream packed = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
			await ReadIntoAsync(settings, key, packedLimit, packed, ObjectTimeout);
			packed.Position = 0;
			FileStream file = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
			try
			{
				using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
				using (ZstdSharp.DecompressionStream unpacked = new ZstdSharp.DecompressionStream(packed, leaveOpen: true))
				{
					byte[] buffer = new byte[81920];
					int read;
					while ((read = await unpacked.ReadAsync(buffer)) > 0)
					{
						if (file.Length + read > entry.Size)
						{
							throw new InvalidDataException($"{entry.Path} unpacks to more than its {entry.Size} bytes");
						}
						sha256.AppendData(buffer, 0, read);
						await file.WriteAsync(buffer.AsMemory(0, read));
					}
				}
				if (file.Length != entry.Size || !String.Equals(Convert.ToHexString(sha256.GetHashAndReset()), entry.Sha256, StringComparison.OrdinalIgnoreCase))
				{
					throw new InvalidDataException($"{entry.Path} does not match its manifest entry");
				}
				file.Position = 0;
				return file;
			}
			catch
			{
				await file.DisposeAsync();
				throw;
			}
		}

		private async Task<byte[]> ReadSignedAsync(Settings settings, string key, long limit)
		{
			byte[] document = await ReadAsync(settings, key, limit);
			byte[] signature = await ReadAsync(settings, key + ".minisig", SignatureLimit);
			if (!MinisignKey.Verify(settings.Keys, document, Encoding.UTF8.GetString(signature)))
			{
				throw new InvalidDataException($"No content key signed {key}");
			}
			return document;
		}

		private async Task<byte[]> ReadAsync(Settings settings, string key, long limit)
		{
			using MemoryStream copy = new MemoryStream();
			await ReadIntoAsync(settings, key, limit, copy, DocumentTimeout);
			return copy.ToArray();
		}

		// Tries the hosts in order, each within the timeout. A host that answers that the object does not exist counts as one vote for unpublished.
		// Any other failure, a 403 included, is an error so that it never reads as an unpublished object.
		private async Task ReadIntoAsync(Settings settings, string key, long limit, Stream destination, TimeSpan timeout)
		{
			Exception? last = null;
			int missing = 0;
			foreach (Uri baseUrl in settings.BaseUrls)
			{
				destination.SetLength(0);
				using CancellationTokenSource cancel = new CancellationTokenSource(timeout);
				try
				{
					using HttpResponseMessage response = await m_http.GetAsync(new Uri(baseUrl, key), HttpCompletionOption.ResponseHeadersRead, cancel.Token);
					if (response.StatusCode == HttpStatusCode.NotFound)
					{
						missing++;
						last = new NotPublishedException(key);
						continue;
					}
					response.EnsureSuccessStatusCode();
					if (response.Content.Headers.ContentLength > limit)
					{
						throw new InvalidDataException($"{key} is larger than {limit} bytes");
					}

					await using Stream body = await response.Content.ReadAsStreamAsync(cancel.Token);
					byte[] buffer = new byte[81920];
					int read;
					while ((read = await body.ReadAsync(buffer, cancel.Token)) > 0)
					{
						if (destination.Length + read > limit)
						{
							throw new InvalidDataException($"{key} is larger than {limit} bytes");
						}
						await destination.WriteAsync(buffer.AsMemory(0, read), cancel.Token);
					}
					return;
				}
				catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException || ex is IOException || ex is InvalidDataException)
				{
					last = ex;
				}
			}

			if (missing == settings.BaseUrls.Count)
			{
				throw new NotPublishedException(key);
			}
			throw last ?? new InvalidOperationException("No content host is configured");
		}

		// A release, channel or game name names a folder of the bucket, so it is a plain token
		public static bool IsToken(string value)
		{
			return value.Length is >= 1 and <= 64 && value[0] != '.' && value.All(c => Char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');
		}

		private static bool IsSha256(string value)
		{
			return value.Length == 64 && value.All(Char.IsAsciiHexDigit);
		}
	}

	// A minisign public key, read like the launcher reads its content keys: the base64 of the key file
	public sealed class MinisignKey
	{
		public byte[] KeyId { get; }
		public byte[] PublicKey { get; }

		private MinisignKey(byte[] keyId, byte[] publicKey)
		{
			KeyId = keyId;
			PublicKey = publicKey;
		}

		public static MinisignKey? Parse(string? base64File)
		{
			try
			{
				string text = Encoding.UTF8.GetString(Convert.FromBase64String(base64File?.Trim() ?? ""));
				string? line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("untrusted comment:", StringComparison.Ordinal));
				byte[] key = Convert.FromBase64String(line ?? "");
				if (key.Length != 42 || key[0] != (byte)'E' || key[1] != (byte)'d')
				{
					return null;
				}
				return new MinisignKey(key[2..10], key[10..42]);
			}
			catch (FormatException)
			{
				return null;
			}
		}

		// A signature of the prehashed (ED) or the legacy (Ed) algorithm by one of the keys, with its trusted comment signed too
		public static bool Verify(IReadOnlyList<MinisignKey> keys, byte[] data, string signatureFile)
		{
			string[] lines = signatureFile.Replace("\r", "").Split('\n');
			if (lines.Length < 4 || !lines[0].StartsWith("untrusted comment:", StringComparison.Ordinal) || !lines[2].StartsWith("trusted comment: ", StringComparison.Ordinal))
			{
				return false;
			}

			byte[] signature;
			byte[] global;
			try
			{
				signature = Convert.FromBase64String(lines[1].Trim());
				global = Convert.FromBase64String(lines[3].Trim());
			}
			catch (FormatException)
			{
				return false;
			}
			if (signature.Length != 74 || global.Length != 64 || signature[0] != (byte)'E' || (signature[1] != (byte)'D' && signature[1] != (byte)'d'))
			{
				return false;
			}

			MinisignKey? key = keys.FirstOrDefault(k => k.KeyId.AsSpan().SequenceEqual(signature.AsSpan(2, 8)));
			if (key == null)
			{
				return false;
			}

			byte[] message = data;
			if (signature[1] == (byte)'D')
			{
				Blake2bDigest blake2b = new Blake2bDigest(512);
				blake2b.BlockUpdate(data, 0, data.Length);
				message = new byte[64];
				blake2b.DoFinal(message, 0);
			}

			byte[] signatureBytes = signature[10..74];
			if (!Ed25519.Verify(signatureBytes, 0, key.PublicKey, 0, message, 0, message.Length))
			{
				return false;
			}

			byte[] trusted = [.. signatureBytes, .. Encoding.UTF8.GetBytes(lines[2]["trusted comment: ".Length..])];
			return Ed25519.Verify(global, 0, key.PublicKey, 0, trusted, 0, trusted.Length);
		}
	}
}
