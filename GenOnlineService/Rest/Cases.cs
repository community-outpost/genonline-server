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

		public static CaseEscalation? Of(PlayerCards cards, ModerationCase? c, IReadOnlyDictionary<long, (string Name, int Tag)> names) => c?.EscalatedAt is DateTime at
			? new CaseEscalation { At = at, By = c.EscalatedByID is long by ? cards.StaffOf(by, names) : null, Note = c.EscalationNote ?? "" }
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

		internal static HashSet<long> EscalatedOf(Dictionary<long, ModerationCase> claims) => claims.Values.Where(c => c.EscalatedAt != null).Select(c => c.UserID).ToHashSet();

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

		internal static CaseSummary SummaryOf(PlayerCards cards, ModerationCase c, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new CaseSummary
		{
			Id = c.ID,
			Status = c.Status,
			OpenedAt = c.OpenedAt,
			ClaimedBy = c.ClaimedByID is long claimer ? cards.StaffOf(claimer, names) : null,
			ClaimedAt = c.ClaimedAt,
			LastActiveAt = c.Status == ModerationCaseStatuses.Open ? c.LastActiveAt ?? c.ClaimedAt : null,
			ClaimExpired = c.Status == ModerationCaseStatuses.Open && c.ClaimedByID != null && !Database.Cases.IsLive(c, DateTime.UtcNow),
			Escalation = CaseEscalation.Of(cards, c, names),
			ClosedAt = c.ClosedAt,
			ClosedBy = c.ClosedByID is long closer ? cards.StaffOf(closer, names) : null,
			Outcome = c.Outcome,
			Note = c.Note,
			SanctionId = c.SanctionID
		};

		internal static CaseSignal SignalOf(PlayerCards cards, Database.CaseSignalRow row, Dictionary<long, Database.Chat.ReportEvidence> evidence, IReadOnlyDictionary<long, (string Name, int Tag)> names, IReadOnlyDictionary<long, string> ruleNames,
			IReadOnlyDictionary<long, List<AnticheatEacWitness>> witnesses, IReadOnlyDictionary<long, Database.ReporterScore> scores, IReadOnlyDictionary<long, string> translations)
		{
			CaseSignal signal = new CaseSignal { Kind = row.Kind, Id = row.ID, At = row.At, MatchId = row.MatchID, LobbyId = row.LobbyID };
			if (row.Report is PlayerReport report)
			{
				Database.Chat.ReportEvidence found = evidence[row.ID];
				CaseMessage Line(Database.Chat.ReportEvidenceMessage m, string part) => new CaseMessage
				{
					Id = m.ID, Author = cards.StaffOf(m.SenderID, names), Content = m.Content, At = m.CreatedAt, Deleted = m.DeletedAt != null, Part = part, Scope = m.Scope, Translation = translations.GetValueOrDefault(m.ID)
				};
				List<CaseMessage> conversation = found.Message == null
					? [.. found.Messages.Select(m => Line(m, "recent")), .. found.MatchMessages.Select(m => Line(m, "match"))]
					: [.. found.Before.Select(m => Line(m, "before")), Line(found.Message, "message"), .. found.After.Select(m => Line(m, "after"))];
				return signal with
				{
					Reporter = cards.StaffOf(report.ReporterID, names),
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
					Reporter = cards.StaffOf(w.ReporterId, names), ReporterScore = ReporterScoreView.Of(scores.GetValueOrDefault(w.ReporterId)), At = w.CreatedAt, Action = w.Action, ReasonCode = w.ReasonCode, ViolationType = w.ViolationType, Details = w.Details
				}).ToArray() : null,
				EpicReferenceId = row.EpicReferenceId,
				EpicAction = row.EpicAction,
				EpicPlacedAt = row.EpicPlacedAt,
				EpicExpiresAt = row.EpicExpiresAt
			};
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
		private readonly CaseService m_cases;
		private readonly IAuthorizationService m_authorization;

		public CasesController(CaseService cases, IAuthorizationService authorization)
		{
			m_cases = cases;
			m_authorization = authorization;
		}

		private static IActionResult Answer<T>(Result<T> result) where T : class => result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(new Failure(result.Code!, result.Params!));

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

			(int total, CasesResponse response) = await m_cases.ListAsync(kinds, Me, claimed, escalated, await SeniorAsync(), page.Skip, page.PerPage, HttpContext.RequestAborted);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(response);
		}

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
			return Answer(await m_cases.WaitingAsync(Me, userID, allowed, HttpContext.RequestAborted));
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
			return Answer(await m_cases.DecidedAsync(Me, caseID, allowed, HttpContext.RequestAborted));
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
			return Answer(await m_cases.ClaimAsync(Me, userID, request, await SeniorAsync(), HttpContext.RequestAborted));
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
			ClaimedCaseResponse? next = await m_cases.ClaimNextAsync(Me, kinds, claimed == "mine", await SeniorAsync(), HttpContext.RequestAborted);
			return next == null ? NoContent() : RestResults.Ok(next);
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
			return Answer(await m_cases.EscalateAsync(Me, userID, request, HttpContext.RequestAborted));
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
			return Answer(await m_cases.ReturnAsync(Me, userID, request, HttpContext.RequestAborted));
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
			Result<Empty> released = await m_cases.ReleaseAsync(Me, userID, HttpContext.RequestAborted);
			return released.Ok ? NoContent() : RestResults.Fail(new Failure(released.Code!, released.Params!));
		}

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
			return Answer(await m_cases.CloseAsync(Me, userID, request, allowed, async permission => await HasAsync(permission) ? null : Result.Forbidden(permission), HttpContext.RequestAborted));
		}
	}
}
