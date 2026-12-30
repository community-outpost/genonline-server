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

using GenOnlineService;
using GenOnlineService.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public static class ModerationCaseStatuses
{
	public const string Open = "open";
	public const string Closed = "closed";
}

public static class ModerationCaseOutcomes
{
	public const string NoAction = "no_action";
	public const string Sanctioned = "sanctioned";
	// the player was sanctioned elsewhere, so the case decides nothing about the reporters
	public const string HandledElsewhere = "elsewhere";
}

public static class CaseSignalKinds
{
	public const string Report = "report";
	public const string RuleMatch = "rule_match";

	public static readonly IReadOnlyList<string> AntiCheat = AntiCheatReviewKinds.All;
	public static readonly IReadOnlyList<string> All = [Report, .. AntiCheatReviewKinds.All, RuleMatch];

	public static bool IsKnown(string? kind) => kind != null && All.Contains(kind);

	// reports are for any staff member, anti-cheat rows and rule matches need anticheat.review
	public static bool NeedsAntiCheatReview(string kind) => kind != Report;
}

// A case is open only while a staff member has claimed it; a later signal waits for the player's next case.
public class ModerationCase
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public string Status { get; set; } = ModerationCaseStatuses.Open;
	public DateTime OpenedAt { get; set; } = DateTime.UnixEpoch;

	public Int64? ClaimedByID { get; set; }
	public DateTime? ClaimedAt { get; set; }
	// the last time the holder claimed or read the case, null on rows claimed before claims expired
	public DateTime? LastActiveAt { get; set; }

	// A holder asked a senior (moderation.escalations) to decide; the case stays open without a holder until a senior claims it
	public DateTime? EscalatedAt { get; set; }
	public Int64? EscalatedByID { get; set; }
	public string? EscalationNote { get; set; }

	public DateTime? ClosedAt { get; set; }
	public Int64? ClosedByID { get; set; }
	public string? Outcome { get; set; }

	public string? Note { get; set; }

	public Int64? SanctionID { get; set; }
}

public class ModerationCaseConfiguration : IEntityTypeConfiguration<ModerationCase>
{
	public void Configure(EntityTypeBuilder<ModerationCase> builder)
	{
		builder.ToTable("moderation_cases");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.UserID, e.Status }).HasDatabaseName("ix_moderation_cases_user_status");
		builder.HasIndex(e => new { e.Status, e.ClosedAt }).HasDatabaseName("ix_moderation_cases_status_closed_at");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(16);
		builder.Property(e => e.OpenedAt).HasColumnName("opened_at");
		builder.Property(e => e.ClaimedByID).HasColumnName("claimed_by_id");
		builder.Property(e => e.ClaimedAt).HasColumnName("claimed_at");
		builder.Property(e => e.LastActiveAt).HasColumnName("last_active_at");
		builder.Property(e => e.EscalatedAt).HasColumnName("escalated_at");
		builder.Property(e => e.EscalatedByID).HasColumnName("escalated_by_id");
		builder.Property(e => e.EscalationNote).HasColumnName("escalation_note").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.ClosedAt).HasColumnName("closed_at");
		builder.Property(e => e.ClosedByID).HasColumnName("closed_by_id");
		builder.Property(e => e.Outcome).HasColumnName("outcome").HasMaxLength(16);
		builder.Property(e => e.Note).HasColumnName("note").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.SanctionID).HasColumnName("sanction_id");
	}
}

namespace Database
{
	public sealed class CaseSignalRow
	{
		public string Kind { get; init; } = "";
		public Int64 ID { get; init; }
		public Int64 UserID { get; init; }
		public Int64? MatchID { get; init; }
		public Int64? LobbyID { get; init; }

		// null for an anti-cheat row stored before the kinds kept their time
		public DateTime? At { get; init; }

		public string? ModuleName { get; init; }
		public string? ModulePath { get; init; }
		public Int64? ModuleSize { get; init; }
		public string? Reason { get; init; }
		public string? Request { get; init; }
		public string? Detail { get; init; }
		public string? State { get; init; }
		public string? EacKind { get; init; }
		public bool? SelfReported { get; init; }
		public string? EpicReferenceId { get; init; }
		public string? EpicAction { get; init; }
		public DateTime? EpicPlacedAt { get; init; }
		public DateTime? EpicExpiresAt { get; init; }

		public PlayerReport? Report { get; init; }

		public GenOnlineService.Rules.AutomatedRuleMatch? RuleMatch { get; init; }
	}

	public sealed class CaseQueueEntry
	{
		public Int64 UserID { get; init; }
		public Dictionary<string, int> Waiting { get; } = new(StringComparer.Ordinal);
		public DateTime? FirstAt { get; set; }
		public DateTime? LastAt { get; set; }

		public void Add(string kind, int count, DateTime? first, DateTime? last)
		{
			Waiting[kind] = count;
			if (first != null && (FirstAt == null || first < FirstAt))
			{
				FirstAt = first;
			}
			if (last != null && (LastAt == null || last > LastAt))
			{
				LastAt = last;
			}
		}
	}

	public readonly record struct CaseSignalKey(string Kind, Int64 ID);

	public enum CaseCloseResult { Closed, NothingWaiting }

	// Held: another staff member holds a live claim and the caller did not ask to take it over. Escalated: only a senior claims it
	public enum CaseClaimResult { Claimed, Held, Escalated }

