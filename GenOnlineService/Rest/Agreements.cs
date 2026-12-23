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

namespace GenOnlineService.Rest
{
	public sealed record AgreementDocumentState
	{
		public string Document { get; init; } = "";
		public string Version { get; init; } = "";
		// yyyy-MM-dd, null when the operator gave no date
		public string? Date { get; init; }
		public string Url { get; init; } = "";
		public AgreedVersion? Agreed { get; init; }
		public bool Owed { get; init; }
	}

	// May be older than the current version
	public sealed record AgreedVersion
	{
		public string Version { get; init; } = "";
		public DateTime AgreedAt { get; init; }
	}

	public sealed record AgreementsResponse
	{
		public IReadOnlyList<AgreementDocumentState> Documents { get; init; } = [];
		public string? PrivacyUrl { get; init; }
		// in the order the sign-in asks
		public IReadOnlyList<string> Owed { get; init; } = [];
	}

	public sealed record AcceptAgreementRequest
	{
		public string? Document { get; init; }
		public string? Version { get; init; }
	}

	public sealed class AgreementsController : ApiControllerBase
	{
		private readonly AgreementService m_agreements;
		private readonly AgreementsSettings m_settings;

		public AgreementsController(AgreementService agreements, IAuthorizationService authorization) : base(authorization)
		{
			m_agreements = agreements;
			m_settings = agreements.Settings;
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the agreements of the caller: the versions in force, the versions agreed and what is owed.")]
		[ProducesResponseType<AgreementsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me/agreements")]
		public async Task<IActionResult> Get()
		{
			return ApiResults.Ok(await StateAsync(Me, HttpContext.RequestAborted));
		}

		[AllowSignInCookie]
		[EndpointSummary("Agrees to the version in force of one document for the caller.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(AcceptAgreementRequest))]
		[HttpPost("~/api/v1/me/agreements")]
		public async Task<IActionResult> Accept()
		{
			(AcceptAgreementRequest? body, Failure? malformed) = await ReadBodyAsync<AcceptAgreementRequest>();
			if (malformed is Failure broken)
			{
				return ApiResults.Fail(broken);
			}

			AgreementDocument? document = m_settings.Find(body?.Document);
			if (document == null || !document.Required)
			{
				return ApiResults.Fail(Result.Invalid("document"));
			}
			// only the version in force: a page loaded before a new version was published cannot agree to the old one
			if (body!.Version != document.Version)
			{
				return ApiResults.Fail(Result.Invalid("version"));
			}

			await m_agreements.AcceptAsync(Me, document.Name, document.Version!, ModerationSources.Api);
			return NoContent();
		}

		private async Task<AgreementsResponse> StateAsync(Int64 userID, CancellationToken cancellationToken)
		{
			if (!m_settings.Any)
			{
				return new AgreementsResponse { PrivacyUrl = m_settings.PrivacyUrl };
			}

			(Dictionary<string, UserAgreement> latest, IReadOnlyList<AgreementDocument> owed) = await m_agreements.StateAsync(userID, cancellationToken);

			return new AgreementsResponse
			{
				Documents = m_settings.Required.Select(d => new AgreementDocumentState
				{
					Document = d.Name,
					Version = d.Version!,
					Date = d.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
					Url = d.Url!,
					Agreed = latest.TryGetValue(d.Name, out UserAgreement? agreed) ? new AgreedVersion { Version = agreed.Version, AgreedAt = agreed.AgreedAt } : null,
					Owed = owed.Contains(d)
				}).ToList(),
				PrivacyUrl = m_settings.PrivacyUrl,
				Owed = owed.Select(d => d.Name).ToList()
			};
		}
	}
}
