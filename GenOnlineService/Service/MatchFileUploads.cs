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

using GenOnlineService.Rest;
using System.Collections.Concurrent;
using System.Text;

namespace GenOnlineService.Service
{
	[GenOnlineService.Api.ApiFixture("post-matches-files-me-report.request")]
	public sealed record MatchFileReportRequest
	{
		public string Key { get; init; } = "";

		public string Result { get; init; } = "";

		public string? Reason { get; init; }

		public int? HttpStatus { get; init; }

		public string? Detail { get; init; }
	}

	[GenOnlineService.Api.ApiFixture("post-matches-files-me-report.response")]
	public sealed record MatchFileReportResponse
	{
		public MatchFileStatus Status { get; init; }
	}

	public sealed record StoredObjectInfo(long Size, string ContentType, string ETag);

	public static class MatchFileUploads
	{
		public static readonly string[] FailureReasons = ["size_limit", "expired", "http_error", "network", "timeout", "read_failed", "cancelled"];
		public const int MaxDetailLength = 200;
		public const int MaxKeyLength = 512;

		// The check waits this long after the expiry so a late upload that started in time can finish
		public static readonly TimeSpan CheckGrace = TimeSpan.FromMinutes(1);
		internal const int MaxCheckAttempts = 5;

		// shortcut: static because the static upload signer adds to it, moves into MatchFileService when the signer is injected
		internal static readonly ConcurrentDictionary<(long MatchID, int Slot, string Key), (DateTime Due, int Attempts)> Pending = new();

		public static int PendingCount => Pending.Count;

		public static void Track(long matchID, int slot, string key, DateTime expiresAt)
		{
			Pending[(matchID, slot, key)] = (expiresAt + CheckGrace, 0);
		}

		public static Failure? Validate(MatchFileReportRequest request)
		{
			if (String.IsNullOrWhiteSpace(request.Key) || request.Key.Length > MaxKeyLength) return Result.Invalid("key");
			if (request.Result != "uploaded" && request.Result != "failed") return Result.Invalid("result");
			if (request.Result == "failed" && !FailureReasons.Contains(request.Reason)) return Result.Invalid("reason");
			if (request.HttpStatus is < 100 or > 599) return Result.Invalid("http_status");
			return null;
		}

		// Free text from the game is cut, and control characters are dropped so it cannot break a log line or a page
		internal static string? CleanDetail(string? detail)
		{
			if (String.IsNullOrWhiteSpace(detail))
			{
				return null;
			}

			var clean = new StringBuilder();
			foreach (char c in detail.Trim())
			{
				if (!Char.IsControl(c))
				{
					clean.Append(c);
				}
				if (clean.Length >= MaxDetailLength)
				{
					break;
				}
			}
			return clean.Length == 0 ? null : clean.ToString();
		}

		// An object of a size the signed range allows, anything else is not a valid upload
		private static bool IsValid(StoredObjectInfo? head, long maxBytes) => head != null && head.Size >= 1 && head.Size <= maxBytes;

		private static MemberMetadataModel Uploaded(MemberMetadataModel file, StoredObjectInfo head, DateTime now)
		{
			file.file_status = EMetadataFileStatus.FILE_STATUS_UPLOADED;
			file.file_size = head.Size;
			file.file_etag = head.ETag;
			file.file_verified_at = now;
			file.file_failure_reason = null;
			file.file_failure_http_status = null;
			file.file_failure_detail = null;
			return file;
		}

		// A verified object always wins, a failure is only taken while the file is still waiting, and a claim of success needs the storage to agree
		internal static MemberMetadataModel ApplyReport(MemberMetadataModel file, MatchFileReportRequest request, StoredObjectInfo? head, long maxBytes, DateTime now)
		{
			if (file.file_status == EMetadataFileStatus.FILE_STATUS_UPLOADED)
			{
				return file;
			}

			if (request.Result == "uploaded")
			{
				return IsValid(head, maxBytes) ? Uploaded(file, head!, now) : file;
			}

			if (file.file_status == EMetadataFileStatus.FILE_STATUS_ISSUED || file.file_status == null)
			{
				file.file_status = EMetadataFileStatus.FILE_STATUS_FAILED;
				file.file_failure_reason = request.Reason;
				file.file_failure_http_status = request.HttpStatus;
				file.file_failure_detail = CleanDetail(request.Detail);
			}
			return file;
		}

