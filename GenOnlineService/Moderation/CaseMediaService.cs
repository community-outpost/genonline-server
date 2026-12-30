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

using GenOnlineService.Identity;
using GenOnlineService.Service;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// An upload whose type, size and fields the caller checked
	public sealed record NewCaseMedia(long UserID, string? SignalKind, long SignalID, string Kind, string ContentType, string Extension, byte[] Bytes, string? Caption, long MatchID, double? AtS);

	public sealed record PlayerMediaPage(int Total, IReadOnlyList<PlayerMediaItem> Items);

	// The videos and screenshots of cases and players. The caller checked that the staff member may work the signal kinds it passes
	public sealed class CaseMediaService(IDbContextFactory<AppDbContext> dbFactory, CaseMediaRepository mediaRows, CaseRepository caseRows, SanctionRepository sanctionRows, UserRepository userRows,
		Names.DisplayNameRepository nameRows, CaseMediaSettings? settings = null)
	{
		public CaseMediaSettings Settings { get; } = settings ?? CaseMediaSettings.Off;

		public async Task<Result<CaseMediaView>> AddAsync(IMatchDataStore store, NewCaseMedia upload, Database.ModerationActor actor, long? tokenID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMediaRepository.SignalState? signal = null;
			if (upload.SignalKind != null)
			{
				(signal, Failure? refused) = await FreeSignalAsync(db, upload.UserID, upload.SignalKind, upload.SignalID, cancellationToken);
				if (refused != null)
				{
					return refused.Value;
				}
			}
			else
			{
				if (upload.UserID <= 0 || !await userRows.Exists(db, upload.UserID))
				{
					return Result.NotFound("user");
				}
				if (await mediaRows.CountUnlinked(db, upload.UserID, cancellationToken) >= CaseMediaRepository.MaxUnlinkedPerPlayer)
				{
					return CaseMediaActions.TooLarge("player", CaseMediaRepository.MaxUnlinkedPerPlayer);
				}
			}
			CaseMedia media = new CaseMedia
			{
				UserID = upload.UserID,
				SignalKind = upload.SignalKind,
				SignalID = upload.SignalKind == null ? null : upload.SignalID,
				Kind = upload.Kind,
				ObjectKey = $"{CaseMediaSettings.Prefix}{upload.UserID}/{Guid.NewGuid():N}.{upload.Extension}",
				ContentType = upload.ContentType,
				SizeBytes = upload.Bytes.LongLength,
				Caption = upload.Caption,
				MatchID = upload.MatchID,
				AtS = upload.AtS,
				Source = CaseMediaSources.Staff,
				CaseID = signal?.CaseID,
				AddedAt = DateTime.UtcNow,
				AddedByKind = actor.Kind,
				AddedByID = actor.UserID,
				AddedByTokenID = tokenID
			};
			await StoreAsync(db, store, media, upload.Bytes, actor, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new HashSet<long> { actor.UserID ?? 0 });
			return Result.Success(CaseMediaActions.ViewOf(media, names));
		}

		// The player's signal, unless it is not theirs or holds as many media as it may
		private async Task<(CaseMediaRepository.SignalState? Signal, Failure? Refused)> FreeSignalAsync(AppDbContext db, long userID, string signalKind, long signalID, CancellationToken cancellationToken)
		{
			CaseMediaRepository.SignalState? signal = (await mediaRows.SignalStatesAsync(db, signalKind, [signalID], cancellationToken)).GetValueOrDefault(signalID);
			if (signal == null || signal.UserID != userID)
			{
				return (null, Result.NotFound("signal"));
			}
			if (await mediaRows.CountOf(db, signalKind, signalID, cancellationToken) >= CaseMediaRepository.MaxPerSignal)
			{
				return (null, CaseMediaActions.TooLarge("signal", CaseMediaRepository.MaxPerSignal));
			}
			return (signal, null);
		}

		public async Task<CaseMedia?> GetAsync(long mediaID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await mediaRows.Get(db, mediaID, cancellationToken);
		}

		public async Task<Result<PlayerMediaPage>> HistoryAsync(Database.ModerationActor actor, long? tokenID, long userID, IReadOnlyCollection<string> kinds, string? kind, OffsetPage page, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await userRows.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			(int total, List<PlayerMediaItem> items) = await ItemsAsync(db, userID, kinds, kind, page.Skip, page.PerPage, cancellationToken);
			// the list hands out the evidence, so every read is audited, as a case read is
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaView, AuditTargetKinds.User, userID, null, new
			{
				list = "media", kind, page = page.Page, per_page = page.PerPage, signal_kinds = kinds, shown = items.Count, token_id = tokenID
			});
			return Result.Success(new PlayerMediaPage(total, items));
		}

		public async Task<Result<PlayerSignalsResponse>> SignalsAsync(Database.ModerationActor actor, long? tokenID, long userID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await userRows.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			List<CaseMediaActions.PlayerSignal> signals = await SignalsOfAsync(db, userID, kinds, cancellationToken);
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaView, AuditTargetKinds.User, userID, null, new
			{
				list = "signals", signal_kinds = kinds, shown = signals.Count, token_id = tokenID
			});
			return Result.Success(new PlayerSignalsResponse { Signals = signals });
		}

		public async Task<Result<CaseMediaView>> LinkAsync(Database.ModerationActor actor, long? tokenID, long mediaID, string signalKind, long signalID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMedia? media = await mediaRows.Get(db, mediaID, cancellationToken);
			if (media == null)
			{
				return Result.NotFound("media");
			}
			if (media.SignalKind != null)
			{
				return Result.Fail(RestCodes.Conflict, new { Field = "media" });
			}
			(_, Failure? refused) = await FreeSignalAsync(db, media.UserID, signalKind, signalID, cancellationToken);
			if (refused != null)
			{
				return refused.Value;
			}
			if (!await LinkAsync(db, media, signalKind, signalID, actor, tokenID, cancellationToken))
			{
				return Result.Fail(RestCodes.Conflict, new { Field = "media" });
			}
			CaseMedia linked = await mediaRows.GetExisting(db, mediaID, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new HashSet<long> { linked.AddedByID ?? 0 });
			return Result.Success(CaseMediaActions.ViewOf(linked, names));
		}

		// mayWork answers for the signal kind of the media, null for a media of the player only
		public async Task<Result<Empty>> DeleteAsync(Database.ModerationActor actor, long? tokenID, long mediaID, Func<string?, Task<Failure?>> mayWork, Func<string, Task<Failure?>> requirePermission, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMedia? media = await mediaRows.Get(db, mediaID, cancellationToken);
			if (media == null)
			{
				return Result.NotFound("media");
			}
			if (await mayWork(media.SignalKind) is Failure foreign)
			{
				return foreign;
			}
			// evidence goes for good: the one who added it takes it back, anyone else needs the right to delete sanction records
			bool own = media.AddedByKind == AuditActorKinds.User && media.AddedByID != null && media.AddedByID == RoleRules.AccountOf(actor);
			if (!own && await requirePermission(Permissions.SanctionsDelete) is Failure denied)
			{
				return denied;
			}
			await RemoveAsync(db, Settings.Store, media, actor, tokenID, cancellationToken);
			return Result.Success();
		}

		// Every media of the player on signals of the kinds, newest first, with the state of its signal and case. The rows outlive the case
		// close, the lift of the sanction and the purge of the signal row, until CaseMediaRepository.PurgeExpired deletes them 90 days after what
		// holds them ended.
		private async Task<(int Total, List<PlayerMediaItem> Items)> ItemsAsync(AppDbContext db, long userID, IReadOnlyCollection<string> signalKinds, string? kind, int skip, int take, CancellationToken cancellationToken)
		{
			(int total, List<CaseMedia> rows) = await mediaRows.HistoryPage(db, userID, signalKinds, kind, skip, take, cancellationToken);

			Dictionary<(string, long), CaseMediaRepository.SignalState> signals = new();
			foreach (IGrouping<string, CaseMedia> group in rows.Where(m => m.SignalKind != null).GroupBy(m => m.SignalKind!))
			{
				foreach ((long id, CaseMediaRepository.SignalState state) in await mediaRows.SignalStatesAsync(db, group.Key, group.Select(m => m.SignalID!.Value).Distinct().ToArray(), cancellationToken))
				{
					signals[(group.Key, id)] = state;
				}
			}
			long?[] caseIDs = rows.Select(m => m.CaseID ?? SignalOf(signals, m)?.CaseID).Where(id => id != null).Distinct().ToArray();
			Dictionary<long, ModerationCase> cases = caseIDs.Length == 0 ? [] : await caseRows.ByIDs(db, caseIDs, cancellationToken);
			long?[] sanctionIDs = cases.Values.Select(c => c.SanctionID).Where(id => id != null).Distinct().ToArray();
			Dictionary<long, Sanction> sanctions = sanctionIDs.Length == 0 ? [] : await sanctionRows.SanctionsByID(db, sanctionIDs, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.Where(m => m.AddedByKind == AuditActorKinds.User && m.AddedByID > 0).Select(m => m.AddedByID!.Value).ToHashSet());

			DateTime now = DateTime.UtcNow;
			List<PlayerMediaItem> items = new();
			foreach (CaseMedia media in rows)
			{
				CaseMediaRepository.SignalState? signal = SignalOf(signals, media);
				long? caseID = media.CaseID ?? signal?.CaseID;
				CaseMediaContext context;
				if (caseID is long id && cases.TryGetValue(id, out ModerationCase? decided))
				{
					Sanction? sanction = decided.SanctionID is long sid ? sanctions.GetValueOrDefault(sid) : null;
					context = new CaseMediaContext
					{
						Status = decided.Status == ModerationCaseStatuses.Closed ? "closed" : "open",
						CaseId = decided.ID,
						Outcome = decided.Outcome,
						ClosedAt = decided.ClosedAt,
						SanctionId = decided.SanctionID,
						SanctionType = sanction?.Type,
						SanctionState = decided.SanctionID == null ? (decided.Outcome == ModerationCaseOutcomes.Sanctioned ? "deleted" : null) : sanction == null ? "deleted"
							: sanction.LiftedAt != null ? "lifted" : sanction.ExpiresAt != null && sanction.ExpiresAt <= now ? "expired" : "active"
					};
				}
				else
				{
					context = new CaseMediaContext { Status = media.SignalKind == null ? "unlinked" : signal == null ? "unknown" : signal.Waiting ? "waiting" : "reviewed" };
				}
				items.Add(new PlayerMediaItem { Media = CaseMediaActions.ViewOf(media, names), Case = context });
			}
			return (total, items);
		}

		private static CaseMediaRepository.SignalState? SignalOf(Dictionary<(string, long), CaseMediaRepository.SignalState> signals, CaseMedia media) =>
			media.SignalKind is string kind && media.SignalID is long id ? signals.GetValueOrDefault((kind, id)) : null;

		// The player's open and past signals of the kinds, newest first, for linking a media to one
		private async Task<List<CaseMediaActions.PlayerSignal>> SignalsOfAsync(AppDbContext db, long userID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			List<CaseMediaActions.PlayerSignal> found = new();
			foreach (string kind in kinds)
			{
				found.AddRange((await mediaRows.SignalRowsOf(db, kind, userID, CaseMediaActions.MaxSignalsListed, cancellationToken))
					.Select(r => new CaseMediaActions.PlayerSignal { Kind = kind, Id = r.Id, At = r.At, Waiting = r.Waiting, CaseId = r.CaseId, MatchId = r.MatchId, Category = r.Category }));
			}
			return found.OrderByDescending(s => s.At).Take(CaseMediaActions.MaxSignalsListed).ToList();
		}

		// The case that decided the signal, read under the player's lock of CaseRepository.Close: a close that ran meanwhile has set it, and a close
		// that comes later waits and then finds the media row. Runs inside the caller's transaction.
		private async Task<long?> LockedCaseOfAsync(AppDbContext db, long userID, string signalKind, long signalID, CancellationToken cancellationToken)
		{
			await caseRows.LockPlayer(db, userID, cancellationToken);
			return (await mediaRows.SignalStatesAsync(db, signalKind, [signalID], cancellationToken)).GetValueOrDefault(signalID)?.CaseID;
		}

		// Links a media of the player only to a signal of the player
		private async Task<bool> LinkAsync(AppDbContext db, CaseMedia media, string signalKind, long signalID, Database.ModerationActor actor, long? tokenID, CancellationToken cancellationToken)
		{
			long? caseID;
			await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
			{
				caseID = await LockedCaseOfAsync(db, media.UserID, signalKind, signalID, cancellationToken);
				int linked = await mediaRows.LinkUnlinked(db, media.ID, signalKind, signalID, caseID, cancellationToken);
				if (linked == 0)
				{
					return false;
				}
				await transaction.CommitAsync(cancellationToken);
			}
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaLink, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = signalKind, signal_id = signalID, case_id = caseID, media_id = media.ID, kind = media.Kind, token_id = tokenID
			});
			return true;
		}

		// The row comes after the file, so a listed media always has its file; a file whose row failed is deleted again
		public async Task<CaseMedia> StoreAsync(AppDbContext db, IMatchDataStore store, CaseMedia media, byte[] bytes, Database.ModerationActor actor, CancellationToken cancellationToken)
		{
			await store.PutAsync(media.ObjectKey, new StoredObject(bytes, media.ContentType), cancellationToken);
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				if (media.SignalKind is string signalKind && media.SignalID is long signalID)
				{
					// the case may have closed while the file was written
					media.CaseID = await LockedCaseOfAsync(db, media.UserID, signalKind, signalID, cancellationToken) ?? media.CaseID;
				}
				mediaRows.Add(db, media);
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				db.ChangeTracker.Clear();
			}
			catch
			{
				await DeleteFileAsync(store, media, CancellationToken.None);
				throw;
			}
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaAdd, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = media.SignalKind, signal_id = media.SignalID, media_id = media.ID, kind = media.Kind, content_type = media.ContentType, size_bytes = media.SizeBytes,
				match_id = media.MatchID > 0 ? media.MatchID : (long?)null, source = media.Source, external_media_id = media.ExternalMediaID, token_id = media.AddedByTokenID
			});
			return media;
		}

		// The row goes first: a file left behind by a failed delete is private and listed nowhere
		private async Task RemoveAsync(AppDbContext db, IMatchDataStore? store, CaseMedia media, Database.ModerationActor actor, long? tokenID, CancellationToken cancellationToken)
		{
			await mediaRows.Delete(db, media.ID, cancellationToken);
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaDelete, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = media.SignalKind, signal_id = media.SignalID, media_id = media.ID, kind = media.Kind, caption = media.Caption, source = media.Source,
				external_media_id = media.ExternalMediaID, added_by_id = media.AddedByID, token_id = tokenID
			});
			if (store != null)
			{
				await DeleteFileAsync(store, media, cancellationToken);
			}
		}

		private static async Task DeleteFileAsync(IMatchDataStore store, CaseMedia media, CancellationToken cancellationToken)
		{
			try
			{
				await store.DeleteAsync(media.ObjectKey, cancellationToken);
			}
			catch (Exception ex)
			{
				AppLog.For(typeof(CaseMediaService)).LogWarning("Case media {MediaID}: the file {Key} could not be deleted: {Error}", media.ID, media.ObjectKey, ex.Message);
			}
		}
	}
}
