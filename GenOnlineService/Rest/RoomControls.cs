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
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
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

	public static class RoomControls
	{
		public const int MaximumSlowModeS = 3600;

		public static LiveRoomsResponse Live()
		{
			Dictionary<long, int> online = RealtimeAudience.AllSessions().Where(s => s.networkRoomID >= 0).GroupBy(s => (long)s.networkRoomID).ToDictionary(g => g.Key, g => g.Count());
			return new LiveRoomsResponse
			{
				Rooms = RoomCatalog.Rooms.Where(room => room.TargetRoomID == room.ID).Select(room => new LiveRoom
				{
					Id = room.ID,
					Name = room.Name,
					ParentId = room.ParentID,
					SlowModeS = room.SlowModeS,
					Locked = room.Locked,
					Online = online.GetValueOrDefault(room.ID)
				}).ToList()
			};
		}

		// Tombstones the room's messages of the last since_s seconds, as many single deletes would, except those of staff who
		// outrank the caller. A client holds the newest messages of the room, so those get the usual MessageDelete.
		public static async Task<Result<RoomClearResponse>> ClearAsync(IDbContextFactory<AppDbContext> dbFactory, Database.ModerationActor actor, int roomID, RoomClearRequest request)
		{
			long me = actor.UserID!.Value;
			if (StaffLobbyControls.CheckReason(request.Reason) is Failure bad)
			{
				return bad;
			}
			if (request.SinceS is not long sinceS || sinceS < 60 || sinceS > (long)Database.Chat.MessageRetention.TotalSeconds)
			{
				return Result.Invalid("since_s");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await db.ChatRooms.AnyAsync(r => r.ID == roomID))
			{
				return Result.NotFound("room");
			}
			DateTime since = DateTime.UtcNow.AddSeconds(-sinceS);
			List<long> senders = await Database.Chat.ChannelMessagesSince(db, roomID, since).Select(m => m.SenderID).Distinct().ToListAsync();
			long[] allowed = senders.Where(sender => sender == me || StaffRoles.CanModerate(me, sender)).ToArray();
			List<long> shown = await db.ChatMessages.Where(m => m.Kind == ChatMessageKinds.Channel && m.ChannelID == roomID)
				.OrderByDescending(m => m.ID).Take(RealtimeHub.HistorySize)
				.Where(m => m.CreatedAt >= since && m.DeletedAt == null && allowed.Contains(m.SenderID))
				.Select(m => m.ID).ToListAsync();

			int cleared = await Database.Chat.TombstoneChannelMessages(db, roomID, since, allowed);
			await Database.Moderation.LogAction(db, actor, ModerationActions.RoomClear, AuditTargetKinds.Room, roomID, request.Reason, new { since_s = sinceS, count = cleared });

			string channel = Database.Chat.ChannelConversationKey(roomID);
			foreach (long id in shown)
			{
				await RealtimeOut.Group(RealtimeGroups.Channel(roomID)).MessageDelete(new MessageRefEvent { ChannelId = channel, MessageId = id.ToString(CultureInfo.InvariantCulture) });
			}
			return Result.Success(new RoomClearResponse { Cleared = cleared });
		}

		// Every copy reloads the room through the catalog signal a catalog edit sends, so players hear of it as of a rename
		public static async Task<Result<Empty>> SetAsync(IDbContextFactory<AppDbContext> dbFactory, Database.ModerationActor actor, int roomID, RoomModerationRequest request)
		{
			if (request.SlowModeS is int slow && (slow < 0 || slow > MaximumSlowModeS))
			{
				return Result.Invalid("slow_mode_s");
			}
			if (request.Reason != null && request.Reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				ChatRoomRow? row = await db.ChatRooms.AsTracking().FirstOrDefaultAsync(r => r.ID == roomID);
				if (row == null)
				{
					return Result.NotFound("room");
				}
				// a session in a room with enabled children sits in one of them, so a slow mode or lock there would hold for nobody
				if (await db.ChatRooms.AnyAsync(r => r.ParentID == roomID && r.Enabled))
				{
					return Result.Invalid("id");
				}
				object before = new { slow_mode_s = row.SlowModeS, locked = row.Locked };
				row.SlowModeS = request.SlowModeS ?? row.SlowModeS;
				row.Locked = request.Locked ?? row.Locked;
				if (!db.ChangeTracker.HasChanges())
				{
					return Result.Success();
				}
				await db.SaveChangesAsync();
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.RoomModeration, AuditTargetKinds.Room, roomID, request.Reason,
					new { before, after = new { slow_mode_s = row.SlowModeS, locked = row.Locked } });
				await tx.CommitAsync();
			}

			await CatalogSignals.ChangedAsync(db, CatalogResources.Channels, DateTime.UtcNow.Ticks);
			return Result.Success();
		}
	}

	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class RoomControlsController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		public RoomControlsController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		[EndpointSummary("Lists the enabled chat rooms with their slow mode, lock and the players in each on this copy.")]
		[ProducesResponseType<LiveRoomsResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/admin/rooms/live")]
		public async Task<IActionResult> Live()
		{
			if (!await StaffAccess.IsStaffAsync(m_authorization, User))
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			return RestResults.Ok(RoomControls.Live());
		}

		[Authorize(Policy = PermissionPolicies.Prefix + Permissions.ModerationMute)]
		[EndpointSummary("Sets the slow mode or the lock of a chat room. A locked room takes messages from staff only.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpPatch("~/api/v1/admin/rooms/{id:int}/moderation")]
		public async Task<IActionResult> Moderate(int id, [FromBody] RoomModerationRequest? body)
		{
			return ApiResults.NoContent(await RoomControls.SetAsync(m_dbFactory, CallerActors.Of(User), id, body ?? new RoomModerationRequest()));
		}

		[Authorize(Policy = PermissionPolicies.Prefix + Permissions.ChatDeleteAny)]
		[EndpointSummary("Deletes the messages of a chat room from the last since_s seconds for every player. Staff who outrank the caller keep theirs.")]
		[ProducesResponseType<RoomClearResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/admin/rooms/{id:int}/clear")]
		public async Task<IActionResult> Clear(int id, [FromBody] RoomClearRequest? body)
		{
			return ApiResults.Answer(await RoomControls.ClearAsync(m_dbFactory, CallerActors.Of(User), id, body ?? new RoomClearRequest()));
		}
	}
}
