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
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace GenOnlineService
{
	// The offences staff pick from when they sanction, and the outcome suggested for a repeat
	public sealed class OffenceService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, OffenceRepository repository, UserRepository users)
	{
		private static readonly Regex s_code = new Regex("^[a-z][a-z0-9_]{1,31}$", RegexOptions.CultureInvariant);

		public static OffenceInfo Describe(SanctionOffence row) => new()
		{
			Id = row.ID,
			Code = row.Code,
			Title = row.Title,
			PlayerText = row.PlayerText,
			Ladder = Database.Offences.LadderOf(row),
			LookbackDays = row.LookbackDays,
			Position = row.Position,
			Enabled = row.Enabled
		};

		private async Task<OffencesResponse> AnswerAsync(AppDbContext db) =>
			new() { Offences = (await repository.ListAsync(db)).Select(Describe).ToArray() };

		// Whoever may sanction picks from the list, whoever manages it sees it too
		public async Task<Result<OffencesResponse>> ListAsync(Func<string, Task<Failure?>> requirePermission)
		{
			if (await RequireAnyAsync(requirePermission, Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.ModerationOffencesManage) is Failure denied)
			{
				return denied;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return Result.Success(await AnswerAsync(db));
		}

		public async Task<Result<OffenceSuggestionResponse>> SuggestAsync(Int64 userID, Int64 offenceID, Func<string, Task<Failure?>> requirePermission)
		{
			if (await RequireAnyAsync(requirePermission, Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan) is Failure denied)
			{
				return denied;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (userID <= 0 || !await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			SanctionOffence? offence = await repository.GetEnabled(db, offenceID);
			if (offence == null)
			{
				return Result.NotFound("offence");
			}

			OffenceSuggestion suggestion = await repository.SuggestAsync(db, offence, userID, DateTime.UtcNow);
			return Result.Success(new OffenceSuggestionResponse
			{
				OffenceId = offence.ID,
				Step = suggestion.Step,
				Suggested = Database.Offences.LadderOf(offence)[suggestion.Step],
				Count = suggestion.Count,
				LookbackDays = offence.LookbackDays
			});
		}

		public async Task<Result<OffencesResponse>> CreateAsync(Database.ModerationActor actor, OffenceRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationOffencesManage) is Failure denied)
			{
				return denied;
			}
			if (Validate(request) is Failure invalid)
			{
				return invalid;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			int position = (await repository.LastPosition(db) ?? -1) + 1;
			var row = new SanctionOffence { Position = position };
			Apply(row, request);
			db.SanctionOffences.Add(row);
			return await SaveAsync(db, actor, ModerationActions.OffenceCreate, () => row.ID, null, row);
		}

		public async Task<Result<OffencesResponse>> UpdateAsync(Database.ModerationActor actor, Int64 offenceID, OffenceRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationOffencesManage) is Failure denied)
			{
				return denied;
			}
			if (Validate(request) is Failure invalid)
			{
				return invalid;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			SanctionOffence? row = await repository.GetTracked(db, offenceID);
			if (row == null)
			{
				return Result.NotFound("offence");
			}
			OffenceInfo before = Describe(row);
			Apply(row, request);
			return await SaveAsync(db, actor, ModerationActions.OffenceUpdate, () => row.ID, before, row);
		}

		public async Task<Result<OffencesResponse>> ReorderAsync(Database.ModerationActor actor, OffenceReorderRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationOffencesManage) is Failure denied)
			{
				return denied;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			List<SanctionOffence> rows = await repository.AllTracked(db);
			IReadOnlyList<long> ids = request.Ids ?? [];
			if (ids.Count != rows.Count || ids.Distinct().Count() != ids.Count || rows.Any(r => !ids.Contains(r.ID)))
			{
				return Result.Invalid("ids");
			}

			long[] before = rows.OrderBy(r => r.Position).ThenBy(r => r.ID).Select(r => r.ID).ToArray();
			foreach (SanctionOffence row in rows)
			{
				row.Position = ids.ToList().IndexOf(row.ID);
			}
			audit.AddAuditRow(db, Database.AuditEntries.Of(actor, ModerationActions.OffenceReorder, AuditTargetKinds.Offence, null, null, new { before, after = ids }, DateTime.UtcNow));
			await db.SaveChangesAsync();
			db.ChangeTracker.Clear();
			return Result.Success(await AnswerAsync(db));
		}

		// An offence any sanction carries stays, as a disabled one keeps the history readable
		public async Task<Result<OffencesResponse>> DeleteAsync(Database.ModerationActor actor, Int64 offenceID, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationOffencesManage) is Failure denied)
			{
				return denied;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			SanctionOffence? row = await repository.GetTracked(db, offenceID);
			if (row == null)
			{
				return Result.NotFound("offence");
			}
			if (await repository.IsUsed(db, offenceID))
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.Conflict, new { What = "offence" });
			}

			db.SanctionOffences.Remove(row);
			audit.AddAuditRow(db, Database.AuditEntries.Of(actor, ModerationActions.OffenceDelete, AuditTargetKinds.Offence, row.ID, null, new { before = Describe(row) }, DateTime.UtcNow));
			await db.SaveChangesAsync();
			db.ChangeTracker.Clear();
			return Result.Success(await AnswerAsync(db));
		}

		// The row is saved first, so a new offence has its id for the audit row; both go in one transaction
		private async Task<Result<OffencesResponse>> SaveAsync(AppDbContext db, Database.ModerationActor actor, string action, Func<Int64> id, OffenceInfo? before, SanctionOffence after)
		{
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync();
				await db.SaveChangesAsync();
				audit.AddAuditRow(db, Database.AuditEntries.Of(actor, action, AuditTargetKinds.Offence, id(), null, new { before, after = Describe(after) }, DateTime.UtcNow));
				await db.SaveChangesAsync();
				await transaction.CommitAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.Conflict, new { What = "code" });
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return Result.Success(await AnswerAsync(db));
		}

		private static void Apply(SanctionOffence row, OffenceRequest request)
		{
			row.Code = request.Code!;
			row.Title = request.Title!.Trim();
			row.PlayerText = request.PlayerText!.Trim();
			row.Ladder = Database.Offences.LadderText(request.Ladder!.Select(Normalized).ToArray());
			row.LookbackDays = request.LookbackDays!.Value;
			row.Enabled = request.Enabled ?? true;
		}

		// A permanent flag only on a permanent ban, so equal outcomes compare equal
		private static OffenceStep Normalized(OffenceStep step) => step with
		{
			DurationS = step.Type is SanctionType.Kick or SanctionType.Warn ? null : step.DurationS,
			Permanent = step.Permanent == true ? true : null
		};

		public static Failure? Validate(OffenceRequest request)
		{
			if (request.Code == null || !s_code.IsMatch(request.Code))
			{
				return Result.Invalid("code");
			}
			if (String.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > Database.Offences.TitleMaxLength)
			{
				return Result.Invalid("title");
			}
			if (String.IsNullOrWhiteSpace(request.PlayerText) || request.PlayerText.Trim().Length > ModerationManager.MaximumReasonLength)
			{
				return Result.Invalid("player_text");
			}
			if (request.Ladder is not { Count: > 0 and <= Database.Offences.MaxSteps } ladder || !ladder.All(IsValidStep))
			{
				return Result.Invalid("ladder");
			}
			if (request.LookbackDays is not (> 0 and <= Database.Offences.MaxLookbackDays))
			{
				return Result.Invalid("lookback_days");
			}
			return null;
		}

		private static bool IsValidStep(OffenceStep step) => step.Type switch
		{
			SanctionType.Kick or SanctionType.Warn => step.DurationS == null && step.Permanent != true,
			// a ladder step has no room to name
			SanctionType.RoomMute => false,
			SanctionType.Mute => step.Permanent != true && SanctionActions.CheckDuration(step.DurationS, required: true) == null,
			_ => step.Permanent == true ? step.DurationS == null : SanctionActions.CheckDuration(step.DurationS, required: true) == null
		};

		private static async Task<Failure?> RequireAnyAsync(Func<string, Task<Failure?>> requirePermission, params string[] permissions)
		{
			foreach (string permission in permissions)
			{
				if (await requirePermission(permission) == null)
				{
					return null;
				}
			}
			return Result.Forbidden(permissions[0]);
		}
	}
}
