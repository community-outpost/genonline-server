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

using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;

namespace GenOnlineService.Api
{

	// Every field is required, an update replaces the whole offence; enabled defaults to true
	public sealed record OffenceRequest
	{
		public string? Code { get; init; }
		public string? Title { get; init; }
		public string? PlayerText { get; init; }
		public IReadOnlyList<OffenceStep>? Ladder { get; init; }
		public int? LookbackDays { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public bool? Enabled { get; init; }
	}

	public sealed record OffenceReorderRequest
	{
		public IReadOnlyList<long>? Ids { get; init; }
	}

	public sealed record OffenceInfo
	{
		public long Id { get; init; }
		public string Code { get; init; } = "";
		public string Title { get; init; } = "";
		public string PlayerText { get; init; } = "";
		public IReadOnlyList<OffenceStep> Ladder { get; init; } = [];
		public int LookbackDays { get; init; }
		public int Position { get; init; }
		public bool Enabled { get; init; }
	}

	// In picker order, the disabled ones included
	public sealed record OffencesResponse
	{
		public IReadOnlyList<OffenceInfo> Offences { get; init; } = [];
	}

	// Count earlier offences inside the lookback lead to the ladder step at Step
	public sealed record OffenceSuggestionResponse
	{
		public long OffenceId { get; init; }
		public int Step { get; init; }
		public OffenceStep Suggested { get; init; } = new();
		public int Count { get; init; }
		public int LookbackDays { get; init; }
	}

	[AllowSignInCookie]
	public sealed class OffencesController : ApiControllerBase
	{
		private readonly OffenceService m_offences;

		public OffencesController(OffenceService offences, IAuthorizationService authorization) : base(authorization)
		{
			m_offences = offences;
		}

		[EndpointSummary("Lists the sanction offences in picker order, the disabled ones included.")]
		[ProducesResponseType<OffencesResponse>(StatusCodes.Status200OK)]
		[RequirePermission(Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.ModerationOffencesManage)]
		[HttpGet("~/api/v1/offences")]
		public async Task<IActionResult> List() => ApiResults.Answer(await m_offences.ListAsync(RequirePermissionAsync));

		[EndpointSummary("Suggests the outcome of an offence for a player from their earlier sanctions for it.")]
		[ProducesResponseType<OffenceSuggestionResponse>(StatusCodes.Status200OK)]
		[RequirePermission(Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/players/{userID:long}/offences/{offenceID:long}/suggestion")]
		public async Task<IActionResult> Suggest(long userID, long offenceID) => ApiResults.Answer(await m_offences.SuggestAsync(userID, offenceID, RequirePermissionAsync));

		[EndpointSummary("Adds a sanction offence at the end of the list.")]
		[ProducesResponseType<OffencesResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(OffenceRequest))]
		[RequirePermission(Permissions.ModerationOffencesManage)]
		[HttpPost("~/api/v1/offences")]
		public async Task<IActionResult> Create()
		{
			(OffenceRequest? body, Failure? malformed) = await ReadBodyAsync<OffenceRequest>();
			return malformed != null
				? ApiResults.Fail(malformed.Value)
				: ApiResults.Answer(await m_offences.CreateAsync(SanctionActions.ApiActorOf(Me), body ?? new OffenceRequest(), RequirePermissionAsync));
		}

		[EndpointSummary("Replaces a sanction offence, which enables or disables it too.")]
		[ProducesResponseType<OffencesResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(OffenceRequest))]
		[RequirePermission(Permissions.ModerationOffencesManage)]
		[HttpPut("~/api/v1/offences/{offenceID:long}")]
		public async Task<IActionResult> Update(long offenceID)
		{
			(OffenceRequest? body, Failure? malformed) = await ReadBodyAsync<OffenceRequest>();
			return malformed != null
				? ApiResults.Fail(malformed.Value)
				: ApiResults.Answer(await m_offences.UpdateAsync(SanctionActions.ApiActorOf(Me), offenceID, body ?? new OffenceRequest(), RequirePermissionAsync));
		}

		[EndpointSummary("Sets the picker order of every sanction offence.")]
		[ProducesResponseType<OffencesResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(OffenceReorderRequest))]
		[RequirePermission(Permissions.ModerationOffencesManage)]
		[HttpPost("~/api/v1/offences/reorder")]
		public async Task<IActionResult> Reorder()
		{
			(OffenceReorderRequest? body, Failure? malformed) = await ReadBodyAsync<OffenceReorderRequest>();
			return malformed != null
				? ApiResults.Fail(malformed.Value)
				: ApiResults.Answer(await m_offences.ReorderAsync(SanctionActions.ApiActorOf(Me), body ?? new OffenceReorderRequest(), RequirePermissionAsync));
		}

		[EndpointSummary("Deletes a sanction offence that no sanction carries.")]
		[ProducesResponseType<OffencesResponse>(StatusCodes.Status200OK)]
		[RequirePermission(Permissions.ModerationOffencesManage)]
		[HttpDelete("~/api/v1/offences/{offenceID:long}")]
		public async Task<IActionResult> Delete(long offenceID) => ApiResults.Answer(await m_offences.DeleteAsync(SanctionActions.ApiActorOf(Me), offenceID, RequirePermissionAsync));
	}
}
