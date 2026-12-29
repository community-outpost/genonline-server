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
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// A player's appeals and the staff decisions on them
	public sealed class AppealService(IDbContextFactory<AppDbContext> dbFactory, Names.LiveNames liveNames, AppealRepository appealRows, SanctionRepository sanctionRows, CaseRepository caseRows, SanctionService sanctioning, AccessControl access)
	{
		// The mutes and bans of a player, newest first; the account page lists the same ones as the game
		public async Task<MySanctionsResponse> SanctionsAsync(long userID, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			DateTime now = DateTime.UtcNow;
			List<Sanction> rows = (await sanctionRows.GetSanctions(db, userID, activeOnly: false)).Where(s => s.Type is SanctionTypes.Mute or SanctionTypes.Ban).ToList();
			Dictionary<long, Appeal> appeals = await appealRows.ForSanctions(db, rows.Select(s => s.ID).ToArray(), cancellationToken);

			return new MySanctionsResponse
			{
				Sanctions = rows.Select(s =>
				{
					appeals.TryGetValue(s.ID, out Appeal? appeal);
					return new MySanctionResponse
					{
						Id = s.ID,
						Type = s.Type,
						Reason = String.IsNullOrEmpty(s.Reason) ? null : s.Reason,
						CreatedAt = s.CreatedAt,
						ExpiresAt = s.ExpiresAt,
						LiftedAt = s.LiftedAt,
						Active = s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now),
						CanAppeal = appeal == null && Database.Appeals.CanAppeal(s, now),
						Appeal = appeal == null ? null : AppealResponse.Of(appeal)
					};
				}).ToArray()
			};
		}

		// Null when the text is empty or too long
		public static string? TextOf(string? text)
		{
			string trimmed = text?.Trim() ?? "";
			return trimmed.Length == 0 || trimmed.Length > Database.Appeals.MaxTextLength ? null : trimmed;
		}

		public async Task<Result<AppealResponse>> OpenAsync(long userID, long sanctionID, string? text, CancellationToken cancellationToken = default)
		{
			if (TextOf(text) is not string checkedText)
			{
				return Result.Invalid("text");
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			(AppealOutcome outcome, Appeal? appeal) = await appealRows.Open(db, userID, sanctionID, checkedText, DateTime.UtcNow, cancellationToken);
			return outcome switch
			{
				AppealOutcome.Done => Result.Success(AppealResponse.Of(appeal!)),
				AppealOutcome.AlreadyAppealed => Result.Fail(RestCodes.AppealExists),
				AppealOutcome.NotAppealable => Result.Fail(RestCodes.AppealNotAllowed),
				_ => Result.NotFound("sanction")
			};
		}

		// Oldest first; a null status lists all
		public async Task<(int Total, StaffAppealsResponse Response)> ListAsync(string? status, OffsetPage page, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			List<Appeal> rows = await appealRows.Queue(db, status, page.Skip, page.PerPage, cancellationToken);
			int total = await appealRows.Count(db, status, cancellationToken);
			return (total, new StaffAppealsResponse { Appeals = await Describe(db, rows) });
		}

		public async Task<Result<StaffAppealResponse>> GetAsync(long appealID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Appeal? appeal = await appealRows.Get(db, appealID, cancellationToken);
			return appeal == null ? Result.NotFound("appeal") : Result.Success((await Describe(db, [appeal]))[0]);
		}

		// status is one of the decided AppealStatuses and reason the checked answer the player reads
		public async Task<Result<StaffAppealResponse>> DecideAsync(long me, long appealID, string status, string reason, DateTime? expiresAt, bool removeHardware, Func<string, Task<Failure?>> requirePermission, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Appeal? appeal = await appealRows.Get(db, appealID, cancellationToken);
			Sanction? sanction = appeal == null ? null : await sanctionRows.GetSanction(db, appeal.SanctionID);
			if (appeal == null || sanction == null)
			{
				return Result.NotFound("appeal");
			}

			// staff never decide their own appeal, and lifting or shortening needs the permission that sets the sanction
			if (appeal.UserID == me)
			{
				return Result.Invalid("appeal");
			}
			if (status != AppealStatuses.Upheld
				&& await requirePermission(sanction.Type == SanctionTypes.Mute ? Permissions.ModerationMute : Permissions.ModerationBan) is Failure missing)
			{
				return missing;
			}

			// the devices are found before the decision and removed in its transaction, so a refused or lost claim removes nothing
			HardwareUnlock? unlock = null;
			if (removeHardware)
			{
				if (status != AppealStatuses.Lifted || sanction.Type != SanctionTypes.Ban || sanction.Source != AuthoritySources.Local)
				{
					return Result.Invalid("remove_hardware");
				}
				unlock = await sanctioning.FindHardwareUnlockAsync(db, sanction, DateTime.UtcNow);
				if (unlock.Refusal(me) is Failure refused)
				{
					return refused;
				}
			}

			Database.ModerationActor actor = SanctionActions.ApiActorOf(me);
			await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = unlock == null ? null : await db.Database.BeginTransactionAsync(cancellationToken);
			AppealOutcome outcome = await appealRows.Decide(db, appealID, status, reason, status == AppealStatuses.Shortened ? expiresAt?.ToUniversalTime() : null,
				actor, DateTime.UtcNow, cancellationToken);
			if (outcome == AppealOutcome.Done && unlock != null)
			{
				await unlock.RemoveAsync(db, reason, actor);
				await transaction!.CommitAsync();
			}
			switch (outcome)
			{
				case AppealOutcome.Done:
					break;
				case AppealOutcome.AlreadyDecided:
					return Result.Fail(RestCodes.AppealDecided);
				case AppealOutcome.InvalidExpiry:
					return Result.Invalid("expires_at");
				default:
					return Result.NotFound("appeal");
			}

			if (sanction.Type == SanctionTypes.Ban && status != AppealStatuses.Upheld)
			{
				// lets the player connect again without waiting for the reload tick
				await access.Reload(db);
			}

			Appeal decided = (await appealRows.Get(db, appealID, cancellationToken))!;
			return Result.Success((await Describe(db, new List<Appeal> { decided }))[0]);
		}

		private async Task<StaffAppealResponse[]> Describe(AppDbContext db, List<Appeal> appeals)
		{
			Int64[] sanctionIDs = appeals.Select(a => a.SanctionID).ToArray();
			Dictionary<long, Sanction> sanctions = await sanctionRows.SanctionsByID(db, sanctionIDs);
			Int64[] decidedBy = sanctions.Values.Select(s => s.ID).Concat(sanctions.Values.Select(s => s.ReplacesID).OfType<long>()).ToArray();
			Dictionary<long, long> cases = await caseRows.FirstClosedOfSanctions(db, decidedBy);
			IEnumerable<Int64> people = appeals.Select(a => a.UserID).Concat(appeals.Where(a => a.DecidedByID != null).Select(a => a.DecidedByID!.Value));
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, people);

			return appeals.Select(a =>
			{
				sanctions.TryGetValue(a.SanctionID, out Sanction? s);
				return new StaffAppealResponse
				{
					Id = a.ID,
					SanctionId = a.SanctionID,
					Player = RealtimeMembers.StaffOf(a.UserID, names),
					Status = a.Status,
					Text = a.Text,
					CreatedAt = a.CreatedAt,
					DecidedAt = a.DecidedAt,
					DecisionReason = a.DecisionReason,
					DecidedBy = a.DecidedByID is long decider ? RealtimeMembers.StaffOf(decider, names) : null,
					SanctionType = s?.Type ?? "",
					SanctionReason = String.IsNullOrEmpty(s?.Reason) ? null : s!.Reason,
					SanctionCreatedAt = s?.CreatedAt ?? DateTime.UnixEpoch,
					SanctionExpiresAt = s?.ExpiresAt,
					SanctionLiftedAt = s?.LiftedAt,
					CaseId = cases.TryGetValue(a.SanctionID, out long caseID) ? caseID : s?.ReplacesID is long replaced && cases.TryGetValue(replaced, out long earlier) ? earlier : null
				};
			}).ToArray();
		}
	}
}
