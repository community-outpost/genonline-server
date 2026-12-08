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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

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

		public static async Task<PlayerNotesResponse> ListAsync(AppDbContext db, long userID, long me, CancellationToken cancellationToken)
		{
			List<PlayerNote> notes = await Database.PlayerNotes.List(db, userID, cancellationToken);
			HashSet<long> authors = notes.Select(n => n.AuthorID).ToHashSet();
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, authors);
			int myRank = await RoleRules.RankAsync(db, me);
			Dictionary<long, int> ranks = new();
			foreach (long author in authors)
			{
				ranks[author] = await RoleRules.RankAsync(db, author);
			}
			return new PlayerNotesResponse
			{
				Notes = notes.Select(n => new PlayerNoteView
				{
					Id = n.ID,
					Author = RealtimeMembers.Of(n.AuthorID, names),
					Text = n.Text,
					CreatedAt = DateTime.SpecifyKind(n.CreatedAt, DateTimeKind.Utc),
					CanRemove = MayRemove(me, myRank, n.AuthorID, ranks[n.AuthorID])
				}).ToArray()
			};
		}
	}

	// Lasting staff notes about a player, never shown to the player. Any staff member reads and adds, and each add and removal is audited
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class PlayerNotesController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public PlayerNotesController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// A note has a person as author, so a service account token is refused rather than given an id that may name a player
		private long? Me => RoleRules.AccountOf(CallerActors.Of(User));

		private async Task<Failure?> DeniedAsync() =>
			Me == null || !await StaffAccess.IsStaffAsync(m_authorization, User) ? Result.Forbidden(Permissions.ModerationKick) : null;

		[EndpointSummary("Lists the staff notes about a player, newest first.")]
		[ProducesResponseType<PlayerNotesResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/notes")]
		public async Task<IActionResult> List(long userID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			return RestResults.Ok(await PlayerNoteActions.ListAsync(db, userID, Me!.Value, HttpContext.RequestAborted));
		}

		[EndpointSummary("Adds a staff note about a player.")]
		[ProducesResponseType<PlayerNotesResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(PlayerNoteRequest))]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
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
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			await Database.PlayerNotes.Add(db, CallerActors.Of(User), userID, Me!.Value, text!, DateTime.UtcNow);
			return RestResults.Ok(await PlayerNoteActions.ListAsync(db, userID, Me!.Value, HttpContext.RequestAborted));
		}

		[EndpointSummary("Removes a staff note about a player. The author and staff ranked above the author may.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpDelete("~/api/v1/admin/players/{userID:long}/notes/{noteID:long}")]
		public async Task<IActionResult> Remove(long userID, long noteID)
		{
			if (await DeniedAsync() is Failure denied)
			{
				return RestResults.Fail(denied);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
			PlayerNote? note = await Database.PlayerNotes.Get(db, userID, noteID, HttpContext.RequestAborted);
			if (note == null)
			{
				return RestResults.NotFound("note");
			}
			long me = Me!.Value;
			if (!PlayerNoteActions.MayRemove(me, await RoleRules.RankAsync(db, me), note.AuthorID, await RoleRules.RankAsync(db, note.AuthorID)))
			{
				return RestResults.Fail(Result.Fail(ErrorCodes.ModerationTargetOutranks));
			}
			if (!await Database.PlayerNotes.Remove(db, CallerActors.Of(User), userID, noteID, me, DateTime.UtcNow))
			{
				return RestResults.NotFound("note");
			}
			return NoContent();
		}
	}
}
