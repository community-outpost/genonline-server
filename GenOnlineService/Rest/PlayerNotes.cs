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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	public sealed record PlayerNoteView
	{
		public long Id { get; init; }
		public Member Author { get; init; } = new Member();
		public string Text { get; init; } = "";
		public DateTime CreatedAt { get; init; }

		// The caller wrote it or outranks its author
		public bool CanRemove { get; init; }
	}

	public sealed record PlayerNotesResponse
	{
		public IReadOnlyList<PlayerNoteView> Notes { get; init; } = [];
	}

	public sealed record PlayerNoteRequest
	{
		public string? Text { get; init; }
	}

	public static class PlayerNoteActions
	{
		public static (string? Text, Failure? Failure) Validate(PlayerNoteRequest? request)
		{
			string text = request?.Text?.Trim() ?? String.Empty;
			if (text.Length == 0)
			{
				return (null, Result.Invalid("text"));
			}
			if (text.Length > Database.PlayerNotes.TextMaxLength)
			{
				return (null, Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = Database.PlayerNotes.TextMaxLength }));
			}
			return (text, null);
		}

		// The author removes a note, and so does staff ranked above the author, the rank rule of the moderation actions
		public static bool MayRemove(long me, int myRank, long author, int authorRank) => author == me || myRank > authorRank;
	}

	// Never shown to the player. Any staff member reads and adds, and each add and removal is audited
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class PlayerNotesController : ControllerBase
	{
		private readonly PlayerNoteService m_notes;

		public PlayerNotesController(PlayerNoteService notes)
		{
			m_notes = notes;
		}

		private static IActionResult Answer(Result<PlayerNotesResponse> result) => result.Ok ? RestResults.Ok(result.Data!) : RestResults.Fail(new Failure(result.Code!, result.Params!));

		// A note has a person as author, so a service account token is refused rather than given an id that may name a player
		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		// The attribute checks the permission, and a note always has a person as its author
		private Task<Failure?> DeniedAsync() => Task.FromResult<Failure?>(Me == null ? Result.Forbidden(Permissions.ModerationKick) : null);

		[EndpointSummary("Lists the staff notes about a player, newest first.")]
		[ProducesResponseType<PlayerNotesResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/notes")]
		public async Task<IActionResult> List(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			return Answer(await m_notes.ListAsync(userID, Me!.Value, HttpContext.RequestAborted));
		}

		[EndpointSummary("Adds a staff note about a player.")]
		[ProducesResponseType<PlayerNotesResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(PlayerNoteRequest))]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpPost("~/api/v1/admin/players/{userID:long}/notes")]
		public async Task<IActionResult> Add(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			PlayerNoteRequest? request;
			try
			{
				request = await JsonSerializer.DeserializeAsync<PlayerNoteRequest>(Request.Body, ApiResults.Json, HttpContext.RequestAborted);
			}
			catch (JsonException)
			{
				return RestResults.Invalid("body");
			}
			(string? text, Failure? invalid) = PlayerNoteActions.Validate(request);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}
			return Answer(await m_notes.AddAsync(CallerActors.Of(User), userID, Me!.Value, text!, HttpContext.RequestAborted));
		}

		[EndpointSummary("Removes a staff note about a player. The author and staff ranked above the author may.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[RequirePermission(PermissionGroups.Moderate)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/notes/{noteID:long}")]
		public async Task<IActionResult> Remove(long userID, long noteID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			return await m_notes.RemoveAsync(CallerActors.Of(User), userID, noteID, Me!.Value, HttpContext.RequestAborted) is Failure refused ? RestResults.Fail(refused) : NoContent();
		}
	}
}
