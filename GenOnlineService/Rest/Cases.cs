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
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using GenOnlineService.Rules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record CaseQueueRow
	{
		public Member Player { get; init; } = new Member();
		public DateTime AccountCreatedAt { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }

		public int PriorCases { get; init; }

		public IReadOnlyDictionary<string, int> Waiting { get; init; } = new Dictionary<string, int>();
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? FirstAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? LastAt { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? ClaimedBy { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ClaimedAt { get; init; }
		// the holder left the case alone past the idle time, so anyone may take it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool ClaimExpired { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public CaseEscalation? Escalation { get; init; }

		// the order of the queue: anti-cheat signals before rule matches before reports, more of them first
		public int Priority { get; init; }
	}

	public sealed record CaseEscalation
	{
		public DateTime At { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? By { get; init; }
		public string Note { get; init; } = "";

		public static CaseEscalation? Of(ModerationCase? c, IReadOnlyDictionary<long, (string Name, int Tag)> names) => c?.EscalatedAt is DateTime at
			? new CaseEscalation { At = at, By = c.EscalatedByID is long by ? RealtimeMembers.StaffOf(by, names) : null, Note = c.EscalationNote ?? "" }
			: null;
	}

	public sealed record EscalateCaseRequest
	{
		public string? Note { get; init; }
	}

	public sealed record CasesResponse
	{
		public IReadOnlyList<CaseQueueRow> Cases { get; init; } = [];
	}

	public sealed record CaseSummary
	{
		public long Id { get; init; }
		public string Status { get; init; } = "";
		public DateTime OpenedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? ClaimedBy { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ClaimedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? LastActiveAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool ClaimExpired { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public CaseEscalation? Escalation { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ClosedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? ClosedBy { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Outcome { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Note { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SanctionId { get; init; }
	}

	public sealed record ClaimedCaseResponse
	{
		public Member Player { get; init; } = new Member();
		public CaseSummary Case { get; init; } = new CaseSummary();
	}

	public sealed record CaseMessage
	{
		public long Id { get; init; }
		public Member Author { get; init; } = new Member();
		public string Content { get; init; } = "";
		public DateTime At { get; init; }
		public bool Deleted { get; init; }
		public string Part { get; init; } = "";

		// The kept English translation, when staff translated the line before
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Translation { get; init; }

		// Match lines only: everyone, allies or self
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Scope { get; init; }
	}

	public sealed record CaseSignal
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? At { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? MatchId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? LobbyId { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? Reporter { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public ReporterScoreView? ReporterScore { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Category { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? MessageId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<CaseMessage>? Conversation { get; init; }
		// the messages after the reported one are filled in just before chat retention removes the message
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? AfterPending { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? ModuleName { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? ModulePath { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? ModuleSize { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Request { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Detail { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? State { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? EacKind { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? SelfReported { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<CaseEacWitness>? Witnesses { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? EpicReferenceId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? EpicAction { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? EpicPlacedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? EpicExpiresAt { get; init; }

		// videos and screenshots staff added to the signal, the earliest moment in the game first
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<CaseMediaView>? Media { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? RuleId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? RuleName { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public int? RuleVersion { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Trigger { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? RuleOutcome { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Actions { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public JsonElement? Facts { get; init; }
	}

	public sealed record CaseEacWitness
	{
		public Member Reporter { get; init; } = new Member();
		public ReporterScoreView ReporterScore { get; init; } = new ReporterScoreView();
		public DateTime At { get; init; }
		public int Action { get; init; }
		public int ReasonCode { get; init; }
		public int ViolationType { get; init; }
		public string Details { get; init; } = "";
	}

	public sealed record CaseSanction
	{
		public long Id { get; init; }
		public string Type { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ExpiresAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
	}

	public sealed record CaseStanding
	{
		public DateTime AccountCreatedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? LastSignInAt { get; init; }
		public IReadOnlyList<CaseSanction> ActiveSanctions { get; init; } = [];
		public int Sanctions { get; init; }
		public int OpenAppeals { get; init; }
		public IReadOnlyList<CaseSummary> PriorCases { get; init; } = [];
	}

	public sealed record CaseResponse
	{
		public Member Player { get; init; } = new Member();
		public CaseStanding Standing { get; init; } = new CaseStanding();

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public CaseSummary? Case { get; init; }
		public IReadOnlyList<CaseSignal> Signals { get; init; } = [];
		// sanctions the player got after the first signal of the case, apart from the one the case gave, so staff see action taken elsewhere
		public IReadOnlyList<CaseSanction> SanctionsSinceSignal { get; init; } = [];

		public IReadOnlyList<MatchResponse> Matches { get; init; } = [];
	}

	// take_over with a note replaces a live claim of another staff member, an expired claim needs neither
	public sealed record ClaimCaseRequest
	{
		public bool TakeOver { get; init; }
		public string? Note { get; init; }
	}

	public sealed record CaseSignalRef
	{
		public string? Kind { get; init; }
		public long Id { get; init; }
	}

	public sealed record CloseCaseRequest
	{
		public IReadOnlyList<CaseSignalRef>? Signals { get; init; }

		public string? Outcome { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public CreateSanctionRequest? Sanction { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Note { get; init; }
	}

	public sealed record CloseCaseResponse
	{
		public long CaseId { get; init; }
		public int Decided { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SanctionId { get; init; }
	}

	public static class CaseActions
	{
		// shortcut: the queue is built and paged in memory, fine for hundreds of players with waiting signals; page in the database past that
		private const int MatchesShown = 10;
		public const int PriorCasesShown = 20;

		private static readonly Dictionary<string, int> s_weights = new(StringComparer.Ordinal)
		{
			[AntiCheatReviewKinds.Modules] = 50,
			[AntiCheatReviewKinds.Probes] = 40,
			[AntiCheatReviewKinds.Devices] = 30,
			[AntiCheatReviewKinds.IllegalRequests] = 30,
			[AntiCheatReviewKinds.Eac] = 40,
			[AntiCheatReviewKinds.Epic] = 50,
			[CaseSignalKinds.RuleMatch] = 20,
			[CaseSignalKinds.Report] = 10
		};

		// repeats count, up to five of a kind
		internal static int PriorityOf(IReadOnlyDictionary<string, int> waiting) =>
			waiting.Sum(pair => s_weights.GetValueOrDefault(pair.Key, 1) * Math.Min(pair.Value, 5));

		// Within one priority the player who has waited longest comes first
		// A senior sees escalated cases first, because a person already asked for them
		internal static IEnumerable<Database.CaseQueueEntry> Ordered(IEnumerable<Database.CaseQueueEntry> rows, IReadOnlySet<long>? first = null) =>
			rows.OrderByDescending(e => first?.Contains(e.UserID) == true).ThenByDescending(e => PriorityOf(e.Waiting)).ThenBy(e => e.FirstAt ?? DateTime.MaxValue).ThenBy(e => e.UserID);

		private static HashSet<long> EscalatedOf(Dictionary<long, ModerationCase> claims) => claims.Values.Where(c => c.EscalatedAt != null).Select(c => c.UserID).ToHashSet();

		public static async Task<(int Total, CasesResponse Response)> QueueAsync(AppDbContext db, IReadOnlyCollection<string> kinds, long me, string claimed, int skip, int take, CancellationToken cancellationToken, string escalated = "all", bool senior = false)
		{
			Dictionary<long, Database.CaseQueueEntry> entries = await Database.Cases.Queue(db, kinds, cancellationToken);
			long[] ids = entries.Keys.ToArray();
			Dictionary<long, ModerationCase> claims = await Database.Cases.OpenOf(db, ids, cancellationToken);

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
			HashSet<long> escalatedIDs = EscalatedOf(claims);
			if (escalated == "only")
			{
				rows = rows.Where(e => escalatedIDs.Contains(e.UserID));
			}
			else if (escalated == "exclude")
			{
				rows = rows.Where(e => !escalatedIDs.Contains(e.UserID));
			}
			List<Database.CaseQueueEntry> ordered = Ordered(rows, senior ? escalatedIDs : null).ToList();
			List<Database.CaseQueueEntry> page = ordered.Skip(skip).Take(take).ToList();
			long[] pageIDs = page.Select(e => e.UserID).ToArray();

			Dictionary<long, DateTime> created = await db.Users.AsNoTracking().Where(u => pageIDs.Contains(u.ID)).ToDictionaryAsync(u => u.ID, u => u.CreatedAt, cancellationToken);
			HashSet<long> banned = (await Database.Moderation.ActiveSanctions(db, SanctionTypes.Ban, now).Where(s => pageIDs.Contains(s.UserID)).Select(s => s.UserID).ToListAsync(cancellationToken)).ToHashSet();
			HashSet<long> muted = (await Database.Moderation.ActiveSanctions(db, SanctionTypes.Mute, now).Where(s => pageIDs.Contains(s.UserID)).Select(s => s.UserID).ToListAsync(cancellationToken)).ToHashSet();
			Dictionary<long, int> prior = await db.ModerationCases.AsNoTracking().Where(c => pageIDs.Contains(c.UserID) && c.Status == ModerationCaseStatuses.Closed)
				.GroupBy(c => c.UserID).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, pageIDs
				.Concat(page.SelectMany(e => claims.TryGetValue(e.UserID, out ModerationCase? c) ? new[] { c.ClaimedByID ?? 0, c.EscalatedByID ?? 0 } : [])).Where(id => id > 0).ToHashSet());

			return (ordered.Count, new CasesResponse
			{
				Cases = page.Select(e =>
				{
					ModerationCase? claim = claims.GetValueOrDefault(e.UserID);
					return new CaseQueueRow
					{
						Player = RealtimeMembers.StaffOf(e.UserID, names),
						AccountCreatedAt = created.GetValueOrDefault(e.UserID),
						Banned = banned.Contains(e.UserID),
						Muted = muted.Contains(e.UserID),
						PriorCases = prior.GetValueOrDefault(e.UserID),
						Waiting = e.Waiting,
						FirstAt = e.FirstAt,
						LastAt = e.LastAt,
						ClaimedBy = claim?.ClaimedByID is long by ? RealtimeMembers.StaffOf(by, names) : null,
						ClaimedAt = claim?.ClaimedAt,
						ClaimExpired = claim?.ClaimedByID != null && !Database.Cases.IsLive(claim, now),
						Escalation = CaseEscalation.Of(claim, names),
						Priority = PriorityOf(e.Waiting)
					};
				}).ToArray()
			});
		}

		// Only the first candidates are tried, so a call answers empty when all of them were claimed between the queue read and the claim
		private const int ClaimNextCandidates = 50;

		// claimed=mine answers the caller's own first claimed case and claims nothing
		public static async Task<ModerationCase?> ClaimNextAsync(AppDbContext db, IReadOnlyCollection<string> kinds, long me, bool mine, CancellationToken cancellationToken, bool senior = false)
		{
			Dictionary<long, Database.CaseQueueEntry> entries = await Database.Cases.Queue(db, kinds, cancellationToken);
			Dictionary<long, ModerationCase> claims = await Database.Cases.OpenOf(db, entries.Keys.ToArray(), cancellationToken);
			if (mine)
			{
				return Ordered(entries.Values.Where(e => claims.TryGetValue(e.UserID, out ModerationCase? c) && c.ClaimedByID == me)).Select(e => claims[e.UserID]).FirstOrDefault();
			}
			DateTime now = DateTime.UtcNow;
			HashSet<long> escalated = EscalatedOf(claims);
			long[] candidates = Ordered(entries.Values.Where(e => (!claims.TryGetValue(e.UserID, out ModerationCase? c) || !Database.Cases.IsLive(c, now)) && (senior || !escalated.Contains(e.UserID))), senior ? escalated : null)
				.Take(ClaimNextCandidates).Select(e => e.UserID).ToArray();
			return await Database.Cases.ClaimNext(db, candidates, kinds, me, now, senior, cancellationToken);
		}

		internal static Failure? ReadKinds(IReadOnlyList<string> allowed, string? kind, out List<string> kinds)
		{
			kinds = allowed.ToList();
			if (kind == null)
			{
				return null;
			}
			string[] asked = kind.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (asked.Length == 0 || asked.Any(k => !CaseSignalKinds.IsKnown(k)))
			{
				return Result.Invalid("kind");
			}
			kinds = kinds.Where(asked.Contains).ToList();
			return null;
		}

		internal static Failure? ReadClaimNext(IReadOnlyList<string> allowed, string? kind, string? claimed, out List<string> kinds)
		{
			Failure? invalid = ReadKinds(allowed, kind, out kinds);
			if (invalid != null)
			{
				return invalid;
			}
			return claimed is null or "unclaimed" or "mine" ? null : Result.Invalid("claimed");
		}

		public static async Task<CaseResponse> DetailAsync(AppDbContext db, long userID, ModerationCase? decided, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			List<Database.CaseSignalRow> rows = await Database.Cases.Signals(db, userID, decided?.ID, kinds, cancellationToken);
			ModerationCase? shown = decided ?? await Database.Cases.GetOpen(db, userID, cancellationToken);
			List<ModerationCase> history = await Database.Cases.History(db, userID, PriorCasesShown, cancellationToken);

			Dictionary<long, Database.Chat.ReportEvidence> evidence = rows.Where(r => r.Report != null).ToDictionary(r => r.ID, r => Database.Chat.ReadEvidence(r.Report!));
			HashSet<long> people = [userID];
			people.UnionWith(rows.Where(r => r.Report != null).Select(r => r.Report!.ReporterID));
			people.UnionWith(evidence.Values.SelectMany(e => e.SenderIDs));
			long[] eacIDs = rows.Where(r => r.Kind == AntiCheatReviewKinds.Eac).Select(r => r.ID).ToArray();
			Dictionary<long, List<AnticheatEacWitness>> witnesses = eacIDs.Length == 0 ? [] : (await db.AnticheatEacWitnesses.AsNoTracking()
				.Where(w => eacIDs.Contains(w.FindingId)).OrderBy(w => w.WitnessId).ToListAsync(cancellationToken))
				.GroupBy(w => w.FindingId).ToDictionary(g => g.Key, g => g.ToList());
			people.UnionWith(witnesses.Values.SelectMany(list => list).Select(w => w.ReporterId));
			people.UnionWith(history.Append(shown).Where(c => c != null).SelectMany(c => new[] { c!.ClaimedByID ?? 0, c.ClosedByID ?? 0, c.EscalatedByID ?? 0 }).Where(id => id > 0));
			Dictionary<Database.CaseSignalKey, List<CaseMedia>> media = await Database.CaseMediaStore.Of(db, rows.Select(r => new Database.CaseSignalKey(r.Kind, r.ID)).ToArray(), cancellationToken);
			people.UnionWith(media.Values.SelectMany(list => list).Where(m => m.AddedByKind == AuditActorKinds.User && m.AddedByID > 0).Select(m => m.AddedByID!.Value));
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, people);
			long[] reporterIDs = rows.Where(r => r.Report != null).Select(r => r.Report!.ReporterID).Concat(witnesses.Values.SelectMany(list => list).Select(w => w.ReporterId)).Distinct().ToArray();
			Dictionary<long, Database.ReporterScore> scores = await Database.ReporterScores.For(db, reporterIDs, cancellationToken);
			long[] lineIDs = evidence.Values.SelectMany(e => (e.Message == null ? e.Messages.Concat(e.MatchMessages) : e.Before.Append(e.Message).Concat(e.After))).Select(m => m.ID).Distinct().ToArray();
			Dictionary<long, string> translations = lineIDs.Length == 0 ? [] : (await db.ChatMessages.AsNoTracking().Where(m => lineIDs.Contains(m.ID) && m.Translation != null)
				.Select(m => new { m.ID, Text = m.Translation! }).ToListAsync(cancellationToken)).ToDictionary(m => m.ID, m => m.Text);

			long[] ruleIDs = rows.Where(r => r.RuleMatch != null).Select(r => r.RuleMatch!.RuleID).Distinct().ToArray();
			Dictionary<long, string> ruleNames = ruleIDs.Length == 0 ? [] : await db.AutomatedRules.AsNoTracking().Where(r => ruleIDs.Contains(r.ID)).ToDictionaryAsync(r => r.ID, r => r.Name, cancellationToken);

			List<MatchResponse> matches = new();
			foreach (long matchID in rows.Where(r => r.MatchID > 0).Select(r => r.MatchID!.Value).Distinct().Take(MatchesShown))
			{
				MatchHistory_Entry? entry = await Database.MatchHistory.LoadMatchHistoryEntryAsync(db, matchID, cancellationToken);
				if (entry != null)
				{
					Dictionary<long, (string Name, int Tag)> tags = await Database.DisplayNames.GetBulk(db, MatchResponse.UserIdsOf(entry).ToHashSet());
					matches.Add(MatchResponse.Of(entry, tags.ToDictionary(pair => pair.Key, pair => pair.Value.Tag)));
				}
			}

			return new CaseResponse
			{
				Player = RealtimeMembers.StaffOf(userID, names),
				// the case on screen is no earlier case
				Standing = await StandingAsync(db, userID, history.Where(c => c.ID != shown?.ID).ToList(), names, cancellationToken),
				Case = shown == null ? null : SummaryOf(shown, names),
				SanctionsSinceSignal = await SanctionsSinceAsync(db, userID, rows, shown, cancellationToken),
				Signals = rows.Select(r => SignalOf(r, evidence, names, ruleNames, witnesses, scores, translations) with
				{
					Media = media.TryGetValue(new Database.CaseSignalKey(r.Kind, r.ID), out List<CaseMedia>? found) ? found.Select(m => CaseMediaActions.ViewOf(m, names)).ToArray() : null
				}).ToArray(),
				Matches = matches
			};
		}

		private static async Task<IReadOnlyList<CaseSanction>> SanctionsSinceAsync(AppDbContext db, long userID, List<Database.CaseSignalRow> rows, ModerationCase? shown, CancellationToken cancellationToken)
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
			List<Sanction> standing = (await db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.CreatedAt >= since && s.CreatedAt <= until && s.ID != own).OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken))
				.Where(Database.ReporterScores.Standing).ToList();
			HashSet<long> lifted = await Database.ReporterScores.LiftedOnAppeal(db, standing.Select(s => s.ID).ToArray(), cancellationToken);
			return standing.Where(s => !lifted.Contains(s.ID))
				.Select(s => new CaseSanction { Id = s.ID, Type = s.Type, ExpiresAt = s.ExpiresAt, Reason = s.Reason, CreatedAt = s.CreatedAt }).ToArray();
		}

		private static async Task<CaseStanding> StandingAsync(AppDbContext db, long userID, List<ModerationCase> history, Dictionary<long, (string Name, int Tag)> names, CancellationToken cancellationToken)
		{
			DateTime now = DateTime.UtcNow;
			var user = await db.Users.AsNoTracking().Where(u => u.ID == userID).Select(u => new { u.CreatedAt, u.LastSignInAt }).FirstOrDefaultAsync(cancellationToken);
			List<Sanction> sanctions = await db.Sanctions.AsNoTracking().Where(s => s.UserID == userID).ToListAsync(cancellationToken);
			int openAppeals = await db.Appeals.AsNoTracking().CountAsync(a => a.UserID == userID && a.Status == AppealStatuses.Open, cancellationToken);
			return new CaseStanding
			{
				AccountCreatedAt = user?.CreatedAt ?? DateTime.UnixEpoch,
				LastSignInAt = user?.LastSignInAt,
				ActiveSanctions = sanctions.Where(s => s.Type != SanctionTypes.Kick && s.LiftedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
					.Select(s => new CaseSanction { Id = s.ID, Type = s.Type, ExpiresAt = s.ExpiresAt, Reason = s.Reason, CreatedAt = s.CreatedAt }).ToArray(),
				Sanctions = sanctions.Count,
				OpenAppeals = openAppeals,
				PriorCases = history.Select(c => SummaryOf(c, names)).ToArray()
			};
		}

		internal static CaseSummary SummaryOf(ModerationCase c, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new CaseSummary
		{
			Id = c.ID,
			Status = c.Status,
			OpenedAt = c.OpenedAt,
			ClaimedBy = c.ClaimedByID is long claimer ? RealtimeMembers.StaffOf(claimer, names) : null,
			ClaimedAt = c.ClaimedAt,
			LastActiveAt = c.Status == ModerationCaseStatuses.Open ? c.LastActiveAt ?? c.ClaimedAt : null,
			ClaimExpired = c.Status == ModerationCaseStatuses.Open && c.ClaimedByID != null && !Database.Cases.IsLive(c, DateTime.UtcNow),
			Escalation = CaseEscalation.Of(c, names),
			ClosedAt = c.ClosedAt,
			ClosedBy = c.ClosedByID is long closer ? RealtimeMembers.StaffOf(closer, names) : null,
			Outcome = c.Outcome,
			Note = c.Note,
			SanctionId = c.SanctionID
		};

		private static CaseSignal SignalOf(Database.CaseSignalRow row, Dictionary<long, Database.Chat.ReportEvidence> evidence, IReadOnlyDictionary<long, (string Name, int Tag)> names, IReadOnlyDictionary<long, string> ruleNames,
			IReadOnlyDictionary<long, List<AnticheatEacWitness>> witnesses, IReadOnlyDictionary<long, Database.ReporterScore> scores, IReadOnlyDictionary<long, string> translations)
		{
			CaseSignal signal = new CaseSignal { Kind = row.Kind, Id = row.ID, At = row.At, MatchId = row.MatchID, LobbyId = row.LobbyID };
			if (row.Report is PlayerReport report)
			{
				Database.Chat.ReportEvidence found = evidence[row.ID];
				CaseMessage Line(Database.Chat.ReportEvidenceMessage m, string part) => new CaseMessage
				{
					Id = m.ID, Author = RealtimeMembers.StaffOf(m.SenderID, names), Content = m.Content, At = m.CreatedAt, Deleted = m.DeletedAt != null, Part = part, Scope = m.Scope, Translation = translations.GetValueOrDefault(m.ID)
				};
				List<CaseMessage> conversation = found.Message == null
					? [.. found.Messages.Select(m => Line(m, "recent")), .. found.MatchMessages.Select(m => Line(m, "match"))]
					: [.. found.Before.Select(m => Line(m, "before")), Line(found.Message, "message"), .. found.After.Select(m => Line(m, "after"))];
				return signal with
				{
					Reporter = RealtimeMembers.StaffOf(report.ReporterID, names),
					ReporterScore = ReporterScoreView.Of(scores.GetValueOrDefault(report.ReporterID)),
					Category = report.Category,
					Reason = report.Reason,
					MessageId = report.MessageID?.ToString(CultureInfo.InvariantCulture),
					Conversation = conversation,
					AfterPending = found.Message != null ? found.AfterPending : null
				};
			}
			if (row.RuleMatch is AutomatedRuleMatch match)
			{
				JsonElement? facts = null;
				try
				{
					facts = JsonDocument.Parse(match.Facts).RootElement.Clone();
				}
				catch (JsonException)
				{
				}
				return signal with
				{
					RuleId = match.RuleID,
					RuleName = ruleNames.GetValueOrDefault(match.RuleID),
					RuleVersion = match.RuleVersion,
					Trigger = match.Trigger,
					RuleOutcome = match.Outcome,
					Actions = match.Actions,
					Facts = facts
				};
			}
			return signal with
			{
				Reason = row.Reason,
				ModuleName = row.ModuleName,
				ModulePath = row.ModulePath,
				ModuleSize = row.ModuleSize,
				Request = row.Request,
				Detail = row.Detail,
				State = row.State,
				EacKind = row.EacKind,
				SelfReported = row.SelfReported,
				Witnesses = row.Kind == AntiCheatReviewKinds.Eac ? witnesses.GetValueOrDefault(row.ID, []).Select(w => new CaseEacWitness
				{
					Reporter = RealtimeMembers.StaffOf(w.ReporterId, names), ReporterScore = ReporterScoreView.Of(scores.GetValueOrDefault(w.ReporterId)), At = w.CreatedAt, Action = w.Action, ReasonCode = w.ReasonCode, ViolationType = w.ViolationType, Details = w.Details
				}).ToArray() : null,
				EpicReferenceId = row.EpicReferenceId,
				EpicAction = row.EpicAction,
				EpicPlacedAt = row.EpicPlacedAt,
				EpicExpiresAt = row.EpicExpiresAt
			};
		}

		// A reporter who is online learns the outcome now, the others read it from their report list
		internal static async Task TellReportersAsync(AppDbContext db, long caseID, CancellationToken cancellationToken = default)
		{
			foreach (Database.ReporterReport report in await Database.ReportOutcomeQueries.DecidedBy(db, caseID, cancellationToken))
			{
				RealtimeOut.Fire(RealtimeOut.User(report.ReporterID).ReportOutcome(ReportOutcomeEvent.Of(report)));
			}
		}

		internal static Failure? Validate(CloseCaseRequest? request, IReadOnlyCollection<string> allowed)
		{
			if (request?.Signals == null || request.Signals.Count == 0 || request.Signals.Count > 500)
			{
				return Result.Invalid("signals");
			}
			foreach (CaseSignalRef signal in request.Signals)
			{
				if (!CaseSignalKinds.IsKnown(signal.Kind) || signal.Id <= 0)
				{
					return Result.Invalid("signals");
				}
				if (!allowed.Contains(signal.Kind!))
				{
					return Result.Forbidden(Permissions.AnticheatReview);
				}
			}
			if (request.Outcome != ModerationCaseOutcomes.NoAction && request.Outcome != ModerationCaseOutcomes.Sanctioned && request.Outcome != ModerationCaseOutcomes.HandledElsewhere)
			{
				return Result.Invalid("outcome");
			}
			if ((request.Outcome == ModerationCaseOutcomes.Sanctioned) != (request.Sanction != null))
			{
				return Result.Invalid("sanction");
			}
			if (request.Note != null && request.Note.Length > ModerationManager.MaximumReasonLength)
			{
				return Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength });
			}
			return null;
		}
	}

	// Reports need a staff permission (moderation.kick, mute or ban), the other kinds anticheat.review
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class CasesController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public CasesController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// Claims, notices and decisions name a person, so a service account token has no kinds to review
		private long? Account => RoleRules.AccountOf(CallerActors.Of(User));

		private long Me => Account ?? -1;

		private async Task<bool> HasAsync(string permission) => (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(permission))).Succeeded;

		private Task<bool> SeniorAsync() => HasAsync(Permissions.ModerationEscalations);

		private async Task<IReadOnlyList<string>> KindsAsync()
		{
			List<string> kinds = new();
			if (Account == null)
			{
				return kinds;
			}
			if (await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.Moderate))
			{
				kinds.Add(CaseSignalKinds.Report);
			}
			if (await HasAsync(Permissions.AnticheatReview))
			{
				kinds.AddRange(CaseSignalKinds.AntiCheat);
				kinds.Add(CaseSignalKinds.RuleMatch);
			}
			return kinds;
		}

		[EndpointSummary("Lists the players with waiting moderation signals, most urgent first.")]
		[EndpointDescription("kind narrows to some signal kinds (comma separated), claimed is all (default), mine or unclaimed, escalated is all (default), only or exclude.")]
		[ProducesResponseType<CasesResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/cases")]
		public async Task<IActionResult> List([FromQuery] string? kind, [FromQuery] string? claimed, [FromQuery] string? escalated)
		{
			IReadOnlyList<string> allowed = await KindsAsync();
			if (allowed.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			if (CaseActions.ReadKinds(allowed, kind, out List<string> kinds) is Failure badKind)
			{
				return RestResults.Fail(badKind);
			}
			claimed ??= "all";
			if (claimed is not ("all" or "mine" or "unclaimed"))
			{
				return RestResults.Invalid("claimed");
			}
			escalated ??= "all";
			if (escalated is not ("all" or "only" or "exclude"))
			{
				return RestResults.Invalid("escalated");
			}
			(OffsetPage page, Failure? invalid) = Paging.ReadOffset(Request);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			(int total, CasesResponse response) = await CaseActions.QueueAsync(db, kinds, Me, claimed, page.Skip, page.PerPage, HttpContext.RequestAborted, escalated, await SeniorAsync());
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(response);
		}

		// Shows chat and anti-cheat evidence of a player, so every read is audited
		[EndpointSummary("Reads what waits about one player, with its evidence, matches and the player's standing.")]
		[ProducesResponseType<CaseResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/case")]
		public async Task<IActionResult> Waiting(long userID)
		{
			IReadOnlyList<string> allowed = await KindsAsync();
			if (allowed.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			await Database.Cases.Touch(db, userID, Me, DateTime.UtcNow, HttpContext.RequestAborted);
			CaseResponse response = await CaseActions.DetailAsync(db, userID, null, allowed, HttpContext.RequestAborted);
			await Database.Moderation.LogAction(db, SanctionActions.ApiActorOf(Me), ModerationActions.CaseView, AuditTargetKinds.User, userID, null, new { signals = response.Signals.Count });
			return RestResults.Ok(response);
		}

		[EndpointSummary("Reads one decided case with the signals it covered.")]
		[ProducesResponseType<CaseResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/cases/{caseID:long}")]
		public async Task<IActionResult> Decided(long caseID)
		{
			IReadOnlyList<string> allowed = await KindsAsync();
			if (allowed.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			ModerationCase? found = caseID > 0 ? await Database.Cases.Get(db, caseID, HttpContext.RequestAborted) : null;
			if (found == null || found.Status != ModerationCaseStatuses.Closed)
			{
				return RestResults.NotFound("case");
			}
			CaseResponse response = await CaseActions.DetailAsync(db, found.UserID, found, allowed, HttpContext.RequestAborted);
			await Database.Moderation.LogAction(db, SanctionActions.ApiActorOf(Me), ModerationActions.CaseView, AuditTargetKinds.Case, caseID, null, new { user_id = found.UserID });
			return RestResults.Ok(response);
		}

		[EndpointSummary("Claims the waiting case of one player, or takes the claim over.")]
		[EndpointDescription("A claim idle for 30 minutes is free to take. A live claim of another staff member answers conflict unless take_over is set with a note. Every takeover is audited and the previous holder gets a staff notice.")]
		[ProducesResponseType<CaseSummary>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(ClaimCaseRequest))]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpPut("~/api/v1/admin/players/{userID:long}/case/claim")]
		public async Task<IActionResult> Claim(long userID)
		{
			if ((await KindsAsync()).Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			ClaimCaseRequest? request = null;
			try
			{
				if (Request.ContentLength != 0)
				{
					request = await JsonSerializer.DeserializeAsync<ClaimCaseRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
				}
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			string? note = String.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
			if (request?.TakeOver == true && note == null)
			{
				return RestResults.Invalid("note");
			}
			if (note != null && note.Length > ModerationManager.MaximumReasonLength)
			{
				return RestResults.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength });
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			Database.CaseClaim claim = await Database.Cases.Claim(db, userID, Me, DateTime.UtcNow, request?.TakeOver == true, note, await SeniorAsync(), HttpContext.RequestAborted);
			if (claim.Result == Database.CaseClaimResult.Escalated)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationEscalations));
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new HashSet<long> { Me, claim.Case.ClaimedByID ?? Me, claim.Case.EscalatedByID ?? Me });
			if (claim.Result == Database.CaseClaimResult.Held)
			{
				return RestResults.Fail(RestCodes.Conflict, new { What = "claim", Holder = RealtimeMembers.StaffOf(claim.Case.ClaimedByID!.Value, names).Name });
			}
			return RestResults.Ok(CaseActions.SummaryOf(claim.Case, names));
		}

		[EndpointSummary("Claims the most urgent unclaimed case, or with claimed=mine answers the caller's own first claimed case.")]
		[EndpointDescription("kind narrows to some signal kinds (comma separated), claimed is unclaimed (default) or mine. A claim of another staff member is never taken over. No content when nothing is left.")]
		[ProducesResponseType<ClaimedCaseResponse>(StatusCodes.Status200OK)]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpPost("~/api/v1/admin/cases/claim-next")]
		public async Task<IActionResult> ClaimNext([FromQuery] string? kind, [FromQuery] string? claimed)
		{
			IReadOnlyList<string> allowed = await KindsAsync();
			if (allowed.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			if (CaseActions.ReadClaimNext(allowed, kind, claimed, out List<string> kinds) is Failure invalid)
			{
				return RestResults.Fail(invalid);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			ModerationCase? next = await CaseActions.ClaimNextAsync(db, kinds, Me, claimed == "mine", HttpContext.RequestAborted, await SeniorAsync());
			if (next == null)
			{
				return NoContent();
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new HashSet<long> { next.UserID, Me });
			return RestResults.Ok(new ClaimedCaseResponse
			{
				Player = RealtimeMembers.StaffOf(next.UserID, names),
				Case = new CaseSummary { Id = next.ID, Status = next.Status, OpenedAt = next.OpenedAt, ClaimedBy = RealtimeMembers.StaffOf(Me, names), ClaimedAt = next.ClaimedAt }
			});
		}

		[EndpointSummary("Escalates the caller's claimed case to the seniors with a note.")]
		[EndpointDescription("Only the holder escalates. The claim ends, and the case waits for a holder of moderation.escalations, who sees it first in the queue.")]
		[ProducesResponseType<CaseSummary>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(EscalateCaseRequest))]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpPost("~/api/v1/admin/players/{userID:long}/case/escalate")]
		public async Task<IActionResult> Escalate(long userID)
		{
			if ((await KindsAsync()).Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			EscalateCaseRequest? request;
			try
			{
				request = await JsonSerializer.DeserializeAsync<EscalateCaseRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			string note = request?.Note?.Trim() ?? "";
			if (note.Length == 0)
			{
				return RestResults.Invalid("note");
			}
			if (note.Length > ModerationManager.MaximumReasonLength)
			{
				return RestResults.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength });
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			Database.CaseEscalateResult result = await Database.Cases.Escalate(db, userID, Me, note, DateTime.UtcNow, HttpContext.RequestAborted);
			if (result != Database.CaseEscalateResult.Done)
			{
				return RestResults.Fail(RestCodes.Conflict, new { What = result == Database.CaseEscalateResult.AlreadyEscalated ? "escalation" : "claim" });
			}
			return await SummaryAsync(db, userID);
		}

		[EndpointSummary("Hands an escalated case back to the staff member who escalated it, who gets a notice.")]
		[ProducesResponseType<CaseSummary>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(EscalateCaseRequest))]
		[RequirePermission(Permissions.ModerationEscalations)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/case/escalate")]
		public async Task<IActionResult> Return(long userID)
		{
			if ((await KindsAsync()).Count == 0 || !await SeniorAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationEscalations));
			}
			EscalateCaseRequest? request = null;
			try
			{
				if (Request.ContentLength != 0)
				{
					request = await JsonSerializer.DeserializeAsync<EscalateCaseRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
				}
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			string? note = String.IsNullOrWhiteSpace(request?.Note) ? null : request!.Note!.Trim();
			if (note != null && note.Length > ModerationManager.MaximumReasonLength)
			{
				return RestResults.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength });
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (await Database.Cases.Return(db, userID, Me, note, DateTime.UtcNow, HttpContext.RequestAborted) != Database.CaseEscalateResult.Done)
			{
				return RestResults.NotFound("escalation");
			}
			return await SummaryAsync(db, userID);
		}

		private async Task<IActionResult> SummaryAsync(AppDbContext db, long userID)
		{
			ModerationCase? open = await Database.Cases.GetOpen(db, userID, HttpContext.RequestAborted);
			if (open == null)
			{
				return RestResults.NotFound("case");
			}
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new[] { open.ClaimedByID ?? 0, open.EscalatedByID ?? 0 }.Where(id => id > 0).ToHashSet());
			return RestResults.Ok(CaseActions.SummaryOf(open, names));
		}

		[EndpointSummary("Releases the caller's own claim on the waiting case of one player. Another holder's claim answers conflict.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/case/claim")]
		public async Task<IActionResult> Release(long userID)
		{
			if ((await KindsAsync()).Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (!await Database.Cases.Release(db, userID, Me, HttpContext.RequestAborted))
			{
				return RestResults.Fail(RestCodes.Conflict, new { What = "claim" });
			}
			return NoContent();
		}

		// Decides the listed signals at once: no action, or the sanction applied first (with its own permission and rank
		// checks). Signals another staff member decided meanwhile are skipped; when none still waits the answer is conflict.
		[EndpointSummary("Closes the waiting case of one player with no action or a sanction.")]
		[ProducesResponseType<CloseCaseResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(CloseCaseRequest))]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpPost("~/api/v1/admin/players/{userID:long}/case/close")]
		public async Task<IActionResult> Close(long userID)
		{
			IReadOnlyList<string> allowed = await KindsAsync();
			if (allowed.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			CloseCaseRequest? request;
			try
			{
				request = await JsonSerializer.DeserializeAsync<CloseCaseRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			if (CaseActions.Validate(request, allowed) is Failure invalid)
			{
				return RestResults.Fail(invalid);
			}

			await using (AppDbContext check = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted))
			{
				if (userID <= 0 || !await Database.Users.Exists(check, userID))
				{
					return RestResults.NotFound("user");
				}
				ModerationCase? open = await Database.Cases.GetOpen(check, userID, HttpContext.RequestAborted);
				if (open?.EscalatedAt != null && !await SeniorAsync())
				{
					return RestResults.Fail(Result.Forbidden(Permissions.ModerationEscalations));
				}
				// checked before the sanction, so a refused close applies nothing
				if (open != null && Database.Cases.HeldByOther(open, Me, DateTime.UtcNow))
				{
					return RestResults.Fail(RestCodes.Conflict, new { What = "claim" });
				}
			}

			long? sanctionID = null;
			if (request!.Sanction != null)
			{
				CreateSanctionRequest sanction = request.Sanction with { Reason = request.Sanction.Reason ?? request.Note };
				Result<CreateSanctionResponse> applied = await SanctionActions.CreateAsync(m_dbFactory, Me, userID, sanction, async permission => await HasAsync(permission) ? null : Result.Forbidden(permission));
				if (!applied.Ok)
				{
					return RestResults.Fail(new Failure(applied.Code!, applied.Params!));
				}
				sanctionID = applied.Data!.SanctionId;
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			Database.ModerationActor actor = SanctionActions.ApiActorOf(Me);
			string? note = String.IsNullOrWhiteSpace(request.Note) ? null : request.Note;
			(Database.CaseCloseResult result, ModerationCase? closed, int decided) = await Database.Cases.Close(db, userID,
				request.Signals!.Select(s => new Database.CaseSignalKey(s.Kind!, s.Id)).ToArray(), Me, actor.Kind, request.Outcome!, note, sanctionID, DateTime.UtcNow, HttpContext.RequestAborted);
			if (result == Database.CaseCloseResult.NothingWaiting)
			{
				return RestResults.Fail(RestCodes.Conflict, new { What = "case" });
			}

			// a sanction that came from a report keeps pointing at it, as the appeal and evidence pages read it
			long? report = request.Signals!.Where(s => s.Kind == CaseSignalKinds.Report).Select(s => (long?)s.Id).FirstOrDefault();
			if (sanctionID != null && report != null)
			{
				await db.Sanctions.Where(s => s.ID == sanctionID && s.ReportID == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReportID, report), HttpContext.RequestAborted);
			}
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseClose, AuditTargetKinds.Case, closed!.ID, note,
				new { user_id = userID, outcome = request.Outcome, decided, sanction_id = sanctionID, signals = request.Signals!.Select(s => $"{s.Kind}:{s.Id}").ToArray() });
			await CaseActions.TellReportersAsync(db, closed.ID, HttpContext.RequestAborted);
			return RestResults.Ok(new CloseCaseResponse { CaseId = closed.ID, Decided = decided, SanctionId = sanctionID });
		}
	}
}
