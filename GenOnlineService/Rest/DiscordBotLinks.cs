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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	public sealed record DiscordBotLinkRequest
	{
		// A string, so a snowflake keeps every digit in JavaScript
		[JsonPropertyName("discord_user_id")] public string? DiscordUserId { get; init; }
	}

	public sealed record DiscordBotLinkResponse
	{
		public string? DiscordUserId { get; init; }
	}

	// The Discord account the bot treats as a player for its staff commands only, never a sign-in, and setting it hands that
	// Discord user the player's staff permissions in the bot, so it takes roles.manage and the rank rule of roles
	[ApiController]
	[RequirePermission(Permissions.RolesManage)]
	public sealed class DiscordBotLinksController : ControllerBase
	{
		private readonly DiscordLinkService m_links;

		public DiscordBotLinksController(DiscordLinkService links)
		{
			m_links = links;
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the Discord account the bot treats as a player.")]
		[ProducesResponseType<DiscordBotLinkResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{id:long}/discord_bot_link")]
		public async Task<IActionResult> Get(long id)
		{
			return Answer(await m_links.GetAsync(id));
		}

		[AllowSignInCookie]
		[EndpointSummary("Sets the Discord account the bot treats as a player.")]
		[ProducesResponseType<DiscordBotLinkResponse>(StatusCodes.Status200OK)]
		[HttpPut("~/api/v1/players/{id:long}/discord_bot_link")]
		public async Task<IActionResult> Put(long id, [FromBody] DiscordBotLinkRequest? body)
		{
			return Answer(await m_links.SetAsync(CallerActors.Of(User), id, body?.DiscordUserId));
		}

		[AllowSignInCookie]
		[EndpointSummary("Removes the Discord account the bot treats as a player.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/players/{id:long}/discord_bot_link")]
		public async Task<IActionResult> Delete(long id)
		{
			Result<Empty> cleared = await m_links.ClearAsync(CallerActors.Of(User), id);
			return cleared.Ok ? new NoContentResult() : RestResults.Fail(cleared.Code!, cleared.Params);
		}

		private static IActionResult Answer(Result<DiscordBotLinkResponse> result) => result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
	}
}
