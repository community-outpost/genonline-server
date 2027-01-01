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
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

namespace GenOnlineService.Service
{
	// The uploads of a match against the storage: the report of the player, the check after the URL expired and the recovery after a restart
	public sealed class MatchFileService(IDbContextFactory<AppDbContext> dbFactory, MatchRepository matches, MatchFileRepository files)
	{
		// The files whose URL is out and that nobody has reported yet, each with the time its check is due
		private readonly ConcurrentDictionary<(long MatchID, int Slot, string Key), (DateTime Due, int Attempts)> m_pending = new();

		// A place in the storage for one file of a match, or nothing while uploads are off
		public async Task<UploadTarget?> IssueAsync(EMetadataFileType fileType, EScreenshotType screenshotType, ulong matchID, long userID, int slot, DateTime matchStartTime, string? modeSetting = "upload_mode")
		{
			if (await S3CredentialManager.SignAsync(fileType, screenshotType, matchID, userID, matchStartTime, modeSetting) is not { } signed)
			{
				return null;
			}
			await RecordAsync(fileType, matchID, slot, signed);
			return signed.Target;
		}

		// Every URL handed out leaves a waiting file on the slot and a check after it expired
		internal async Task RecordAsync(EMetadataFileType fileType, ulong matchID, int slot, SignedUpload signed)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await files.AttachMatchHistoryMetadata(db, matchID, slot, signed.FileName, signed.ObjectKey, fileType, signed.ExpiresAt);
			m_pending[((long)matchID, slot, signed.ObjectKey)] = (signed.ExpiresAt + MatchFileUploads.CheckGrace, 0);
		}

		// A load screen in the storage counts as uploaded even when the report of the player has not arrived, so no second copy is asked for
		public async Task<bool> VerifyLoadScreenAsync(IMatchDataStore? store, long matchID, int slot, DateTime now)
		{
			if (store == null)
			{
				return false;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			foreach (MemberMetadataModel file in await files.GetLoadScreensToCheck(db, matchID, slot))
			{
				StoredObjectInfo? head;
				try
				{
					head = await store.HeadAsync(file.file_key!);
				}
				catch (Exception)
				{
					continue;
				}

				MemberMetadataModel updated = MatchFileUploads.ApplyStoredCheck(file, head, MatchFileUploads.MaxBytes(), now);
				if (updated.file_status == EMetadataFileStatus.FILE_STATUS_UPLOADED)
				{
					await files.SetFile(db, matchID, slot, updated);
					await MatchFileUploads.PublishIfVerifiedAsync(store, file.file_key!, file.file_status, updated.file_status);
					return true;
				}
			}
			return false;
		}

		// Only a player of the match reports, only for a file issued to them, and a repeated report changes nothing
		public async Task<Result<MatchFileReportResponse>> ReportAsync(IMatchDataStore? store, long me, long matchID, MatchFileReportRequest request, DateTime now)
		{
			Failure? invalid = MatchFileUploads.Validate(request);
			if (invalid != null) return invalid.Value;

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			var seat = await matches.FindSeat(db, matchID, me);
			if (seat == null) return Result.NotFound("match");

			string key = MatchFileUploads.NormalizeKey(request.Key, Program.g_Config?.GetSection("MatchData").GetValue<string>("s3_bucket_name"));
			MemberMetadataModel? file = await files.GetFile(db, matchID, seat.Value.Slot, key);
			if (file == null) return Result.NotFound("file");

			// Only a success needs the storage, and a storage that cannot be reached leaves the file waiting for the expiry check
			StoredObjectInfo? head = null;
			if (request.Result == "uploaded" && file.Value.file_status != EMetadataFileStatus.FILE_STATUS_UPLOADED && store != null)
			{
				try
				{
					head = await store.HeadAsync(key);
				}
				catch (Exception)
				{
					head = null;
				}
			}

			MemberMetadataModel updated = MatchFileUploads.ApplyReport(file.Value, request, head, MatchFileUploads.MaxBytes(), now);
			if (!updated.Equals(file.Value))
			{
				await files.SetFile(db, matchID, seat.Value.Slot, updated);
				if (store != null)
				{
					await MatchFileUploads.PublishIfVerifiedAsync(store, key, file.Value.file_status, updated.file_status);
				}
			}
			return Result.Success(new MatchFileReportResponse { Status = MatchFileUploads.StatusOf(updated.file_status) });
		}

		// The checks that are due, one head request per file; a storage error tries again a minute later and gives up after a few attempts
		public async Task<int> CheckDueAsync(IMatchDataStore? store, DateTime now)
		{
			if (store == null)
			{
				return 0;
			}

			int settled = 0;
			foreach (KeyValuePair<(long MatchID, int Slot, string Key), (DateTime Due, int Attempts)> item in m_pending.Where(p => p.Value.Due <= now).ToList())
			{
				try
				{
					await using AppDbContext db = await dbFactory.CreateDbContextAsync();
					MemberMetadataModel? file = await files.GetFile(db, item.Key.MatchID, item.Key.Slot, item.Key.Key);
					if (file != null && MatchFileUploads.NeedsExpiryCheck(file.Value.file_status))
					{
						StoredObjectInfo? head = await store.HeadAsync(item.Key.Key);
						MemberMetadataModel updated = MatchFileUploads.ApplyExpiry(file.Value, head, MatchFileUploads.MaxBytes(), now);
						await files.SetFile(db, item.Key.MatchID, item.Key.Slot, updated);
						await MatchFileUploads.PublishIfVerifiedAsync(store, item.Key.Key, file.Value.file_status, updated.file_status);
						settled++;
					}
					m_pending.TryRemove(item.Key, out _);
				}
				catch (Exception)
				{
					if (item.Value.Attempts + 1 >= MatchFileUploads.MaxCheckAttempts)
					{
						m_pending.TryRemove(item.Key, out _);
					}
					else
					{
						m_pending[item.Key] = (now + TimeSpan.FromMinutes(1), item.Value.Attempts + 1);
					}
				}
			}
			return settled;
		}

		// After a restart the files of the last day that are still waiting or reported failed are checked again
		public async Task RecoverAsync(DateTime now)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			foreach ((long matchID, int slot, MemberMetadataModel file) in await files.ListFilesToCheck(db, now - TimeSpan.FromDays(1)))
			{
				if (file.file_key != null)
				{
					m_pending.TryAdd((matchID, slot, file.file_key), ((file.file_expires_at ?? now) + MatchFileUploads.CheckGrace, 0));
				}
			}
		}
	}
}
