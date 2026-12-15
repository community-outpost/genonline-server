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

namespace GenOnlineService.Service
{
	// Objects as files under one folder, for a single host or development without a bucket. Nothing here is public: the service
	// reads the files and sends them, so MakePublicAsync is refused and no signed links exist.
	public sealed class DiskObjectStore : IMatchDataStore
	{
		private readonly string m_root;
		// m_root with exactly one separator at the end, which every object path starts with
		private readonly string m_prefix;

		public DiskObjectStore(string root)
		{
			// a configured folder may end in a separator ("/var/lib/go/media/"); a drive or file system root keeps its own
			m_root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
			m_prefix = Path.EndsInDirectorySeparator(m_root) ? m_root : m_root + Path.DirectorySeparatorChar;
			Directory.CreateDirectory(m_root);
		}

		// A key is a relative path of plain segments, so no key reaches outside the folder
		private string PathOf(string key)
		{
			if (String.IsNullOrEmpty(key) || key.StartsWith('/') || key.Contains('\\') || key.Contains(':')
				|| key.Split('/').Any(s => s.Length == 0 || s == "." || s == ".."))
			{
				throw new ArgumentException("Not a valid object key", nameof(key));
			}
			string path = Path.GetFullPath(Path.Combine(m_root, key));
			if (!path.StartsWith(m_prefix, StringComparison.Ordinal))
			{
				throw new ArgumentException("Not a valid object key", nameof(key));
			}
			return path;
		}

		private static string TypeOf(string key) => Path.GetExtension(key).ToLowerInvariant() switch
		{
			".png" => "image/png",
			".jpg" or ".jpeg" => "image/jpeg",
			".webp" => "image/webp",
			".mp4" => "video/mp4",
			".webm" => "video/webm",
			_ => "application/octet-stream"
		};

		public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default)
		{
			if (!Directory.Exists(m_root))
			{
				return Task.FromResult<IReadOnlyList<string>>([]);
			}
			IReadOnlyList<string> keys = Directory.EnumerateFiles(m_root, "*", SearchOption.AllDirectories)
				.Select(f => Path.GetRelativePath(m_root, f).Replace(Path.DirectorySeparatorChar, '/'))
				.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
				.Order(StringComparer.Ordinal)
				.ToList();
			return Task.FromResult(keys);
		}

		public Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken = default)
		{
			FileInfo file = new(PathOf(key));
			return Task.FromResult(file.Exists ? new StoredObjectInfo(file.Length, TypeOf(key), file.LastWriteTimeUtc.Ticks.ToString("x")) : null);
		}

		public async Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken = default)
		{
			string path = PathOf(key);
			if (!File.Exists(path))
			{
				return null;
			}
			return new StoredObject(await File.ReadAllBytesAsync(path, cancellationToken), TypeOf(key));
		}

		// The file itself, so a range request of a video reads only that range; a delete or a new upload goes through while it is read
		public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
		{
			try
			{
				return Task.FromResult<Stream?>(new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous));
			}
			catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
			{
				return Task.FromResult<Stream?>(null);
			}
		}

		// Written next to the target and moved over it, so a reader never sees half a file
		public async Task PutAsync(string key, StoredObject value, CancellationToken cancellationToken = default)
		{
			string path = PathOf(key);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			await File.WriteAllBytesAsync(temporary, value.Bytes, cancellationToken);
			File.Move(temporary, path, overwrite: true);
		}

		public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
		{
			File.Delete(PathOf(key));
			return Task.CompletedTask;
		}

		public Task MakePublicAsync(string key, CancellationToken cancellationToken = default) =>
			throw new NotSupportedException("The disk store has no public objects");
	}
}