		// After the URL expired nothing more can arrive, so the storage decides
		internal static MemberMetadataModel ApplyExpiry(MemberMetadataModel file, StoredObjectInfo? head, long maxBytes, DateTime now)
		{
			if (!NeedsExpiryCheck(file.file_status))
			{
				return file;
			}

			if (IsValid(head, maxBytes))
			{
				return Uploaded(file, head!, now);
			}

			// A reported failure keeps its reason when the storage has nothing either
			if (file.file_status == EMetadataFileStatus.FILE_STATUS_FAILED)
			{
				return file;
			}

			file.file_status = EMetadataFileStatus.FILE_STATUS_MISSING;
			return file;
		}

		// Before the URL expires an upload may still arrive, so only a stored object changes the file
		internal static MemberMetadataModel ApplyStoredCheck(MemberMetadataModel file, StoredObjectInfo? head, long maxBytes, DateTime now)
		{
			return NeedsExpiryCheck(file.file_status) && IsValid(head, maxBytes) ? Uploaded(file, head!, now) : file;
		}

		// A failure report can come from an upload that reached the storage anyway, so it is checked like a file still waiting
		internal static bool NeedsExpiryCheck(EMetadataFileStatus? status) => status == EMetadataFileStatus.FILE_STATUS_ISSUED || status == EMetadataFileStatus.FILE_STATUS_FAILED;

		internal static MatchFileStatus StatusOf(EMetadataFileStatus? status) => status switch
		{
			EMetadataFileStatus.FILE_STATUS_UPLOADED => MatchFileStatus.Uploaded,
			EMetadataFileStatus.FILE_STATUS_FAILED => MatchFileStatus.Failed,
			EMetadataFileStatus.FILE_STATUS_MISSING => MatchFileStatus.Missing,
			_ => MatchFileStatus.Issued
		};

		// A path style URL carries the bucket in front of the key, and the game reports the path of the URL it used
		internal static string NormalizeKey(string key, string? bucket)
		{
			string trimmed = key.TrimStart('/');
			if (!String.IsNullOrEmpty(bucket) && trimmed.StartsWith(bucket + "/", StringComparison.Ordinal))
			{
				return trimmed.Substring(bucket.Length + 1);
			}
			return trimmed;
		}

		// A presigned PUT carries no ACL, so the file becomes public once the storage confirms it, and a failure leaves it for the publish command
		internal static async Task PublishIfVerifiedAsync(IMatchDataStore store, string key, EMetadataFileStatus? before, EMetadataFileStatus? after)
		{
			if (before == EMetadataFileStatus.FILE_STATUS_UPLOADED || after != EMetadataFileStatus.FILE_STATUS_UPLOADED)
			{
				return;
			}
			try
			{
				await store.MakePublicAsync(key);
			}
			catch (Exception)
			{
			}
		}

		public sealed record PublishResult(int Published, IReadOnlyList<string> Failed);

		// Every file under the prefix becomes public, including files uploaded before the service set the ACL itself
		public static async Task<PublishResult> PublishAllAsync(IMatchDataStore store, string prefix, CancellationToken cancellationToken = default)
		{
			int published = 0;
			var failed = new List<string>();
			foreach (string key in await store.ListAsync(prefix, cancellationToken))
			{
				try
				{
					await store.MakePublicAsync(key, cancellationToken);
					published++;
				}
				catch (Exception) when (!cancellationToken.IsCancellationRequested)
				{
					failed.Add(key);
				}
			}
			return new PublishResult(published, failed);
		}

		internal static long MaxBytes()
		{
			return Program.g_Config?.GetSection("MatchData").GetValue<long?>("s3_max_upload_bytes") ?? 8L * 1024 * 1024;
		}
	}
}
