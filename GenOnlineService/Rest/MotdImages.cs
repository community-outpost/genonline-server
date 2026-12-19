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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GenOnlineService.Rest
{
	public sealed record MotdImageResponse
	{
		public string Id { get; init; } = "";
		public int Width { get; init; }
		public int Height { get; init; }
	}

	// An image is stored as uploaded in one application_settings row, motd.image.<id>, and shown by an [img=<id>] line of the message of the day
	// An image line can name its place as [img=<id> left], [img=<id> center] or [img=<id> right]
	// shortcut: images live in the settings table as base64, which fits a handful of small images, move them to object storage if the message grows past that
	public static partial class MotdImages
	{
		public const string KeyPrefix = "motd.image.";
		public const int MaximumBytes = 262144;
		public const int MaximumWidth = 1024;
		public const int MaximumHeight = 512;
		public const int MaximumStored = 16;
		public const int MaximumPerMotd = 4;

		private static readonly byte[] s_pngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

		[GeneratedRegex("^\\[img=([0-9a-f]{32})( left| center| right)?\\]$")]
		private static partial Regex ImageLine();

		[GeneratedRegex("^[0-9a-f]{32}$")]
		private static partial Regex ImageId();

		public static string KeyOf(string id) => KeyPrefix + id;

		public static bool IsId(string id) => ImageId().IsMatch(id);

		// The first 32 lowercase hex characters of the SHA-256 of the bytes
		public static string IdOf(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data).AsSpan(0, 16)).ToLowerInvariant();

		// The ids of the image lines a message shows, in order; lines past the fourth show as written and are left out
		public static IReadOnlyList<string> ReferencedIds(string? motd)
		{
			var ids = new List<string>();
			foreach (string line in (motd ?? "").Split('\n'))
			{
				System.Text.RegularExpressions.Match match = ImageLine().Match(line.Trim());
				if (match.Success && ids.Count < MaximumPerMotd)
				{
					ids.Add(match.Groups[1].Value);
				}
			}
			return ids;
		}

		// Reads the type and size from the header alone, no pixels are decoded
		public static bool TryReadHeader(ReadOnlySpan<byte> data, out string type, out long width, out long height)
		{
			type = "";
			width = 0;
			height = 0;
			if (data.Length >= 24 && data[..8].SequenceEqual(s_pngMagic))
			{
				if (!data.Slice(12, 4).SequenceEqual("IHDR"u8))
				{
					return false;
				}
				type = "image/png";
				width = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
				height = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
				return true;
			}

			if (data.Length < 3 || data[0] != 0xFF || data[1] != 0xD8 || data[2] != 0xFF)
			{
				return false;
			}

			int at = 2;
			while (at + 4 <= data.Length)
			{
				if (data[at] != 0xFF)
				{
					return false;
				}
				byte marker = data[at + 1];
				if (marker == 0xFF)
				{
					at++;
					continue;
				}
				if (marker is 0x00 or 0xD9 or 0xDA)
				{
					return false;
				}
				if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
				{
					at += 2;
					continue;
				}

				int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
				// The game decodes baseline and progressive JPEG only, so other frame types are refused here
				if (marker is >= 0xC3 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
				{
					return false;
				}
				if (marker is >= 0xC0 and <= 0xC2)
				{
					if (length < 8 || at + 9 > data.Length)
					{
						return false;
					}
					type = "image/jpeg";
					height = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]);
					width = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]);
					return true;
				}
				if (length < 2)
				{
					return false;
				}
				at += 2 + length;
			}
			return false;
		}

		// The readable reason an upload is refused, null when it may be stored
		public static string? Check(ReadOnlySpan<byte> data, out string type, out int width, out int height)
		{
			type = "";
			width = 0;
			height = 0;
			if (data.Length > MaximumBytes)
			{
				return $"The image is larger than {MaximumBytes / 1024} KB.";
			}
			if (!TryReadHeader(data, out type, out long w, out long h))
			{
				return "The file is not a PNG or JPEG image.";
			}
			if (w < 1 || h < 1)
			{
				return "The image has no size.";
			}
			if (w > MaximumWidth || h > MaximumHeight)
			{
				return $"The image is {w} by {h} pixels. The most is {MaximumWidth} by {MaximumHeight}.";
			}
			width = (int)w;
			height = (int)h;
			return null;
		}

		// Stores the image under its id; the same bytes again answer the same id and write nothing
		public static async Task<(MotdImageResponse? Image, string? Error)> StoreAsync(AppDbContext db, byte[] data, string updatedBy)
		{
			string? error = Check(data, out string type, out int width, out int height);
			if (error != null)
			{
				return (null, error);
			}

			string id = IdOf(data);
			var image = new MotdImageResponse { Id = id, Width = width, Height = height };
			if (await Database.Upstream.GetSetting(db, KeyOf(id)) != null)
			{
				return (image, null);
			}
			if (await db.ApplicationSettings.CountAsync(s => s.Key.StartsWith(KeyPrefix)) >= MaximumStored)
			{
				return (null, $"{MaximumStored} images are stored already. Save the message without the ones it no longer shows first.");
			}

			string json = JsonSerializer.Serialize(new Dictionary<string, object> { ["type"] = type, ["width"] = width, ["height"] = height, ["data"] = Convert.ToBase64String(data) });
			try
			{
				await Database.Upstream.SetSetting(db, KeyOf(id), json, updatedBy);
			}
			catch (DbUpdateException)
			{
				// An identical upload that lands first stores the same row, so only a missing row is a failure
				if (await Database.Upstream.GetSetting(db, KeyOf(id)) == null)
				{
					throw;
				}
			}
			return (image, null);
		}

		// Deletes the image rows the message no longer shows
		// The staged draft keeps its images too
		public static async Task PruneAsync(AppDbContext db, string? motd, string? draft = null)
		{
			HashSet<string> keep = ReferencedIds(motd).Concat(ReferencedIds(draft)).Select(KeyOf).ToHashSet(StringComparer.Ordinal);
			foreach (string key in await db.ApplicationSettings.AsNoTracking().Where(s => s.Key.StartsWith(KeyPrefix)).Select(s => s.Key).ToListAsync())
			{
				if (!keep.Contains(key))
				{
					await Database.Upstream.DeleteSetting(db, key);
				}
			}
		}

		public static async Task<(byte[] Data, string Type)?> LoadAsync(AppDbContext db, string id)
		{
			string? json = await Database.Upstream.GetSetting(db, KeyOf(id));
			if (json == null)
			{
				return null;
			}
			using JsonDocument row = JsonDocument.Parse(json);
			return (Convert.FromBase64String(row.RootElement.GetProperty("data").GetString()!), row.RootElement.GetProperty("type").GetString()!);
		}
	}

	public sealed class MotdImagesController : ApiControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public MotdImagesController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization) : base(authorization)
		{
			m_dbFactory = dbFactory;
		}

		[AllowSignInCookie]
		[RequirePermission(Permissions.SettingsManage)]
		[EndpointSummary("Stores a PNG or JPEG for the message of the day and answers its id.")]
		[ProducesResponseType<MotdImageResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/application/motd-images")]
		public async Task<IActionResult> Upload()
		{
			using var buffer = new MemoryStream();
			byte[] chunk = new byte[16384];
			int read;
			while (buffer.Length <= MotdImages.MaximumBytes && (read = await Request.Body.ReadAsync(chunk, HttpContext.RequestAborted)) > 0)
			{
				buffer.Write(chunk, 0, read);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			(MotdImageResponse? image, string? error) = await MotdImages.StoreAsync(db, buffer.ToArray(), CallerActors.Of(User).Name);
			if (image == null)
			{
				return new JsonResult(new { error }, ApiResults.Json) { StatusCode = StatusCodes.Status400BadRequest };
			}
			return RestResults.Ok(image);
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads a stored message of the day image.")]
		[ProducesResponseType(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/motd-images/{id}")]
		public async Task<IActionResult> Download(string id)
		{
			if (ApiAuthentication.IsSignInCookie(User) && await RequirePermissionAsync(Permissions.SettingsManage) is Failure forbidden)
			{
				return RestResults.Fail(forbidden);
			}
			if (!MotdImages.IsId(id))
			{
				return RestResults.NotFound("motd_image");
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			(byte[] Data, string Type)? image = await MotdImages.LoadAsync(db, id);
			if (image == null)
			{
				return RestResults.NotFound("motd_image");
			}

			Response.Headers.CacheControl = "public, max-age=31536000, immutable";
			return File(image.Value.Data, image.Value.Type);
		}
	}
}
