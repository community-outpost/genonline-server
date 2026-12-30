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

using GenOnlineService.Rules;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// The cases of the players: what waits for review, who holds it and what was decided
	public sealed class CaseRepository(CaseMediaRepository media)
	{
		public Task<Dictionary<long, ModerationCase>> ByIDs(AppDbContext db, IReadOnlyCollection<long?> caseIDs, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().Where(c => caseIDs.Contains(c.ID)).ToDictionaryAsync(c => c.ID, cancellationToken);

		// The first closed case that decided each of the sanctions, by sanction id
		public async Task<Dictionary<long, long>> FirstClosedOfSanctions(AppDbContext db, IReadOnlyCollection<long> sanctionIDs) =>
			(await db.ModerationCases.AsNoTracking().Where(c => c.Status == ModerationCaseStatuses.Closed && c.SanctionID != null && sanctionIDs.Contains(c.SanctionID.Value))
				.Select(c => new { Sanction = c.SanctionID!.Value, c.ID }).ToListAsync()).GroupBy(c => c.Sanction).ToDictionary(g => g.Key, g => g.Min(c => c.ID));

		// Adds the case to the caller's unit of work, which the caller saves
		public void Add(AppDbContext db, ModerationCase moderationCase) => db.ModerationCases.Add(moderationCase);

		// Adds a rule match, which puts the player in the queue while it is pending; the caller saves
		public void AddRuleMatch(AppDbContext db, AutomatedRuleMatch match) => db.AutomatedRuleMatches.Add(match);

		public Task<List<string>> RuleMatchFactsOf(AppDbContext db, long userID, string trigger) =>
			db.AutomatedRuleMatches.Where(m => m.UserID == userID && m.Trigger == trigger).Select(m => m.Facts).ToListAsync();

		// the closed cases each player has had, keyed by player
		public Task<Dictionary<long, int>> ClosedCountsOf(AppDbContext db, IReadOnlyCollection<long> userIDs, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().Where(c => userIDs.Contains(c.UserID) && c.Status == ModerationCaseStatuses.Closed)
				.GroupBy(c => c.UserID).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

		public async Task<Dictionary<long, Database.CaseQueueEntry>> Queue(AppDbContext db, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default)
		{
			Dictionary<long, Database.CaseQueueEntry> entries = new();
			void Add(string kind, long userID, int count, DateTime? first, DateTime? last)
			{
				if (!entries.TryGetValue(userID, out Database.CaseQueueEntry? entry))
				{
					entry = new Database.CaseQueueEntry { UserID = userID };
					entries[userID] = entry;
				}
				entry.Add(kind, count, first, last);
			}

			if (kinds.Contains(CaseSignalKinds.Report))
			{
				foreach (var g in await db.PlayerReports.AsNoTracking().Where(r => r.Status == PlayerReportStatuses.Open)
					.GroupBy(r => r.ReportedUserID).Select(g => new { g.Key, Count = g.Count(), First = g.Min(r => r.CreatedAt), Last = g.Max(r => r.CreatedAt) })
					.ToListAsync(cancellationToken))
				{
					Add(CaseSignalKinds.Report, g.Key, g.Count, g.First, g.Last);
				}
			}
			foreach (string kind in CaseSignalKinds.AntiCheat.Where(kinds.Contains))
			{
				foreach (var g in await Database.AntiCheatReviews.Rows(db, kind).Where(r => r.ReviewedAt == null)
					.GroupBy(r => r.UserID).Select(g => new { g.Key, Count = g.Count(), First = g.Min(r => r.ReportedAt), Last = g.Max(r => r.ReportedAt) })
					.ToListAsync(cancellationToken))
				{
					Add(kind, g.Key, g.Count, g.First, g.Last);
				}
			}
			if (kinds.Contains(CaseSignalKinds.RuleMatch))
			{
				foreach (var g in await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.ReviewState == RuleReviewStates.Pending)
					.GroupBy(m => m.UserID).Select(g => new { g.Key, Count = g.Count(), First = g.Min(m => m.MatchedAt), Last = g.Max(m => m.MatchedAt) })
					.ToListAsync(cancellationToken))
				{
					Add(CaseSignalKinds.RuleMatch, g.Key, g.Count, g.First, g.Last);
				}
			}
			return entries;
		}

		// Waiting players as Queue counts them, without its per player work
		public async Task<int> WaitingPlayers(AppDbContext db, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default)
		{
			HashSet<long> players = [];
			if (kinds.Contains(CaseSignalKinds.Report))
			{
				players.UnionWith(await db.PlayerReports.AsNoTracking().Where(r => r.Status == PlayerReportStatuses.Open).Select(r => r.ReportedUserID).Distinct().ToListAsync(cancellationToken));
			}
			foreach (string kind in CaseSignalKinds.AntiCheat.Where(kinds.Contains))
			{
				players.UnionWith(await Database.AntiCheatReviews.Rows(db, kind).Where(r => r.ReviewedAt == null).Select(r => r.UserID).Distinct().ToListAsync(cancellationToken));
			}
			if (kinds.Contains(CaseSignalKinds.RuleMatch))
			{
				players.UnionWith(await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.ReviewState == RuleReviewStates.Pending).Select(m => m.UserID).Distinct().ToListAsync(cancellationToken));
			}
			return players.Count;
		}

		public Task<int> Escalated(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().CountAsync(c => c.Status == ModerationCaseStatuses.Open && c.EscalatedAt != null, cancellationToken);

		public async Task<List<Database.CaseSignalRow>> Signals(AppDbContext db, long userID, long? caseID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default)
		{
			List<Database.CaseSignalRow> signals = new();
			if (kinds.Contains(CaseSignalKinds.Report))
			{
				IQueryable<PlayerReport> reports = db.PlayerReports.AsNoTracking().Where(r => r.ReportedUserID == userID);
				reports = caseID is long id ? reports.Where(r => r.CaseID == id) : reports.Where(r => r.Status == PlayerReportStatuses.Open);
				signals.AddRange((await reports.ToListAsync(cancellationToken)).Select(r => new Database.CaseSignalRow
				{
					Kind = CaseSignalKinds.Report, ID = r.ID, UserID = r.ReportedUserID, MatchID = r.MatchID, LobbyID = r.LobbyID, At = r.CreatedAt, Report = r
				}));
			}
			foreach (string kind in CaseSignalKinds.AntiCheat.Where(kinds.Contains))
			{
				IQueryable<Database.AntiCheatReviewRow> rows = Database.AntiCheatReviews.Rows(db, kind).Where(r => r.UserID == userID);
				rows = caseID is long id ? rows.Where(r => r.CaseID == id) : rows.Where(r => r.ReviewedAt == null);
				signals.AddRange((await rows.ToListAsync(cancellationToken)).Select(r => new Database.CaseSignalRow
				{
					Kind = kind, ID = r.ReportID, UserID = r.UserID, MatchID = r.MatchID > 0 ? r.MatchID : null, LobbyID = r.LobbyID, At = r.ReportedAt,
					ModuleName = r.ModuleName, ModulePath = r.ModulePath, ModuleSize = r.ModuleSize, Reason = r.Reason, Request = r.Request, Detail = r.Detail, State = r.State,
					EacKind = r.EacKind, SelfReported = r.SelfReported, EpicReferenceId = r.EpicReferenceId, EpicAction = r.EpicAction, EpicPlacedAt = r.EpicPlacedAt, EpicExpiresAt = r.EpicExpiresAt
				}));
			}
			if (kinds.Contains(CaseSignalKinds.RuleMatch))
			{
				IQueryable<GenOnlineService.Rules.AutomatedRuleMatch> matches = db.AutomatedRuleMatches.AsNoTracking().Where(m => m.UserID == userID);
				matches = caseID is long id ? matches.Where(m => m.CaseID == id) : matches.Where(m => m.ReviewState == RuleReviewStates.Pending);
				signals.AddRange((await matches.ToListAsync(cancellationToken)).Select(m => new Database.CaseSignalRow
				{
					Kind = CaseSignalKinds.RuleMatch, ID = m.ID, UserID = m.UserID, At = m.MatchedAt, RuleMatch = m
				}));
			}
			// an anti-cheat row without its own time sorts by id within its kind
			return signals.OrderByDescending(s => s.At ?? DateTime.MinValue).ThenByDescending(s => s.ID).ToList();
		}

		public Task<ModerationCase?> GetOpen(AppDbContext db, long userID, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);

		public Task<ModerationCase?> Get(AppDbContext db, long caseID, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().FirstOrDefaultAsync(c => c.ID == caseID, cancellationToken);

		public async Task<Dictionary<long, ModerationCase>> OpenOf(AppDbContext db, IReadOnlyCollection<long> userIDs, CancellationToken cancellationToken = default)
		{
			List<ModerationCase> open = await db.ModerationCases.AsNoTracking().Where(c => userIDs.Contains(c.UserID) && c.Status == ModerationCaseStatuses.Open).ToListAsync(cancellationToken);
			return open.GroupBy(c => c.UserID).ToDictionary(g => g.Key, g => g.OrderBy(c => c.ID).First());
		}

		public Task<List<ModerationCase>> History(AppDbContext db, long userID, int limit, CancellationToken cancellationToken = default) =>
			db.ModerationCases.AsNoTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Closed)
				.OrderByDescending(c => c.ClosedAt).ThenByDescending(c => c.ID).Take(limit).ToListAsync(cancellationToken);

		// The row lock on the player keeps one open case per player. A live claim of another staff member is taken only
		// with takeOver, and every claim that replaces another holder is audited and tells that holder.
		public async Task<Database.CaseClaim> Claim(AppDbContext db, long userID, long staffID, DateTime now, bool takeOver = false, string? note = null, bool senior = false, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await LockPlayer(db, userID, cancellationToken);
			ModerationCase? open = await db.ModerationCases.AsTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);
			if (open != null && open.EscalatedAt != null && !senior)
			{
				await transaction.RollbackAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return new Database.CaseClaim(Database.CaseClaimResult.Escalated, open, null);
			}
			if (open != null && Database.Cases.HeldByOther(open, staffID, now) && !takeOver)
			{
				await transaction.RollbackAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return new Database.CaseClaim(Database.CaseClaimResult.Held, open, null);
			}
			if (open == null)
			{
				open = new ModerationCase { UserID = userID, Status = ModerationCaseStatuses.Open, OpenedAt = now };
				db.ModerationCases.Add(open);
			}
			long? from = Take(db, open, staffID, note, now);
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			db.ChangeTracker.Clear();
			return new Database.CaseClaim(Database.CaseClaimResult.Claimed, open, from);
		}

		// Tries the candidates in order and never takes over a live claim of another staff member; an expired one is taken over in the open.
		public async Task<ModerationCase?> ClaimNext(AppDbContext db, IReadOnlyList<long> candidates, IReadOnlyCollection<string> kinds, long staffID, DateTime now, bool senior = false, CancellationToken cancellationToken = default)
		{
			foreach (long userID in candidates)
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				await LockPlayer(db, userID, cancellationToken);
				ModerationCase? open = await db.ModerationCases.AsTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);
				// a player decided meanwhile has nothing left to claim
				bool skip = open != null
					? (open.EscalatedAt != null && !senior) || Database.Cases.HeldByOther(open, staffID, now)
					: (await Signals(db, userID, null, kinds, cancellationToken)).Count == 0;
				if (skip)
				{
					await transaction.RollbackAsync(cancellationToken);
					db.ChangeTracker.Clear();
					continue;
				}
				if (open == null)
				{
					open = new ModerationCase { UserID = userID, Status = ModerationCaseStatuses.Open, OpenedAt = now };
					db.ModerationCases.Add(open);
				}
				Take(db, open, staffID, null, now);
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return open;
			}
			return null;
		}

		// The holder's own claim only stays fresh, another holder is replaced with an audit row and a notice
		private static long? Take(AppDbContext db, ModerationCase open, long staffID, string? note, DateTime now)
		{
			long? from = open.ClaimedByID is long holder && holder != staffID ? holder : null;
			if (from != null)
			{
				bool expired = !Database.Cases.IsLive(open, now);
				db.AuditLog.Add(Database.Moderation.Entry(Database.ModerationActor.Api(staffID), ModerationActions.CaseTakeover, AuditTargetKinds.User, open.UserID, note,
					new { case_id = open.ID == 0 ? (long?)null : open.ID, from, expired }, now));
				db.StaffNotices.Add(new StaffNotice { UserID = from.Value, Kind = StaffNoticeKinds.ClaimTaken, PlayerID = open.UserID, CaseID = open.ID == 0 ? null : open.ID, ActorID = staffID, Note = note, CreatedAt = now });
			}
			if (open.ClaimedByID != staffID)
			{
				open.ClaimedByID = staffID;
				open.ClaimedAt = now;
			}
			open.LastActiveAt = now;
			return from;
		}

		// The holder reading the case keeps the claim live
		public Task<int> Touch(AppDbContext db, long userID, long staffID, DateTime now, CancellationToken cancellationToken = default) =>
			db.ModerationCases.Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open && c.ClaimedByID == staffID)
				.ExecuteUpdateAsync(set => set.SetProperty(c => c.LastActiveAt, now), cancellationToken);

		// Only the holder releases. False when another staff member holds the case, so a claim is never dropped unseen.
		// An escalated case keeps its row, because the escalation must outlive the claim of the senior who looked at it.
		public async Task<bool> Release(AppDbContext db, long userID, long staffID, CancellationToken cancellationToken = default)
		{
			IQueryable<ModerationCase> own = db.ModerationCases.Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open && c.ClaimedByID == staffID);
			int released = await own.Where(c => c.EscalatedAt == null).ExecuteDeleteAsync(cancellationToken)
				+ await own.ExecuteUpdateAsync(set => set.SetProperty(c => c.ClaimedByID, (long?)null).SetProperty(c => c.ClaimedAt, (DateTime?)null).SetProperty(c => c.LastActiveAt, (DateTime?)null), cancellationToken);
			return released > 0 || !await db.ModerationCases.AnyAsync(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open && c.ClaimedByID != null, cancellationToken);
		}

		// The holder hands the case to the seniors with a note; the claim ends so any senior may take it
		public async Task<Database.CaseEscalateResult> Escalate(AppDbContext db, long userID, long staffID, string note, DateTime now, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await LockPlayer(db, userID, cancellationToken);
			ModerationCase? open = await db.ModerationCases.AsTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);
			Database.CaseEscalateResult result = open == null || open.ClaimedByID != staffID ? Database.CaseEscalateResult.NotHolder
				: open.EscalatedAt != null ? Database.CaseEscalateResult.AlreadyEscalated : Database.CaseEscalateResult.Done;
			if (result == Database.CaseEscalateResult.Done)
			{
				open!.EscalatedAt = now;
				open.EscalatedByID = staffID;
				open.EscalationNote = note;
				open.ClaimedByID = null;
				open.ClaimedAt = null;
				open.LastActiveAt = null;
				db.AuditLog.Add(Database.Moderation.Entry(Database.ModerationActor.Api(staffID), ModerationActions.CaseEscalate, AuditTargetKinds.User, userID, note, new { case_id = open.ID }, now));
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
			}
			else
			{
				await transaction.RollbackAsync(cancellationToken);
			}
			db.ChangeTracker.Clear();
			return result;
		}

		// A senior hands an escalated case back: the one who escalated it holds it again and gets a notice
		public async Task<Database.CaseEscalateResult> Return(AppDbContext db, long userID, long seniorID, string? note, DateTime now, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await LockPlayer(db, userID, cancellationToken);
			ModerationCase? open = await db.ModerationCases.AsTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);
			if (open?.EscalatedAt == null)
			{
				await transaction.RollbackAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return Database.CaseEscalateResult.NotEscalated;
			}
			long? escalator = open.EscalatedByID;
			open.EscalatedAt = null;
			open.EscalatedByID = null;
			open.EscalationNote = null;
			open.ClaimedByID = escalator;
			open.ClaimedAt = escalator == null ? null : now;
			open.LastActiveAt = open.ClaimedAt;
			db.AuditLog.Add(Database.Moderation.Entry(Database.ModerationActor.Api(seniorID), ModerationActions.CaseReturn, AuditTargetKinds.User, userID, note, new { case_id = open.ID, to = escalator }, now));
			if (escalator is long to && to != seniorID)
			{
				db.StaffNotices.Add(new StaffNotice { UserID = to, Kind = StaffNoticeKinds.CaseReturned, PlayerID = userID, CaseID = open.ID, ActorID = seniorID, Note = note, CreatedAt = now });
			}
			await db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			db.ChangeTracker.Clear();
			return Database.CaseEscalateResult.Done;
		}

		// signals decided meanwhile are skipped; nothing is stored when none waits
		public async Task<(Database.CaseCloseResult Result, ModerationCase? Case, int Decided)> Close(AppDbContext db, long userID, IReadOnlyCollection<Database.CaseSignalKey> signals, long staffID,
			string resolvedByKind, string outcome, string? note, long? sanctionID, DateTime now, CancellationToken cancellationToken = default)
		{
			await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
			await LockPlayer(db, userID, cancellationToken);

			ModerationCase? decision = await db.ModerationCases.AsTracking().Where(c => c.UserID == userID && c.Status == ModerationCaseStatuses.Open).OrderBy(c => c.ID).FirstOrDefaultAsync(cancellationToken);
			if (decision == null)
			{
				decision = new ModerationCase { UserID = userID, OpenedAt = now };
				db.ModerationCases.Add(decision);
			}
			decision.Status = ModerationCaseStatuses.Closed;
			decision.ClosedAt = now;
			decision.ClosedByID = staffID;
			decision.Outcome = outcome;
			decision.Note = note;
			decision.SanctionID = sanctionID;
			await db.SaveChangesAsync(cancellationToken);
			long caseID = decision.ID;

			bool sanctioned = outcome != ModerationCaseOutcomes.NoAction;
			int decided = 0;
			foreach (IGrouping<string, Database.CaseSignalKey> kind in signals.GroupBy(s => s.Kind))
			{
				long[] ids = kind.Select(s => s.ID).Distinct().ToArray();
				decided += kind.Key switch
				{
					CaseSignalKinds.Report => await db.PlayerReports
						.Where(r => ids.Contains(r.ID) && r.ReportedUserID == userID && r.Status == PlayerReportStatuses.Open)
						.ExecuteUpdateAsync(s => s
							.SetProperty(r => r.Status, sanctioned ? PlayerReportStatuses.Actioned : PlayerReportStatuses.Dismissed)
							.SetProperty(r => r.ResolvedAt, now)
							.SetProperty(r => r.ResolvedByKind, resolvedByKind)
							.SetProperty(r => r.ResolvedByID, staffID)
							.SetProperty(r => r.ResolutionNote, note)
							.SetProperty(r => r.CaseID, caseID), cancellationToken),
					CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches
						.Where(m => ids.Contains(m.ID) && m.UserID == userID && m.ReviewState == RuleReviewStates.Pending)
						.ExecuteUpdateAsync(s => s
							.SetProperty(m => m.ReviewState, sanctioned ? RuleReviewStates.Reviewed : RuleReviewStates.Dismissed)
							.SetProperty(m => m.ReviewedBy, staffID)
							.SetProperty(m => m.ReviewedAt, now)
							.SetProperty(m => m.CaseID, caseID), cancellationToken),
					_ => await Database.AntiCheatReviews.Decide(db, kind.Key, ids, userID, staffID, caseID, now, cancellationToken)
				};
				// the media stay listed on the player with this case after the signal rows are gone; only those of the signals this
				// case decided, not of one decided elsewhere meanwhile
				long[] decidedIDs = kind.Key switch
				{
					CaseSignalKinds.Report => await db.PlayerReports.Where(r => ids.Contains(r.ID) && r.CaseID == caseID).Select(r => r.ID).ToArrayAsync(cancellationToken),
					CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches.Where(m => ids.Contains(m.ID) && m.CaseID == caseID).Select(m => m.ID).ToArrayAsync(cancellationToken),
					_ => await Database.AntiCheatReviews.Rows(db, kind.Key).Where(r => ids.Contains(r.ReportID) && r.CaseID == caseID).Select(r => r.ReportID).ToArrayAsync(cancellationToken)
				};
				if (decidedIDs.Length > 0)
				{
					await media.LinkToCase(db, userID, kind.Key, decidedIDs, caseID, cancellationToken);
				}
			}

			// a sanction keeps its case even when every signal was decided meanwhile
			if (decided == 0 && sanctionID == null)
			{
				await transaction.RollbackAsync(cancellationToken);
				db.ChangeTracker.Clear();
				return (Database.CaseCloseResult.NothingWaiting, null, 0);
			}

			await transaction.CommitAsync(cancellationToken);
			db.ChangeTracker.Clear();
			return (Database.CaseCloseResult.Closed, decision, decided);
		}

		// The same lock the sanctions take (SanctionActions), so two decisions about one player run one after the other. Adding or
		// linking a case media takes it too while it reads the case of its signal, so a close never misses a media on its way in.
		public Task LockPlayer(AppDbContext db, long userID, CancellationToken cancellationToken) =>
			db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM users WHERE id = {userID} FOR UPDATE", cancellationToken);
	}
}
