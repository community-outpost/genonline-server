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

using GenOnlineService.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Rest
{
	// A client reads the table to tell which replays it can play, offline too, so the route is anonymous
	[ApiController]
	[AllowAnonymous]
	public sealed class ReplayGenerationsController : ControllerBase
	{
		private readonly ReplayGenerations m_generations;

		public ReplayGenerationsController(ReplayGenerations generations)
		{
			m_generations = generations;
		}

		[EndpointSummary("Gives the replay logic generation of each release build of a game client.")]
		[ProducesResponseType<ReplayGenerationsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/replay_generations")]
		public IActionResult Get()
		{
			Result<ReplayGenerationsResponse> result = m_generations.Get(Request.Query["client"].FirstOrDefault());
			return result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(new Failure(result.Code!, result.Params!));
		}
	}
}
