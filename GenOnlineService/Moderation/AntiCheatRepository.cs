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
using Npgsql;
using System.Data.Common;
using System.Text;

namespace GenOnlineService
{
	// The anti-cheat findings: how the game's reports are stored and what staff review
	public sealed class AntiCheatRepository(Rules.RuleEvents ruleEvents)
	{
		public IQueryable<AntiCheatReviewRow> Rows(AppDbContext db, string kind)
		{
			return kind switch
			{
				AntiCheatReviewKinds.Modules => db.AnticheatModuleReports.AsNoTracking().Select(r => new AntiCheatReviewRow
				{
					ReportID = r.ReportId, UserID = r.UserId, MatchID = r.MatchId, ModuleName = r.ModuleName, ModulePath = r.ModulePath, ModuleSize = r.ModuleSize, ReportedAt = r.CreatedAt, ReviewedAt = r.ReviewedAt, ReviewedBy = r.ReviewedBy, CaseID = r.CaseID
				}),
				AntiCheatReviewKinds.IllegalRequests => db.AnticheatIllegalRequests.AsNoTracking().Select(r => new AntiCheatReviewRow
				{
					ReportID = r.ReportId, UserID = r.UserId, MatchID = r.MatchId, LobbyID = r.LobbyId, Request = r.Request, Detail = r.Detail, State = r.State,
					ReportedAt = r.CreatedAt, ReviewedAt = r.ReviewedAt, ReviewedBy = r.ReviewedBy, CaseID = r.CaseID
				}),
				AntiCheatReviewKinds.Eac => db.AnticheatEacFindings.AsNoTracking().Where(r => r.Source == AnticheatEacSources.Client).Select(r => new AntiCheatReviewRow
				{
					ReportID = r.ReportId, UserID = r.UserId, MatchID = r.MatchId, LobbyID = r.LobbyId > 0 ? r.LobbyId : null, EacKind = r.Kind, SelfReported = r.SelfReported,
					ReportedAt = r.CreatedAt, ReviewedAt = r.ReviewedAt, ReviewedBy = r.ReviewedBy, CaseID = r.CaseID
				}),
				AntiCheatReviewKinds.Epic => db.AnticheatEacFindings.AsNoTracking().Where(r => r.Source == AnticheatEacSources.Epic).Select(r => new AntiCheatReviewRow
				{
					ReportID = r.ReportId, UserID = r.UserId, MatchID = 0, EpicReferenceId = r.ReferenceId, EpicAction = r.SanctionAction, EpicPlacedAt = r.PlacedAt, EpicExpiresAt = r.ExpiresAt,
					ReportedAt = r.CreatedAt, ReviewedAt = r.ReviewedAt, ReviewedBy = r.ReviewedBy, CaseID = r.CaseID
				}),
				_ => Probes(db, kind).AsNoTracking().Select(r => new AntiCheatReviewRow
				{
					ReportID = r.ReportId, UserID = r.UserId, MatchID = r.MatchId, Reason = r.Reason, ReportedAt = r.CreatedAt, ReviewedAt = r.ReviewedAt, ReviewedBy = r.ReviewedBy, CaseID = r.CaseID
				})
			};
		}

		// The user ids lead the lookup so it reads the unique index of user, match and module
		public Task<List<AntiCheatReviewRow>> ModulesOfMatch(AppDbContext db, long matchID, IReadOnlyCollection<long> userIDs, CancellationToken cancellationToken = default)
		{
			List<long> users = userIDs.ToList();
			return Rows(db, AntiCheatReviewKinds.Modules)
				.Where(r => users.Contains(r.UserID) && r.MatchID == matchID)
				.OrderBy(r => r.UserID).ThenBy(r => r.ModuleName)
				.ToListAsync(cancellationToken);
		}

		// a sign-in device report has match 0
		private IQueryable<AnticheatProbeReport> Probes(AppDbContext db, string kind)
		{
			return kind == AntiCheatReviewKinds.Devices
				? db.AnticheatProbeReports.Where(r => r.MatchId == 0)
				: db.AnticheatProbeReports.Where(r => r.MatchId != 0);
		}

