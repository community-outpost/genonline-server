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
using GenOnlineService.Rooms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;

namespace GenOnlineService.Rest
{
	// An omitted field keeps its value, slow_mode_s 0 turns slow mode off. MVC binds these with no naming policy, so
	// a multi-word field names its snake_case form.
	public sealed record RoomModerationRequest
	{
		[JsonPropertyName("slow_mode_s")] public int? SlowModeS { get; init; }
		public bool? Locked { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record RoomClearRequest
	{
		[JsonPropertyName("since_s")] public long? SinceS { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record RoomClearResponse
	{
		public int Cleared { get; init; }
	}

	public sealed record LiveRoom
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public int SlowModeS { get; init; }
		public bool Locked { get; init; }
		public int Online { get; init; }
	}

	// The enabled rooms players chat in, in the order clients list them, online counts the players in the room on this copy
	public sealed record LiveRoomsResponse
	{
		public IReadOnlyList<LiveRoom> Rooms { get; init; } = [];
	}

	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class RoomControlsController : ControllerBase
	{
		private readonly RoomService m_rooms;

		public RoomControlsController(RoomService rooms)
		{
			m_rooms = rooms;
		}

		[EndpointSummary("Lists the enabled chat rooms with their slow mode, lock and the players in each on this copy.")]
		[ProducesResponseType<LiveRoomsResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.ChatModeration)]
		[HttpGet("~/api/v1/admin/rooms/live")]
		public IActionResult Live()
		{
			return RestResults.Ok(m_rooms.Live());
		}

		[RequirePermission(Permissions.ModerationMute)]
		[EndpointSummary("Sets the slow mode or the lock of a chat room. A locked room takes messages from staff only.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpPatch("~/api/v1/admin/rooms/{id:int}/moderation")]
		public async Task<IActionResult> Moderate(int id, [FromBody] RoomModerationRequest? body)
		{
			return ApiResults.NoContent(await m_rooms.ModerateAsync(CallerActors.Of(User), id, body ?? new RoomModerationRequest()));
		}

		[RequirePermission(Permissions.ChatDeleteAny)]
		[EndpointSummary("Deletes the messages of a chat room from the last since_s seconds for every player. Staff who outrank the caller keep theirs.")]
		[ProducesResponseType<RoomClearResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/rooms/{id:int}/clear")]
		public async Task<IActionResult> Clear(int id, [FromBody] RoomClearRequest? body)
		{
			return ApiResults.Answer(await m_rooms.ClearAsync(CallerActors.Of(User), id, body ?? new RoomClearRequest()));
		}
	}
}
