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
using GenOnlineService.Catalog;
using GenOnlineService.OpenApi;
using GenOnlineService.Rooms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace GenOnlineService.Rest
{
	public sealed record RoomCreateRequest
	{
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public bool IsDefault { get; init; }
		public bool ShowAllMatches { get; init; }
		// "generals" or "zerohour", or null or empty for a room of both games
		public string? Game { get; init; }
	}

	// An omitted field keeps its value
	public sealed record RoomUpdateRequest
	{
		public string? Name { get; init; }
		public bool? Enabled { get; init; }
		public bool? IsDefault { get; init; }
		public bool? ShowAllMatches { get; init; }
		// Null or empty makes it a room of both games
		public string? Game { get; init; }
	}

	// The ids are every sibling under the parent in their new order
	public sealed record RoomReorderRequest
	{
		public long? ParentId { get; init; }
		public IReadOnlyList<long> Ids { get; init; } = [];
	}

	public sealed record RoomResponse
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public long? ParentId { get; init; }
		public bool IsDefault { get; init; }
		public int Position { get; init; }
		public bool Enabled { get; init; }
		public bool ShowAllMatches { get; init; }
		public string? Game { get; init; }

		public static RoomResponse Of(ChatRoomRow row) => new()
		{
			Id = row.ID,
			Name = row.Name,
			ParentId = row.ParentID,
			IsDefault = row.IsDefault,
			Position = row.Position,
			Enabled = row.Enabled,
			ShowAllMatches = row.ShowAllMatches,
			Game = row.Game
		};
	}

	// Depth first, the siblings in their order, the disabled rooms included
	public sealed record RoomsResponse
	{
		public IReadOnlyList<RoomResponse> Rooms { get; init; } = [];

		public static RoomsResponse Of(IReadOnlyList<ChatRoomRow> rows) => new() { Rooms = RoomRules.Ordered(rows).Select(RoomResponse.Of).ToArray() };
	}

	public static class RoomBodies
	{
		private static readonly string[] s_create = ["name", "parent_id", "is_default", "show_all_matches", "game"];
		private static readonly string[] s_update = ["name", "enabled", "is_default", "show_all_matches", "game"];
		private static readonly string[] s_reorder = ["parent_id", "ids"];

		private static JsonObject? Fields(JsonNode? body, string[] known, out Failure? failure)
		{
			failure = null;
			if (body is not JsonObject fields)
			{
				failure = Result.Invalid("body");
				return null;
			}

			string? unknown = fields.Select(f => f.Key).FirstOrDefault(key => !known.Contains(key));
			if (unknown != null)
			{
				failure = Result.Invalid(unknown);
				return null;
			}
			return fields;
		}

		private static bool TryText(JsonObject fields, string key, out string? value)
		{
			value = null;
			return !fields.ContainsKey(key) || (fields[key] is JsonValue node && node.TryGetValue(out value));
		}

		private static bool TryFlag(JsonObject fields, string key, out bool? value)
		{
			value = null;
			if (!fields.ContainsKey(key))
			{
				return true;
			}
			if (fields[key] is JsonValue node && node.TryGetValue(out bool flag))
			{
				value = flag;
				return true;
			}
			return false;
		}

		// An absent game is null and a null or empty one is the empty string, a room of both games
		private static bool TryGame(JsonObject fields, out string? game)
		{
			game = null;
			if (!fields.ContainsKey("game"))
			{
				return true;
			}
			if (fields["game"] == null)
			{
				game = "";
				return true;
			}
			return fields["game"] is JsonValue node && node.TryGetValue(out game) && (game.Length == 0 || RoomRules.Games.Contains(game));
		}

		private static bool TryInt(JsonNode? node, out int value)
		{
			value = 0;
			return node is JsonValue number && number.TryGetValue(out value);
		}

		private static bool TryParent(JsonObject fields, out int? parent)
		{
			parent = null;
			if (!fields.ContainsKey("parent_id") || fields["parent_id"] == null)
			{
				return true;
			}
			bool ok = TryInt(fields["parent_id"], out int id);
			parent = ok ? id : null;
			return ok;
		}

		public static (RoomCreateRequest? Body, Failure? Failure) ParseCreate(JsonNode? body)
		{
			JsonObject? fields = Fields(body, s_create, out Failure? failure);
			if (fields == null)
			{
				return (null, failure);
			}
			if (!TryText(fields, "name", out string? name) || name == null && fields.ContainsKey("name"))
			{
				return (null, Result.Invalid("name"));
			}
			if (!TryParent(fields, out int? parent))
			{
				return (null, Result.Invalid("parent_id"));
			}
			if (!TryFlag(fields, "is_default", out bool? isDefault))
			{
				return (null, Result.Invalid("is_default"));
			}
			if (!TryFlag(fields, "show_all_matches", out bool? showAll))
			{
				return (null, Result.Invalid("show_all_matches"));
			}

			if (!TryGame(fields, out string? game))
			{
				return (null, Result.Invalid("game"));
			}

			return (new RoomCreateRequest { Name = name ?? "", ParentId = parent, IsDefault = isDefault ?? false, ShowAllMatches = showAll ?? false, Game = game }, null);
		}

		public static (RoomUpdateRequest? Body, Failure? Failure) ParseUpdate(JsonNode? body)
		{
			JsonObject? fields = Fields(body, s_update, out Failure? failure);
			if (fields == null)
			{
				return (null, failure);
			}
			if (!TryText(fields, "name", out string? name) || name == null && fields.ContainsKey("name"))
			{
				return (null, Result.Invalid("name"));
			}
			if (!TryFlag(fields, "enabled", out bool? enabled))
			{
				return (null, Result.Invalid("enabled"));
			}
			if (!TryFlag(fields, "is_default", out bool? isDefault))
			{
				return (null, Result.Invalid("is_default"));
			}
			if (!TryFlag(fields, "show_all_matches", out bool? showAll))
			{
				return (null, Result.Invalid("show_all_matches"));
			}

			if (!TryGame(fields, out string? game))
			{
				return (null, Result.Invalid("game"));
			}

			return (new RoomUpdateRequest { Name = name, Enabled = enabled, IsDefault = isDefault, ShowAllMatches = showAll, Game = game }, null);
		}

		public static (RoomReorderRequest? Body, Failure? Failure) ParseReorder(JsonNode? body)
		{
			JsonObject? fields = Fields(body, s_reorder, out Failure? failure);
			if (fields == null)
			{
				return (null, failure);
			}
			if (!TryParent(fields, out int? parent))
			{
				return (null, Result.Invalid("parent_id"));
			}
			if (fields["ids"] is not JsonArray list)
			{
				return (null, Result.Invalid("ids"));
			}

			List<long> ids = [];
			foreach (JsonNode? node in list)
			{
				if (!TryInt(node, out int id))
				{
					return (null, Result.Invalid("ids"));
				}
				ids.Add(id);
			}
			return (new RoomReorderRequest { ParentId = parent, Ids = ids }, null);
		}
	}

	// Every change is audited and reaches every copy and every connected client at once
	[ApiController]
	[AllowSignInCookie]
	[RequirePermission(Permissions.ChannelsManage)]
	public sealed class RoomsController : ControllerBase
	{
		private readonly RoomService m_rooms;

		public RoomsController(RoomService rooms)
		{
			m_rooms = rooms;
		}

		[EndpointSummary("Lists the chat rooms in order, the disabled ones included.")]
		[ProducesResponseType<RoomsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/rooms")]
		public async Task<IActionResult> List()
		{
			return RestResults.Ok(await m_rooms.ListAsync());
		}

		[EndpointSummary("Adds a chat room at the end of its siblings; the first enabled child of a room becomes its default.")]
		[ProducesResponseType<RoomsResponse>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(RoomCreateRequest))]
		[HttpPost("~/api/v1/admin/rooms")]
		public async Task<IActionResult> Create([FromBody] JsonNode? body)
		{
			(RoomCreateRequest? request, Failure? bad) = RoomBodies.ParseCreate(body);
			if (bad != null)
			{
				return RestResults.Fail(bad.Value);
			}

			Result<RoomsResponse> added = await m_rooms.CreateAsync(CallerActors.Of(User), request!);
			return added.Ok ? RestResults.Created(added.Data!) : RestResults.Fail(added.Code!, added.Params);
		}

		[EndpointSummary("Renames a chat room, enables or disables it, makes it the default of its parent or sets whether it shows the matches of every room; a room is never deleted.")]
		[ProducesResponseType<RoomsResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(RoomUpdateRequest))]
		[HttpPatch("~/api/v1/admin/rooms/{id:int}")]
		public async Task<IActionResult> Update(int id, [FromBody] JsonNode? body)
		{
			(RoomUpdateRequest? request, Failure? bad) = RoomBodies.ParseUpdate(body);
			if (bad != null)
			{
				return RestResults.Fail(bad.Value);
			}

			return Answer(await m_rooms.UpdateAsync(CallerActors.Of(User), id, request!));
		}

		[EndpointSummary("Sets the order of the children of one room, or of the top level rooms when parent_id is null.")]
		[ProducesResponseType<RoomsResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(RoomReorderRequest))]
		[HttpPost("~/api/v1/admin/rooms/reorder")]
		public async Task<IActionResult> Reorder([FromBody] JsonNode? body)
		{
			(RoomReorderRequest? request, Failure? bad) = RoomBodies.ParseReorder(body);
			if (bad != null)
			{
				return RestResults.Fail(bad.Value);
			}

			return Answer(await m_rooms.ReorderAsync(CallerActors.Of(User), request!));
		}

		private static IActionResult Answer(Result<RoomsResponse> result) => result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(result.Code!, result.Params);
	}
}