	public enum CaseEscalateResult { Done, NotHolder, AlreadyEscalated, NotEscalated }

	// From is the staff member whose claim was taken over, null when the case was free or the caller's own
	public readonly record struct CaseClaim(CaseClaimResult Result, ModerationCase Case, long? From);

	public static class Cases
	{
		// A claim the holder has not touched for this long is free to take
		public static readonly TimeSpan ClaimIdle = TimeSpan.FromMinutes(30);

		public static bool IsLive(ModerationCase c, DateTime now) => c.ClaimedByID != null && (c.LastActiveAt ?? c.ClaimedAt ?? DateTime.MinValue) > now - ClaimIdle;

		// Another staff member holds a live claim, so the case is theirs to decide
		public static bool HeldByOther(ModerationCase c, long staffID, DateTime now) => c.ClaimedByID is long holder && holder != staffID && IsLive(c, now);

		// shortcut: the queries live on CaseRepository; these forward to one shared instance for the callers that do not take it by
		// constructor yet, delete a line when its last caller does
		private static readonly CaseRepository s_cases = new(new CaseMediaRepository());

		public static Task<Dictionary<long, ModerationCase>> ByIDs(AppDbContext db, IReadOnlyCollection<long?> caseIDs, CancellationToken cancellationToken = default) => s_cases.ByIDs(db, caseIDs, cancellationToken);
		public static Task<Dictionary<long, long>> FirstClosedOfSanctions(AppDbContext db, IReadOnlyCollection<long> sanctionIDs) => s_cases.FirstClosedOfSanctions(db, sanctionIDs);
		public static void Add(AppDbContext db, ModerationCase moderationCase) => s_cases.Add(db, moderationCase);
		public static Task<Dictionary<long, int>> ClosedCountsOf(AppDbContext db, IReadOnlyCollection<long> userIDs, CancellationToken cancellationToken = default) => s_cases.ClosedCountsOf(db, userIDs, cancellationToken);
		public static Task<Dictionary<long, CaseQueueEntry>> Queue(AppDbContext db, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default) => s_cases.Queue(db, kinds, cancellationToken);
		public static Task<int> WaitingPlayers(AppDbContext db, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default) => s_cases.WaitingPlayers(db, kinds, cancellationToken);
		public static Task<int> Escalated(AppDbContext db, CancellationToken cancellationToken = default) => s_cases.Escalated(db, cancellationToken);
		public static Task<List<CaseSignalRow>> Signals(AppDbContext db, long userID, long? caseID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken = default) => s_cases.Signals(db, userID, caseID, kinds, cancellationToken);
		public static Task<ModerationCase?> GetOpen(AppDbContext db, long userID, CancellationToken cancellationToken = default) => s_cases.GetOpen(db, userID, cancellationToken);
		public static Task<ModerationCase?> Get(AppDbContext db, long caseID, CancellationToken cancellationToken = default) => s_cases.Get(db, caseID, cancellationToken);
		public static Task<Dictionary<long, ModerationCase>> OpenOf(AppDbContext db, IReadOnlyCollection<long> userIDs, CancellationToken cancellationToken = default) => s_cases.OpenOf(db, userIDs, cancellationToken);
		public static Task<List<ModerationCase>> History(AppDbContext db, long userID, int limit, CancellationToken cancellationToken = default) => s_cases.History(db, userID, limit, cancellationToken);
		public static Task<CaseClaim> Claim(AppDbContext db, long userID, long staffID, DateTime now, bool takeOver = false, string? note = null, bool senior = false, CancellationToken cancellationToken = default) => s_cases.Claim(db, userID, staffID, now, takeOver, note, senior, cancellationToken);
		public static Task<ModerationCase?> ClaimNext(AppDbContext db, IReadOnlyList<long> candidates, IReadOnlyCollection<string> kinds, long staffID, DateTime now, bool senior = false, CancellationToken cancellationToken = default) => s_cases.ClaimNext(db, candidates, kinds, staffID, now, senior, cancellationToken);
		public static Task<int> Touch(AppDbContext db, long userID, long staffID, DateTime now, CancellationToken cancellationToken = default) => s_cases.Touch(db, userID, staffID, now, cancellationToken);
		public static Task<bool> Release(AppDbContext db, long userID, long staffID, CancellationToken cancellationToken = default) => s_cases.Release(db, userID, staffID, cancellationToken);
		public static Task<CaseEscalateResult> Escalate(AppDbContext db, long userID, long staffID, string note, DateTime now, CancellationToken cancellationToken = default) => s_cases.Escalate(db, userID, staffID, note, now, cancellationToken);
		public static Task<CaseEscalateResult> Return(AppDbContext db, long userID, long seniorID, string? note, DateTime now, CancellationToken cancellationToken = default) => s_cases.Return(db, userID, seniorID, note, now, cancellationToken);
		public static Task<(CaseCloseResult Result, ModerationCase? Case, int Decided)> Close(AppDbContext db, long userID, IReadOnlyCollection<CaseSignalKey> signals, long staffID, string resolvedByKind, string outcome, string? note, long? sanctionID, DateTime now, CancellationToken cancellationToken = default) => s_cases.Close(db, userID, signals, staffID, resolvedByKind, outcome, note, sanctionID, now, cancellationToken);
		public static Task LockPlayer(AppDbContext db, long userID, CancellationToken cancellationToken) => s_cases.LockPlayer(db, userID, cancellationToken);
	}
}
