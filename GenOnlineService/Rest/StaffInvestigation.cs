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
using GenOnlineService.Investigation;
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	public static class StaffInvestigation
	{
		public static PortalAddressFacts? FactsOf(AddressFacts? facts)
		{
			return facts == null ? null : new PortalAddressFacts { Country = facts.Country, City = facts.City, Asn = facts.Asn, NetworkOwner = facts.NetworkOwner };
		}
	}

	[ApiController]
	[Authorize]
	public sealed class StaffInvestigationController : ControllerBase
	{
		private readonly StaffInvestigationService m_investigation;

		public StaffInvestigationController(StaffInvestigationService investigation)
		{
			m_investigation = investigation;
		}

		// ?kind=&value= (or &key= for a device of the inspection), offset paged; every search writes an audit row. &raw=true
		// with a key also reveals the value the client sent, players.inspect being an admin and owner permission
		[AllowSignInCookie]
		[RequirePermission(Permissions.PlayersInspect)]
		[EndpointSummary("Finds every account that used a MAC address, machine id, volume serial, device fingerprint, IP address, IP range or country.")]
		[ProducesResponseType<PortalInvestigation>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/investigate")]
		public async Task<IActionResult> Search()
		{
			(IdentifierQuery? query, Failure? failure) = IdentifierSearch.Read(StaffPlayerActions.First(Request.Query, "kind"), StaffPlayerActions.First(Request.Query, "value"), StaffPlayerActions.First(Request.Query, "key"));
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}
			(OffsetPage page, Failure? pageFailure) = Paging.ReadOffset(Request);
			if (pageFailure != null)
			{
				return RestResults.Fail(pageFailure.Value);
			}
			string? rawText = StaffPlayerActions.First(Request.Query, "raw");
			bool raw = rawText == "true";
			if (rawText != null && ((!raw && rawText != "false") || (raw && StaffPlayerActions.First(Request.Query, "key") == null)))
			{
				return RestResults.Fail(Result.Invalid("raw"));
			}

			(Result<PortalInvestigation> answer, bool hasNext) = await m_investigation.SearchAsync(StaffEnrichment.Of(HttpContext.RequestServices), CallerActors.Of(User), query!, page, HttpContext.RequestAborted, raw);
			if (answer.Ok)
			{
				Paging.WriteOffsetHeaders(HttpContext, page, hasNext);
			}
			return ApiResults.Answer(answer);
		}
	}
}
