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
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record AppealResponse
	{
		public long Id { get; init; }
		public long SanctionId { get; init; }

		public string Status { get; init; } = "";
		public string Text { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? DecidedAt { get; init; }

		public string? DecisionReason { get; init; }

		public static AppealResponse Of(Appeal a) => new AppealResponse
		{
			Id = a.ID, SanctionId = a.SanctionID, Status = a.Status, Text = a.Text, CreatedAt = a.CreatedAt, DecidedAt = a.DecidedAt, DecisionReason = a.DecisionReason
		};
	}

	// Public reason and dates only, never the notes, evidence or staff member
	public sealed record MySanctionResponse
	{
		public long Id { get; init; }

		public string Type { get; init; } = "";
		public string? Reason { get; init; }
		public DateTime CreatedAt { get; init; }
		public DateTime? ExpiresAt { get; init; }
		public DateTime? LiftedAt { get; init; }
		public bool Active { get; init; }

		// Open to a new appeal: no appeal yet, and the sanction is active or ended within the last 30 days
		public bool CanAppeal { get; init; }
		public AppealResponse? Appeal { get; init; }
	}

	public sealed record MySanctionsResponse
	{
		public IReadOnlyList<MySanctionResponse> Sanctions { get; init; } = [];
	}

	public sealed record AppealRequest
	{
		public string? Text { get; init; }
	}

	public sealed record StaffAppealResponse
	{
		public long Id { get; init; }
		public long SanctionId { get; init; }
		public Member Player { get; init; } = new();
		public string Status { get; init; } = "";
		public string Text { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? DecidedAt { get; init; }
		public string? DecisionReason { get; init; }
		public Member? DecidedBy { get; init; }
		public string SanctionType { get; init; } = "";
		public string? SanctionReason { get; init; }
		public DateTime SanctionCreatedAt { get; init; }
		public DateTime? SanctionExpiresAt { get; init; }
		public DateTime? SanctionLiftedAt { get; init; }

		// The decided case behind the sanction, or behind the mute an escalated ban replaced; null for a sanction given outside a case
		public long? CaseId { get; init; }
	}

	public sealed record StaffAppealsResponse
	{
		public IReadOnlyList<StaffAppealResponse> Appeals { get; init; } = [];
	}

	public sealed record DecideAppealRequest
	{
		public string? Decision { get; init; }
		public string? Reason { get; init; }
		public DateTime? ExpiresAt { get; init; }
		// lift of a ban only, as remove_hardware of a lift (LiftSanctionRequest)
		public bool? RemoveHardware { get; init; }
	}

	// A banned player may use these routes; the realtime hub and the rest stay closed to them
	[ApiController]
	[Authorize(AuthenticationSchemes = SessionTokenHandler.SchemeName)]
	public sealed class MeAppealsController : ControllerBase
	{
		private readonly AppealService m_appeals;

		public MeAppealsController(AppealService appeals)
		{
			m_appeals = appeals;
		}

		private Int64 Me => RealtimeClaims.UserID(User);

		[AllowBannedSession]
		[EndpointSummary("Lists the mutes and bans of the caller, newest first.")]
		[ProducesResponseType<MySanctionsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me/sanctions")]
		public async Task<IActionResult> List()
		{
			return RestResults.Ok(await m_appeals.SanctionsAsync(Me, HttpContext.RequestAborted));
		}

		[AllowBannedSession]
		[EndpointSummary("Appeals one of the sanctions of the caller.")]
		[EndpointDescription("While the sanction is active and for 30 days after it ended; one appeal per sanction, and a decision is final.")]
		[ProducesResponseType<AppealResponse>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(AppealRequest))]
		[HttpPost("~/api/v1/me/sanctions/{sanctionID:long}/appeal")]
		public async Task<IActionResult> Create(long sanctionID)
		{
			AppealRequest? body;
			try
			{
				using StreamReader reader = new StreamReader(Request.Body);
				string json = await reader.ReadToEndAsync();
				body = String.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AppealRequest>(json, ApiResults.Json);
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}

			Result<AppealResponse> opened = await m_appeals.OpenAsync(Me, sanctionID, body?.Text, HttpContext.RequestAborted);
			return opened.Ok ? RestResults.Created(opened.Data!) : RestResults.Fail(new Failure(opened.Code!, opened.Params!));
		}
	}

	// Reading needs appeals.review; a decision that lifts or shortens needs the permission of the sanction's type too
	public sealed class StaffAppealsController : ApiControllerBase
	{
		private readonly AppealService m_appeals;

		public StaffAppealsController(AppealService appeals, IAuthorizationService authorization) : base(authorization)
		{
			m_appeals = appeals;
		}

		private static IActionResult Answer(Result<StaffAppealResponse> result) => result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(new Failure(result.Code!, result.Params!));

		private static readonly Dictionary<string, string> s_decisions = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["uphold"] = AppealStatuses.Upheld,
			["lift"] = AppealStatuses.Lifted,
			["shorten"] = AppealStatuses.Shortened
		};

		[AllowSignInCookie]
		[EndpointSummary("Lists appeals, oldest first.")]
		[EndpointDescription("Filter with status (open, upheld, lifted or shortened); paged like the other lists.")]
		[ProducesResponseType<StaffAppealsResponse>(StatusCodes.Status200OK)]
		[RequirePermission(Permissions.AppealsReview)]
		[HttpGet("~/api/v1/appeals")]
		public async Task<IActionResult> List([FromQuery] string? status)
		{
			if (status != null && status != AppealStatuses.Open && status != AppealStatuses.Upheld && status != AppealStatuses.Lifted && status != AppealStatuses.Shortened)
			{
				return RestResults.Invalid("status");
			}
			(OffsetPage page, Failure? failure) = Paging.ReadOffset(Request);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			(int total, StaffAppealsResponse response) = await m_appeals.ListAsync(status, page, HttpContext.RequestAborted);
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(response);
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads one appeal.")]
		[ProducesResponseType<StaffAppealResponse>(StatusCodes.Status200OK)]
		[RequirePermission(Permissions.AppealsReview)]
		[HttpGet("~/api/v1/appeals/{appealID:long}")]
		public async Task<IActionResult> Get(long appealID)
		{
			return Answer(await m_appeals.GetAsync(appealID, HttpContext.RequestAborted));
		}

		[AllowSignInCookie]
		[EndpointSummary("Decides an open appeal.")]
		[EndpointDescription("uphold keeps the sanction, lift ends it, shorten ends it at expires_at. reason is the answer the player reads. remove_hardware with lift of a ban also removes the player's own machine ids, volume serials and MACs from every active ban of another account, in the same step; those bans stay, and the player's other active bans keep their devices.")]
		[ProducesResponseType<StaffAppealResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(DecideAppealRequest))]
		[RequirePermission(Permissions.AppealsReview)]
		[HttpPost("~/api/v1/appeals/{appealID:long}/decision")]
		public async Task<IActionResult> Decide(long appealID)
		{
			(DecideAppealRequest? body, Failure? malformed) = await ReadBodyAsync<DecideAppealRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			if (body?.Decision == null || !s_decisions.TryGetValue(body.Decision, out string? status))
			{
				return RestResults.Invalid("decision");
			}
			string reason = body.Reason?.Trim() ?? "";
			if (reason.Length == 0 || reason.Length > ModerationManager.MaximumReasonLength)
			{
				return RestResults.Invalid("reason");
			}

			return Answer(await m_appeals.DecideAsync(Me, appealID, status, reason, body.ExpiresAt, body.RemoveHardware == true, RequirePermissionAsync, HttpContext.RequestAborted));
		}
	}
}
