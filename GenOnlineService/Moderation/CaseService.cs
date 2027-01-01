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
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rules;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The review of players: the queue, who holds a case and how it is decided. The caller checked which signal kinds the staff member may review
	public sealed class CaseService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, AuditRepository audit, CaseRepository caseRows, CaseMediaRepository mediaRows, ReporterRepository reporterRows, SanctionRepository sanctionRows,
		SanctionService sanctioning, UserRepository userRows, Names.DisplayNameRepository nameRows, ChatLogRepository chatLogs, ICaseNotices notices, AppealRepository appealRows, AntiCheatRepository antiCheat, MatchRepository matchRows, Rules.RuleRepository ruleRows)
	{
		private const int MatchesShown = 10;

		// Only the first candidates are tried, so a call answers empty when all of them were claimed between the queue read and the claim
		private const int ClaimNextCandidates = 50;

		public async Task<(int Total, CasesResponse Response)> ListAsync(IReadOnlyCollection<string> kinds, long me, string claimed, string escalated, bool senior, int skip, int take, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await QueueAsync(db, kinds, me, claimed, skip, take, cancellationToken, escalated, senior);
		}

		// What waits about the player. Shows chat and anti-cheat evidence, so every read is audited
		public async Task<Result<CaseResponse>> WaitingAsync(long me, long userID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await userRows.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			await caseRows.Touch(db, userID, me, DateTime.UtcNow, cancellationToken);
			CaseResponse response = await DetailAsync(db, userID, null, kinds, cancellationToken);
			await audit.LogAction(db, SanctionActions.ApiActorOf(me), ModerationActions.CaseView, AuditTargetKinds.User, userID, null, new { signals = response.Signals.Count });
			return Result.Success(response);
		}

		public async Task<Result<CaseResponse>> DecidedAsync(long me, long caseID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			ModerationCase? found = caseID > 0 ? await caseRows.Get(db, caseID, cancellationToken) : null;
			if (found == null || found.Status != ModerationCaseStatuses.Closed)
			{
				return Result.NotFound("case");
			}
			CaseResponse response = await DetailAsync(db, found.UserID, found, kinds, cancellationToken);
			await audit.LogAction(db, SanctionActions.ApiActorOf(me), ModerationActions.CaseView, AuditTargetKinds.Case, caseID, null, new { user_id = found.UserID });
			return Result.Success(response);
		}

		public async Task<Result<CaseSummary>> ClaimAsync(long me, long userID, ClaimCaseRequest? request, bool senior, CancellationToken cancellationToken)
		{
			string? note = String.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
			if (request?.TakeOver == true && note == null)
			{
				return Result.Invalid("note");
			}
			if (TooLong(note) is Failure tooLong)
			{
				return tooLong;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await userRows.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			Database.CaseClaim claim = await caseRows.Claim(db, userID, me, DateTime.UtcNow, request?.TakeOver == true, note, senior, cancellationToken);
			if (claim.Result == Database.CaseClaimResult.Escalated)
			{
				return Result.Forbidden(Permissions.ModerationEscalations);
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new HashSet<long> { me, claim.Case.ClaimedByID ?? me, claim.Case.EscalatedByID ?? me });
			if (claim.Result == Database.CaseClaimResult.Held)
			{
				return Result.Fail(RestCodes.Conflict, new { What = "claim", Holder = cards.StaffOf(claim.Case.ClaimedByID!.Value, names).Name });
			}
			return Result.Success(CaseActions.SummaryOf(cards, claim.Case, names));
		}

		// Null when nothing is left to claim
		public async Task<ClaimedCaseResponse?> ClaimNextAsync(long me, IReadOnlyCollection<string> kinds, bool mine, bool senior, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			ModerationCase? next = await ClaimNextAsync(db, kinds, me, mine, cancellationToken, senior);
			if (next == null)
			{
				return null;
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new HashSet<long> { next.UserID, me });
			return new ClaimedCaseResponse
			{
				Player = cards.StaffOf(next.UserID, names),
				Case = new CaseSummary { Id = next.ID, Status = next.Status, OpenedAt = next.OpenedAt, ClaimedBy = cards.StaffOf(me, names), ClaimedAt = next.ClaimedAt }
			};
		}

		public async Task<Result<CaseSummary>> EscalateAsync(long me, long userID, EscalateCaseRequest? request, CancellationToken cancellationToken)
		{
			string note = request?.Note?.Trim() ?? "";
			if (note.Length == 0)
			{
				return Result.Invalid("note");
			}
			if (TooLong(note) is Failure tooLong)
			{
				return tooLong;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.CaseEscalateResult result = await caseRows.Escalate(db, userID, me, note, DateTime.UtcNow, cancellationToken);
			if (result != Database.CaseEscalateResult.Done)
			{
				return Result.Fail(RestCodes.Conflict, new { What = result == Database.CaseEscalateResult.AlreadyEscalated ? "escalation" : "claim" });
			}
			return await SummaryAsync(db, userID, cancellationToken);
		}

		public async Task<Result<CaseSummary>> ReturnAsync(long me, long userID, EscalateCaseRequest? request, CancellationToken cancellationToken)
		{
			string? note = String.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
			if (TooLong(note) is Failure tooLong)
			{
				return tooLong;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (await caseRows.Return(db, userID, me, note, DateTime.UtcNow, cancellationToken) != Database.CaseEscalateResult.Done)
			{
				return Result.NotFound("escalation");
			}
			return await SummaryAsync(db, userID, cancellationToken);
		}

		private async Task<Result<CaseSummary>> SummaryAsync(AppDbContext db, long userID, CancellationToken cancellationToken)
		{
			ModerationCase? open = await caseRows.GetOpen(db, userID, cancellationToken);
			if (open == null)
			{
				return Result.NotFound("case");
			}
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, new[] { open.ClaimedByID ?? 0, open.EscalatedByID ?? 0 }.Where(id => id > 0).ToHashSet());
			return Result.Success(CaseActions.SummaryOf(cards, open, names));
		}

		public async Task<Result<Empty>> ReleaseAsync(long me, long userID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await caseRows.Release(db, userID, me, cancellationToken) ? Result.Success() : Result.Fail(RestCodes.Conflict, new { What = "claim" });
		}

		// Decides the listed signals at once: no action, or the sanction applied first (with its own permission and rank
		// checks). Signals another staff member decided meanwhile are skipped; when none still waits the answer is conflict.
		public async Task<Result<CloseCaseResponse>> CloseAsync(long me, long userID, CloseCaseRequest? request, IReadOnlyCollection<string> kinds, Func<string, Task<Failure?>> requirePermission, CancellationToken cancellationToken)
		{
			if (CaseActions.Validate(request, kinds) is Failure invalid)
			{
				return invalid;
			}

			await using (AppDbContext check = await dbFactory.CreateDbContextAsync(cancellationToken))
			{
				if (userID <= 0 || !await userRows.Exists(check, userID))
				{
					return Result.NotFound("user");
				}
				ModerationCase? open = await caseRows.GetOpen(check, userID, cancellationToken);
				if (open?.EscalatedAt != null && await requirePermission(Permissions.ModerationEscalations) is Failure denied)
				{
					return denied;
				}
				// checked before the sanction, so a refused close applies nothing
				if (open != null && Database.Cases.HeldByOther(open, me, DateTime.UtcNow))
				{
					return Result.Fail(RestCodes.Conflict, new { What = "claim" });
				}
			}

			long? sanctionID = null;
			if (request!.Sanction != null)
			{
				CreateSanctionRequest sanction = request.Sanction with { Reason = request.Sanction.Reason ?? request.Note };
				Result<CreateSanctionResponse> applied = await sanctioning.CreateAsync(me, userID, sanction, requirePermission);
				if (!applied.Ok)
				{
					return new Failure(applied.Code!, applied.Params!);
				}
				sanctionID = applied.Data!.SanctionId;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.ModerationActor actor = SanctionActions.ApiActorOf(me);
			string? note = String.IsNullOrWhiteSpace(request.Note) ? null : request.Note;
			(Database.CaseCloseResult result, ModerationCase? closed, int decided) = await caseRows.Close(db, userID,
				request.Signals!.Select(s => new Database.CaseSignalKey(s.Kind!, s.Id)).ToArray(), me, actor.Kind, request.Outcome!, note, sanctionID, DateTime.UtcNow, cancellationToken);
			if (result == Database.CaseCloseResult.NothingWaiting)
			{
				return Result.Fail(RestCodes.Conflict, new { What = "case" });
			}

			// a sanction that came from a report keeps pointing at it, as the appeal and evidence pages read it
			long? report = request.Signals!.Where(s => s.Kind == CaseSignalKinds.Report).Select(s => (long?)s.Id).FirstOrDefault();
			if (sanctionID != null && report != null)
			{
				await sanctionRows.LinkReport(db, sanctionID.Value, report.Value, cancellationToken);
			}
			await audit.LogAction(db, actor, ModerationActions.CaseClose, AuditTargetKinds.Case, closed!.ID, note,
				new { user_id = userID, outcome = request.Outcome, decided, sanction_id = sanctionID, signals = request.Signals!.Select(s => $"{s.Kind}:{s.Id}").ToArray() });
			await TellReportersAsync(db, closed.ID, cancellationToken);
			return Result.Success(new CloseCaseResponse { CaseId = closed.ID, Decided = decided, SanctionId = sanctionID });
		}

		// shortcut: the queue is built and paged in memory, fine for hundreds of players with waiting signals; page in the database past that
		public async Task<(int Total, CasesResponse Response)> QueueAsync(AppDbContext db, IReadOnlyCollection<string> kinds, long me, string claimed, int skip, int take, CancellationToken cancellationToken, string escalated = "all", bool senior = false)
		{
			Dictionary<long, Database.CaseQueueEntry> entries = await caseRows.Queue(db, kinds, cancellationToken);
			long[] ids = entries.Keys.ToArray();
			Dictionary<long, ModerationCase> claims = await caseRows.OpenOf(db, ids, cancellationToken);

			DateTime now = DateTime.UtcNow;
			IEnumerable<Database.CaseQueueEntry> rows = entries.Values;
			if (claimed == "mine")
			{
				rows = rows.Where(e => claims.TryGetValue(e.UserID, out ModerationCase? c) && c.ClaimedByID == me);
			}
			else if (claimed == "unclaimed")
			{
				rows = rows.Where(e => !claims.TryGetValue(e.UserID, out ModerationCase? c) || !Database.Cases.IsLive(c, now));
			}
			HashSet<long> escalatedIDs = CaseActions.EscalatedOf(claims);
			if (escalated == "only")
			{
				rows = rows.Where(e => escalatedIDs.Contains(e.UserID));
			}
			else if (escalated == "exclude")
			{
				rows = rows.Where(e => !escalatedIDs.Contains(e.UserID));
			}
			List<Database.CaseQueueEntry> ordered = CaseActions.Ordered(rows, senior ? escalatedIDs : null).ToList();
			List<Database.CaseQueueEntry> page = ordered.Skip(skip).Take(take).ToList();
			long[] pageIDs = page.Select(e => e.UserID).ToArray();

			Dictionary<long, DateTime> created = await userRows.CreatedAtOf(db, pageIDs, cancellationToken);
			HashSet<long> banned = (await SanctionRepository.ActiveSanctions(db, SanctionTypes.Ban, now).Where(s => pageIDs.Contains(s.UserID)).Select(s => s.UserID).ToListAsync(cancellationToken)).ToHashSet();
			HashSet<long> muted = (await SanctionRepository.ActiveSanctions(db, SanctionTypes.Mute, now).Where(s => pageIDs.Contains(s.UserID)).Select(s => s.UserID).ToListAsync(cancellationToken)).ToHashSet();
			Dictionary<long, int> prior = await caseRows.ClosedCountsOf(db, pageIDs, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, pageIDs
				.Concat(page.SelectMany(e => claims.TryGetValue(e.UserID, out ModerationCase? c) ? new[] { c.ClaimedByID ?? 0, c.EscalatedByID ?? 0 } : [])).Where(id => id > 0).ToHashSet());

			return (ordered.Count, new CasesResponse
			{
				Cases = page.Select(e =>
				{
					ModerationCase? claim = claims.GetValueOrDefault(e.UserID);
					return new CaseQueueRow
					{
						Player = cards.StaffOf(e.UserID, names),
						AccountCreatedAt = created.GetValueOrDefault(e.UserID),
						Banned = banned.Contains(e.UserID),
						Muted = muted.Contains(e.UserID),
						PriorCases = prior.GetValueOrDefault(e.UserID),
						Waiting = e.Waiting,
						FirstAt = e.FirstAt,
						LastAt = e.LastAt,
						ClaimedBy = claim?.ClaimedByID is long by ? cards.StaffOf(by, names) : null,
						ClaimedAt = claim?.ClaimedAt,
						ClaimExpired = claim?.ClaimedByID != null && !Database.Cases.IsLive(claim, now),
						Escalation = CaseEscalation.Of(cards, claim, names),
						Priority = CaseActions.PriorityOf(e.Waiting)
					};
				}).ToArray()
			});
		}

		// claimed=mine answers the caller's own first claimed case and claims nothing
		public async Task<ModerationCase?> ClaimNextAsync(AppDbContext db, IReadOnlyCollection<string> kinds, long me, bool mine, CancellationToken cancellationToken, bool senior = false)
		{
			Dictionary<long, Database.CaseQueueEntry> entries = await caseRows.Queue(db, kinds, cancellationToken);
			Dictionary<long, ModerationCase> claims = await caseRows.OpenOf(db, entries.Keys.ToArray(), cancellationToken);
			if (mine)
			{
				return CaseActions.Ordered(entries.Values.Where(e => claims.TryGetValue(e.UserID, out ModerationCase? c) && c.ClaimedByID == me)).Select(e => claims[e.UserID]).FirstOrDefault();
			}
			DateTime now = DateTime.UtcNow;
			HashSet<long> escalated = CaseActions.EscalatedOf(claims);
			long[] candidates = CaseActions.Ordered(entries.Values.Where(e => (!claims.TryGetValue(e.UserID, out ModerationCase? c) || !Database.Cases.IsLive(c, now)) && (senior || !escalated.Contains(e.UserID))), senior ? escalated : null)
				.Take(ClaimNextCandidates).Select(e => e.UserID).ToArray();
			return await caseRows.ClaimNext(db, candidates, kinds, me, now, senior, cancellationToken);
		}

		public async Task<CaseResponse> DetailAsync(AppDbContext db, long userID, ModerationCase? decided, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			List<Database.CaseSignalRow> rows = await caseRows.Signals(db, userID, decided?.ID, kinds, cancellationToken);
			ModerationCase? shown = decided ?? await caseRows.GetOpen(db, userID, cancellationToken);
			List<ModerationCase> history = await caseRows.History(db, userID, CaseActions.PriorCasesShown, cancellationToken);

			Dictionary<long, Database.Chat.ReportEvidence> evidence = rows.Where(r => r.Report != null).ToDictionary(r => r.ID, r => Database.Chat.ReadEvidence(r.Report!));
			HashSet<long> people = [userID];
			people.UnionWith(rows.Where(r => r.Report != null).Select(r => r.Report!.ReporterID));
			people.UnionWith(evidence.Values.SelectMany(e => e.SenderIDs));
			long[] eacIDs = rows.Where(r => r.Kind == AntiCheatReviewKinds.Eac).Select(r => r.ID).ToArray();
			Dictionary<long, List<AnticheatEacWitness>> witnesses = await antiCheat.EacWitnessesOf(db, eacIDs, cancellationToken);
			people.UnionWith(witnesses.Values.SelectMany(list => list).Select(w => w.ReporterId));
			people.UnionWith(history.Append(shown).Where(c => c != null).SelectMany(c => new[] { c!.ClaimedByID ?? 0, c.ClosedByID ?? 0, c.EscalatedByID ?? 0 }).Where(id => id > 0));
			Dictionary<Database.CaseSignalKey, List<CaseMedia>> media = await mediaRows.Of(db, rows.Select(r => new Database.CaseSignalKey(r.Kind, r.ID)).ToArray(), cancellationToken);
			people.UnionWith(media.Values.SelectMany(list => list).Where(m => m.AddedByKind == AuditActorKinds.User && m.AddedByID > 0).Select(m => m.AddedByID!.Value));
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, people);
			long[] reporterIDs = rows.Where(r => r.Report != null).Select(r => r.Report!.ReporterID).Concat(witnesses.Values.SelectMany(list => list).Select(w => w.ReporterId)).Distinct().ToArray();
			Dictionary<long, Database.ReporterScore> scores = await reporterRows.For(db, reporterIDs, cancellationToken);
			long[] lineIDs = evidence.Values.SelectMany(e => (e.Message == null ? e.Messages.Concat(e.MatchMessages) : e.Before.Append(e.Message).Concat(e.After))).Select(m => m.ID).Distinct().ToArray();
			Dictionary<long, string> translations = await chatLogs.TranslationsOf(db, lineIDs, cancellationToken);

			long[] ruleIDs = rows.Where(r => r.RuleMatch != null).Select(r => r.RuleMatch!.RuleID).Distinct().ToArray();
			Dictionary<long, string> ruleNames = await ruleRows.NamesOf(db, ruleIDs, cancellationToken);

			List<MatchResponse> matches = new();
			foreach (long matchID in rows.Where(r => r.MatchID > 0).Select(r => r.MatchID!.Value).Distinct().Take(MatchesShown))
			{
				MatchHistory_Entry? entry = await matchRows.LoadMatchHistoryEntryAsync(db, matchID, cancellationToken);
				if (entry != null)
				{
					Dictionary<long, (string Name, int Tag)> tags = await nameRows.GetBulk(db, MatchResponse.UserIdsOf(entry).ToHashSet());
					matches.Add(MatchResponse.Of(entry, tags.ToDictionary(pair => pair.Key, pair => pair.Value.Tag)));
				}
			}

			return new CaseResponse
			{
				Player = cards.StaffOf(userID, names),
				// the case on screen is no earlier case
				Standing = await StandingAsync(db, userID, history.Where(c => c.ID != shown?.ID).ToList(), names, cancellationToken),
				Case = shown == null ? null : CaseActions.SummaryOf(cards, shown, names),
				SanctionsSinceSignal = await SanctionsSinceAsync(db, userID, rows, shown, cancellationToken),
				Signals = rows.Select(r => CaseActions.SignalOf(cards, r, evidence, names, ruleNames, witnesses, scores, translations) with
				{
					Media = media.TryGetValue(new Database.CaseSignalKey(r.Kind, r.ID), out List<CaseMedia>? found) ? found.Select(m => CaseMediaActions.ViewOf(cards, m, names)).ToArray() : null
				}).ToArray(),
				Matches = matches
			};
		}

		private async Task<IReadOnlyList<CaseSanction>> SanctionsSinceAsync(AppDbContext db, long userID, List<Database.CaseSignalRow> rows, ModerationCase? shown, CancellationToken cancellationToken)
		{
			DateTime[] times = rows.Select(r => r.At).OfType<DateTime>().ToArray();
			if (times.Length == 0)
			{
				return [];
			}
			DateTime since = times.Min();
			DateTime until = shown?.ClosedAt ?? DateTime.MaxValue;
			long? own = shown?.SanctionID;
			// the same standing rule as the reporter score, so the banner and the score agree
			List<Sanction> standing = (await sanctionRows.SanctionsBetween(db, userID, since, until, own, cancellationToken))
				.Where(Database.ReporterScores.Standing).ToList();
			HashSet<long> lifted = await reporterRows.LiftedOnAppeal(db, standing.Select(s => s.ID).ToArray(), cancellationToken);
			return standing.Where(s => !lifted.Contains(s.ID))
				.Select(s => new CaseSanction { Id = s.ID, Type = s.Type, ExpiresAt = s.ExpiresAt, Reason = s.Reason, CreatedAt = s.CreatedAt }).ToArray();
		}

		private async Task<CaseStanding> StandingAsync(AppDbContext db, long userID, List<ModerationCase> history, Dictionary<long, (string Name, int Tag)> names, CancellationToken cancellationToken)
		{
			DateTime now = DateTime.UtcNow;
			(DateTime CreatedAt, DateTime? LastSignInAt)? user = await userRows.SignUpAndSignInOf(db, userID, cancellationToken);
			List<Sanction> sanctions = await sanctionRows.SanctionsOf(db, userID, cancellationToken);
			int openAppeals = await appealRows.OpenCountOf(db, userID, cancellationToken);
			return new CaseStanding
			{
				AccountCreatedAt = user?.CreatedAt ?? DateTime.UnixEpoch,
				LastSignInAt = user?.LastSignInAt,
				ActiveSanctions = sanctions.Where(s => s.Type != SanctionTypes.Kick && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
					.Select(s => new CaseSanction { Id = s.ID, Type = s.Type, ExpiresAt = s.ExpiresAt, Reason = s.Reason, CreatedAt = s.CreatedAt }).ToArray(),
				Sanctions = sanctions.Count,
				OpenAppeals = openAppeals,
				PriorCases = history.Select(c => CaseActions.SummaryOf(cards, c, names)).ToArray()
			};
		}

		// A reporter who is online learns the outcome now, the others read it from their report list
		public async Task TellReportersAsync(AppDbContext db, long caseID, CancellationToken cancellationToken = default)
		{
			foreach (Database.ReporterReport report in await reporterRows.DecidedBy(db, caseID, cancellationToken))
			{
				notices.ReportDecided(report);
			}
		}

		private static Failure? TooLong(string? note) =>
			note != null && note.Length > ModerationManager.MaximumReasonLength ? Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength }) : null;
	}
}
