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

using Database;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The screenshots, replays and stats files of a match, stored with the player's row
	public sealed class MatchFileRepository
	{
		public async Task AttachMatchHistoryMetadata(
			AppDbContext db,
			ulong matchId,
			int slotIndex,
			string fileName,
			string fileKey,
			EMetadataFileType fileType,
			DateTime expiresAt)
		{
			if (matchId == 0 || slotIndex < 0 || slotIndex >= MatchHistory.SlotCount)
				return;

			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync();
				MatchPlayer? player = await MatchRepository.LockPlayerRow(db, (long)matchId, slotIndex);
				if (player == null)
					return;

				MatchPlayerDetails details = MatchHistory.ReadDetails(player.Details);
				details.metadata ??= new List<MemberMetadataModel>();

				details.metadata.RemoveAll(entry => entry.file_name == fileName && entry.file_type == fileType);
				details.metadata.Add(new MemberMetadataModel
				{
					file_name = fileName,
					file_key = fileKey,
					file_status = EMetadataFileStatus.FILE_STATUS_ISSUED,
					file_expires_at = expiresAt,
					file_type = fileType
				});

				player.Details = MatchHistory.WriteDetails(details);
				await db.SaveChangesAsync();
				await transaction.CommitAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public async Task<MemberMetadataModel?> GetFile(AppDbContext db, long matchId, int slotIndex, string fileKey, CancellationToken cancellationToken = default)
		{
			MatchPlayer? player = await db.MatchPlayers.AsNoTracking().FirstOrDefaultAsync(p => p.MatchId == matchId && p.Slot == (short)slotIndex, cancellationToken);
			if (player == null)
				return null;

			List<MemberMetadataModel>? files = MatchHistory.ReadDetails(player.Details).metadata;
			if (files == null)
				return null;

			foreach (MemberMetadataModel file in files)
			{
				if (file.file_key == fileKey)
					return file;
			}
			return null;
		}

		public async Task SetFile(AppDbContext db, long matchId, int slotIndex, MemberMetadataModel updated, CancellationToken cancellationToken = default)
		{
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				MatchPlayer? player = await MatchRepository.LockPlayerRow(db, matchId, slotIndex, cancellationToken);
				if (player == null)
					return;

				MatchPlayerDetails details = MatchHistory.ReadDetails(player.Details);
				int index = details.metadata?.FindIndex(file => file.file_key == updated.file_key) ?? -1;
				if (index < 0)
					return;

				details.metadata![index] = updated;
				player.Details = MatchHistory.WriteDetails(details);
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		public async Task<bool> IsLoadScreenUploaded(AppDbContext db, long matchId, int slotIndex, CancellationToken cancellationToken = default)
		{
			MatchPlayer? player = await db.MatchPlayers.AsNoTracking().FirstOrDefaultAsync(p => p.MatchId == matchId && p.Slot == (short)slotIndex, cancellationToken);
			return player != null && MatchHistory.LoadScreenUploaded(MatchHistory.ReadDetails(player.Details));
		}

		public async Task<List<MemberMetadataModel>> GetLoadScreensToCheck(AppDbContext db, long matchId, int slotIndex, CancellationToken cancellationToken = default)
		{
			MatchPlayer? player = await db.MatchPlayers.AsNoTracking().FirstOrDefaultAsync(p => p.MatchId == matchId && p.Slot == (short)slotIndex, cancellationToken);
			return player == null ? new List<MemberMetadataModel>() : MatchHistory.LoadScreensToCheck(MatchHistory.ReadDetails(player.Details)).ToList();
		}

		public async Task<List<(long MatchId, int Slot, MemberMetadataModel File)>> ListFilesToCheck(AppDbContext db, DateTime startedAfter, CancellationToken cancellationToken = default)
		{
			var found = new List<(long, int, MemberMetadataModel)>();
			var players = await db.MatchPlayers.AsNoTracking()
				// Details is jsonb on PostgreSQL, which has no LIKE and reformats the text, so the file status is checked after reading
				.Where(p => p.Details != null)
				.Join(db.Matches.AsNoTracking().Where(m => m.StartedAt > startedAfter), p => p.MatchId, m => m.Id, (p, m) => new { p.MatchId, p.Slot, p.Details })
				.ToListAsync(cancellationToken);
			foreach (var player in players)
			{
				foreach (MemberMetadataModel file in MatchHistory.FilesToCheck(MatchHistory.ReadDetails(player.Details)))
				{
					found.Add((player.MatchId, player.Slot, file));
				}
			}
			return found;
		}
	}
}
