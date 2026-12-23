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

using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	// A client reads the checksum before sign-in, which sends it, so the route is anonymous
	[ApiController]
	[AllowAnonymous]
	public sealed class ReleaseBuildController : ControllerBase
	{
		private readonly ReleaseBuilds m_builds;

		public ReleaseBuildController(ReleaseBuilds builds)
		{
			m_builds = builds;
		}

		[EndpointSummary("Gives the checksums of the executable of the Windows release of a game client to a binary registered for that release.")]
		[ProducesResponseType<ReleaseBuildResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/release_build")]
		public async Task<IActionResult> Get()
		{
			Result<ReleaseBuildResponse> result = await m_builds.GetAsync(Request.Query["client"].FirstOrDefault(), Request.Query["sha256"].FirstOrDefault(), HttpContext.RequestAborted);
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(new Failure(result.Code!, result.Params!));
		}
	}
}