		public async Task<int> Decide(AppDbContext db, string kind, long[] ids, long userID, long reviewerID, long caseID, DateTime now, CancellationToken cancellationToken = default)
		{
			return kind switch
			{
				AntiCheatReviewKinds.Modules => await db.AnticheatModuleReports
					.Where(r => ids.Contains(r.ReportId) && r.UserId == userID && r.ReviewedAt == null)
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now).SetProperty(r => r.ReviewedBy, reviewerID).SetProperty(r => r.CaseID, caseID), cancellationToken),
				AntiCheatReviewKinds.IllegalRequests => await db.AnticheatIllegalRequests
					.Where(r => ids.Contains(r.ReportId) && r.UserId == userID && r.ReviewedAt == null)
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now).SetProperty(r => r.ReviewedBy, reviewerID).SetProperty(r => r.CaseID, caseID), cancellationToken),
				AntiCheatReviewKinds.Eac or AntiCheatReviewKinds.Epic => await db.AnticheatEacFindings
					.Where(r => ids.Contains(r.ReportId) && r.UserId == userID && r.ReviewedAt == null && r.Source == (kind == AntiCheatReviewKinds.Epic ? AnticheatEacSources.Epic : AnticheatEacSources.Client))
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now).SetProperty(r => r.ReviewedBy, reviewerID).SetProperty(r => r.CaseID, caseID), cancellationToken),
				AntiCheatReviewKinds.Probes or AntiCheatReviewKinds.Devices => await Probes(db, kind)
					.Where(r => ids.Contains(r.ReportId) && r.UserId == userID && r.ReviewedAt == null)
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now).SetProperty(r => r.ReviewedBy, reviewerID).SetProperty(r => r.CaseID, caseID), cancellationToken),
				_ => 0
			};
		}

		// the log category staff know from the static queries
		private static readonly ILogger s_log = AppLog.For(typeof(Database.AntiCheat));

		// An open device finding (match 0) with the same reason, which is not raised twice
		public Task<bool> HasOpenDeviceFinding(AppDbContext db, Int64 userID, string reason) =>
			db.AnticheatProbeReports.AnyAsync(r => r.UserId == userID && r.MatchId == 0 && r.ReviewedAt == null && r.Reason == reason);

		// the witnesses of each EAC finding, in witness order
		public async Task<Dictionary<long, List<AnticheatEacWitness>>> EacWitnessesOf(AppDbContext db, IReadOnlyCollection<long> findingIDs, CancellationToken cancellationToken = default) =>
			findingIDs.Count == 0 ? [] : (await db.AnticheatEacWitnesses.AsNoTracking()
				.Where(w => findingIDs.Contains(w.FindingId)).OrderBy(w => w.WitnessId).ToListAsync(cancellationToken))
				.GroupBy(w => w.FindingId).ToDictionary(g => g.Key, g => g.ToList());

		private void RaiseReport(Int64 userId, Int64 matchId, string kind)
		{
			ruleEvents.Raise(GenOnlineService.Rules.RuleEvent.Of(GenOnlineService.Rules.RuleTriggers.AnticheatReport, userId, null,
				(GenOnlineService.Rules.RuleEventFields.MatchId, matchId), (GenOnlineService.Rules.RuleEventFields.AnticheatKind, kind)));
		}

		private static DbParameter CreateParameter(string name, object value)
		{
			return new NpgsqlParameter(name, value);
		}

		// PostgreSQL stores microseconds, so a stored time reads back as it was written
		private static DateTime TruncateToMicroseconds(DateTime value)
		{
			return new DateTime(value.Ticks - (value.Ticks % 10), DateTimeKind.Utc);
		}

		// false on a real database error; true when stored or already there
		public async Task<bool> FlagAccountForReview_Modules(AppDbContext db, Int64 userId, ulong matchId, IReadOnlyList<AcModuleReport> modules)
		{
			if (modules.Count == 0)
			{
				return true;
			}

			try
			{
				const int ChunkSize = 200;
				DateTime now = TruncateToMicroseconds(DateTime.UtcNow);

				for (int offset = 0; offset < modules.Count; offset += ChunkSize)
				{
					int count = Math.Min(ChunkSize, modules.Count - offset);

					// Only parameter placeholders are concatenated here, all values are bound as parameters
					StringBuilder sql = new StringBuilder("INSERT INTO anticheat_module_reports (user_id, match_id, module_name, module_path, module_size, created_at) VALUES ");
					List<object> parameters = new List<object>(3 + (count * 3));
					parameters.Add(CreateParameter("@uid", userId));
					parameters.Add(CreateParameter("@mid", (long)matchId));
					parameters.Add(CreateParameter("@at", now));

					for (int i = 0; i < count; ++i)
					{
						AcModuleReport module = modules[offset + i];

						if (i > 0)
						{
							sql.Append(',');
						}

						sql.Append("(@uid, @mid, @n").Append(i).Append(", @p").Append(i).Append(", @s").Append(i).Append(", @at)");
						parameters.Add(CreateParameter("@n" + i, module.ModuleName));
						parameters.Add(CreateParameter("@p" + i, module.ModulePath));
						parameters.Add(CreateParameter("@s" + i, (long)module.ModuleSize));
					}

					// repeats on the unique key (user_id, match_id, module_name) are ignored; other errors surface
					sql.Append(" ON CONFLICT (user_id, match_id, module_name) DO NOTHING");

					await db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters);
				}

				AppMetrics.RecordSecurityAction("anticheat_module_review", "success");
				RaiseReport(userId, (long)matchId, AntiCheatReviewKinds.Modules);
				return true;
			}
			catch (Exception ex)
			{
				if (DbHelpers.IsUniqueViolation(ex))
				{
					return true;
				}

				AppMetrics.RecordSecurityAction("anticheat_module_review", "error");
				s_log.LogError(ex, "FlagAccountForReview_Modules failed");
				return false;
			}
		}

		// Rows wait from before the allow list covered their module, so staff never decide them one by one. The rows of a player with
		// an open case stay, because a case without waiting signals leaves the queue and cannot be closed.
		// Each player is locked like a claim does, so a case that is being opened is seen.
		public async Task<int> CloseAllowedModules(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(utcNow);
			var waiting = await db.AnticheatModuleReports.AsNoTracking().Where(r => r.ReviewedAt == null)
				.Select(r => new { r.ReportId, r.UserId, r.ModuleName, r.ModulePath }).ToListAsync(cancellationToken);

			int closed = 0;
			foreach (var player in waiting.Where(r => AntiCheatModuleAllowList.IsAllowed(r.ModuleName, r.ModulePath)).GroupBy(r => r.UserId, r => r.ReportId))
			{
				long[] ids = player.ToArray();
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				await CaseRepository.LockPlayer(db, player.Key, cancellationToken);
				closed += await db.AnticheatModuleReports
					.Where(r => ids.Contains(r.ReportId) && r.ReviewedAt == null && !db.ModerationCases.Any(c => c.UserID == r.UserId && c.Status == ModerationCaseStatuses.Open))
					.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now), cancellationToken);
				await transaction.CommitAsync(cancellationToken);
			}
			return closed;
		}

		// Keeps the oldest waiting sign-in finding per player and reason
		public Task<int> CloseRepeatedDeviceFindings(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime now = TruncateToMicroseconds(utcNow);
			return db.AnticheatProbeReports
				.Where(r => r.MatchId == 0 && r.ReviewedAt == null
					&& db.AnticheatProbeReports.Any(o => o.MatchId == 0 && o.ReviewedAt == null && o.UserId == r.UserId && o.Reason == r.Reason && o.ReportId < r.ReportId))
				.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReviewedAt, now), cancellationToken);
		}

		// A sign-in finding (match 0) that still waits gets no second row, but the automated rules see every one.
		// The player is locked from the check to the insert, so two sign-ins at once leave one row.
		public async Task FlagAccountForReview_SuspectProbes(AppDbContext db, Int64 userId, ulong matchId, string reason)
		{
			try
			{
				await using var transaction = matchId == 0 ? await db.Database.BeginTransactionAsync() : null;
				if (transaction != null)
				{
					await CaseRepository.LockPlayer(db, userId, default);
					if (await HasOpenDeviceFinding(db, userId, reason))
					{
						await transaction.CommitAsync();
						RaiseReport(userId, 0, AntiCheatReviewKinds.Devices);
						return;
					}
				}

				db.AnticheatProbeReports.Add(new AnticheatProbeReport
				{
					UserId = userId,
					MatchId = (long)matchId,
					Reason = reason,
					CreatedAt = TruncateToMicroseconds(DateTime.UtcNow)
				});

				await db.SaveChangesAsync();
				if (transaction != null)
				{
					await transaction.CommitAsync();
				}
				AppMetrics.RecordSecurityAction("anticheat_probe_review", "success");
				RaiseReport(userId, (long)matchId, matchId == 0 ? AntiCheatReviewKinds.Devices : AntiCheatReviewKinds.Probes);
			}
			catch (Exception ex)
			{
				AppMetrics.RecordSecurityAction("anticheat_probe_review", "error");
				s_log.LogError(ex, "FlagAccountForReview_SuspectProbes failed");
			}
		}

		// false on a real database error; true when stored or already there
		public async Task<bool> FlagAccountForReview_IllegalRequest(AppDbContext db, AnticheatIllegalRequest report)
		{
			try
			{
				db.AnticheatIllegalRequests.Add(report);
				await db.SaveChangesAsync();
				AppMetrics.RecordSecurityAction("anticheat_illegal_request_review", "success");
				RaiseReport(report.UserId, report.MatchId, AntiCheatReviewKinds.IllegalRequests);
				return true;
			}
			catch (Exception ex)
			{
				if (DbHelpers.IsUniqueViolation(ex))
				{
					return true;
				}

				AppMetrics.RecordSecurityAction("anticheat_illegal_request_review", "error");
				s_log.LogError(ex, "FlagAccountForReview_IllegalRequest failed");
				return false;
			}
		}

		// Epic does not sign these client reports, so a finding about another player is corroborated by its distinct witnesses and a self reported one is a signal only
		public async Task<bool> RecordEacEvent(AppDbContext db, EacEventReport report)
		{
			bool self = report.TargetUserId == report.ReporterId;
			Task<AnticheatEacFinding?> Find() => db.AnticheatEacFindings.AsNoTracking().FirstOrDefaultAsync(f => f.UserId == report.TargetUserId && f.MatchId == report.MatchId
				&& f.LobbyId == report.LobbyId && f.Kind == report.Kind && f.SelfReported == self);
			try
			{
				DateTime now = TruncateToMicroseconds(report.At);
				AnticheatEacFinding? finding = await Find();
				bool created = false;
				if (finding == null)
				{
					finding = new AnticheatEacFinding { UserId = report.TargetUserId, MatchId = report.MatchId, LobbyId = report.LobbyId, Kind = report.Kind, SelfReported = self, CreatedAt = now };
					db.AnticheatEacFindings.Add(finding);
					try
					{
						await db.SaveChangesAsync();
						created = true;
					}
					catch (Exception ex) when (DbHelpers.IsUniqueViolation(ex))
					{
						// another witness stored the finding first
						db.ChangeTracker.Clear();
						finding = await Find() ?? throw new InvalidOperationException("EAC finding vanished", ex);
					}
				}

				db.AnticheatEacWitnesses.Add(new AnticheatEacWitness
				{
					FindingId = finding.ReportId, ReporterId = report.ReporterId, Action = report.Action, ReasonCode = report.ReasonCode, ViolationType = report.ViolationType,
					Details = report.Details, CreatedAt = now
				});
				try
				{
					await db.SaveChangesAsync();
				}
				catch (Exception ex) when (DbHelpers.IsUniqueViolation(ex))
				{
				}

				AppMetrics.RecordSecurityAction("anticheat_eac_review", "success");
				if (created)
				{
					RaiseReport(report.TargetUserId, report.MatchId, AntiCheatReviewKinds.Eac);
				}
				return true;
			}
			catch (Exception ex)
			{
				AppMetrics.RecordSecurityAction("anticheat_eac_review", "error");
				s_log.LogError(ex, "RecordEacEvent failed");
				return false;
			}
		}

		// a sanction Epic no longer returns stays as history, and nothing acts on the player without staff
		public async Task<bool> RecordEpicSanctions(AppDbContext db, Int64 userId, IReadOnlyList<EpicSanction> sanctions, DateTime at)
		{
			try
			{
				DateTime now = TruncateToMicroseconds(at);
				bool created = false;
				foreach (EpicSanction sanction in sanctions)
				{
					if (await db.AnticheatEacFindings.AsNoTracking().AnyAsync(f => f.UserId == userId && f.Source == AnticheatEacSources.Epic && f.ReferenceId == sanction.ReferenceId))
					{
						continue;
					}
					db.AnticheatEacFindings.Add(new AnticheatEacFinding
					{
						UserId = userId, Kind = AnticheatEacSources.EpicKind, Source = AnticheatEacSources.Epic, ReferenceId = sanction.ReferenceId, SanctionAction = sanction.Action,
						PlacedAt = TruncateToMicroseconds(sanction.PlacedAt), ExpiresAt = sanction.ExpiresAt is DateTime expires ? TruncateToMicroseconds(expires) : null, CreatedAt = now
					});
					try
					{
						await db.SaveChangesAsync();
						created = true;
					}
					catch (Exception ex) when (DbHelpers.IsUniqueViolation(ex))
					{
						// another check stored the sanction first
						db.ChangeTracker.Clear();
					}
				}

				AppMetrics.RecordSecurityAction("anticheat_epic_review", "success");
				if (created)
				{
					RaiseReport(userId, 0, AntiCheatReviewKinds.Epic);
				}
				return true;
			}
			catch (Exception ex)
			{
				AppMetrics.RecordSecurityAction("anticheat_epic_review", "error");
				s_log.LogError(ex, "RecordEpicSanctions failed");
				return false;
			}
		}
	}
}
