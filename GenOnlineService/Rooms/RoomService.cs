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

using GenOnlineService.Catalog;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rooms
{
	// The chat rooms this copy serves and the staff changes to them. Every change is audited and reaches every copy through the catalog signal.
	public sealed class RoomService
	{
		private readonly StaffRoleMap m_staffRoles;
		public const int MaximumSlowModeS = 3600;

		private static readonly ILogger s_log = AppLog.For(typeof(RoomService));

		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly RoomRepository m_rooms;
		private readonly ChatRepository m_chat;
		private readonly IMessageNotices m_notices;
		private readonly IBroadcastNotices m_broadcasts;
		private readonly PlayerPresence m_online;
		private readonly CatalogSignals m_signals;
		private RoomCatalogData? m_current;

		public RoomService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, RoomRepository rooms, ChatRepository chat, IMessageNotices notices, IBroadcastNotices broadcasts, PlayerPresence online, CatalogSignals signals)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_signals = signals;
			m_dbFactory = dbFactory;
			m_rooms = rooms;
			m_chat = chat;
			m_notices = notices;
			m_broadcasts = broadcasts;
			m_online = online;
		}

		internal RoomCatalogData Current => Volatile.Read(ref m_current)
			?? throw new InvalidOperationException("The room catalog has not been loaded.");

		// data/rooms.json is only the import source of the first start, nothing reads it afterwards
		public async Task SeedAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (await m_rooms.AnyAsync(db))
			{
				return;
			}

			string path = Path.Combine(CatalogStartup.DataDirectory, "rooms.json");
			List<ChatRoomRow> rows;
			try
			{
				rows = ChatRoomSeed.FromJson(await File.ReadAllTextAsync(path));
			}
			catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
			{
				throw new InvalidDataException($"Failed to load room catalog '{path}': {ex.Message}", ex);
			}
			await m_rooms.SeedAsync(db, rows);
		}

		// Every copy reloads on the catalog signal and tells only its own connections about a change
		public async Task ReloadAsync(AppDbContext db)
		{
			List<ChatRoomRow> rows = await m_rooms.AllAsync(db);
			if (RoomRules.Check(rows) is Failure failure)
			{
				s_log.LogError("The chat rooms in the database break the rule of {Field}, the catalog in memory stays", failure.Params.GetType().GetProperty("Field")?.GetValue(failure.Params));
				return;
			}

			RoomCatalogData next = RoomCatalogData.Create(rows);
			RoomCatalogData? previous = Interlocked.Exchange(ref m_current, next);
			if (previous != null && !previous.Channels().SequenceEqual(next.Channels()))
			{
				await m_broadcasts.RoomsChangedAsync(next);
			}
		}

		public async Task<RoomsResponse> ListAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return RoomsResponse.Of(await m_rooms.AllAsync(db));
		}

		public Task<Result<RoomsResponse>> CreateAsync(Database.ModerationActor actor, RoomCreateRequest request) =>
			ChangeAsync(actor, ModerationActions.RoomCreate, rows => RoomEdits.Add(rows, request.Name, (int?)request.ParentId, request.IsDefault, request.ShowAllMatches, request.Game));

		public Task<Result<RoomsResponse>> UpdateAsync(Database.ModerationActor actor, int id, RoomUpdateRequest request) =>
			ChangeAsync(actor, ModerationActions.RoomUpdate, rows => RoomEdits.Update(rows, id, request.Name, request.Enabled, request.IsDefault, request.ShowAllMatches, request.Game));

		public Task<Result<RoomsResponse>> ReorderAsync(Database.ModerationActor actor, RoomReorderRequest request) =>
			ChangeAsync(actor, ModerationActions.RoomUpdate, rows => RoomEdits.Reorder(rows, (int?)request.ParentId, request.Ids.Select(i => (int)i).ToArray()));

		private async Task<Result<RoomsResponse>> ChangeAsync(Database.ModerationActor actor, string action, Func<IReadOnlyList<ChatRoomRow>, RoomEdit> edit)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();

			try
			{
				await using var tx = await db.Database.BeginTransactionAsync();
				List<ChatRoomRow> current = await m_rooms.AllForUpdateAsync(db);
				RoomEdit result = edit(current);
				if (result.Failure != null)
				{
					return result.Failure.Value;
				}

				IReadOnlyList<(ChatRoomRow? Before, ChatRoomRow After)> changes = RoomEdits.Changes(current, result.Rows!);
				if (changes.Count > 0)
				{
					// read before the save, which writes into the same rows
					List<object> before = changes.Where(c => c.Before != null).Select(c => (object)RoomResponse.Of(c.Before!)).ToList();
					List<object> after = changes.Select(c => (object)RoomResponse.Of(c.After)).ToList();
					await m_rooms.ApplyAsync(db, current, changes);
					await m_audit.AddAuditEntry(db, actor, action, AuditTargetKinds.Room, result.ID, null, new { before, after, promoted = result.Promoted });
				}
				await tx.CommitAsync();

				if (changes.Count > 0)
				{
					await m_signals.ChangedAsync(db, CatalogResources.Channels, DateTime.UtcNow.Ticks);
				}
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another staff member added a room at the same moment
				return Result.Fail(RestCodes.Conflict);
			}

			return Result.Success(RoomsResponse.Of(await m_rooms.AllAsync(db)));
		}

		public LiveRoomsResponse Live()
		{
			IReadOnlyDictionary<long, int> online = m_online.RoomCounts();
			return new LiveRoomsResponse
			{
				Rooms = Current.Rooms.Where(room => room.TargetRoomID == room.ID).Select(room => new LiveRoom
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
		public async Task<Result<RoomClearResponse>> ClearAsync(Database.ModerationActor actor, int roomID, RoomClearRequest request)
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (!await m_rooms.ExistsAsync(db, roomID))
			{
				return Result.NotFound("room");
			}
			DateTime since = DateTime.UtcNow.AddSeconds(-sinceS);
			List<long> senders = await m_chat.ChannelSendersSince(db, roomID, since);
			long[] allowed = senders.Where(sender => sender == me || m_staffRoles.CanModerate(me, sender)).ToArray();
			List<long> shown = await m_chat.NewestChannelMessagesSince(db, roomID, RealtimeHub.HistorySize, since, allowed);

			int cleared = await m_chat.TombstoneChannelMessages(db, roomID, since, allowed);
			await m_audit.LogAction(db, actor, ModerationActions.RoomClear, AuditTargetKinds.Room, roomID, request.Reason, new { since_s = sinceS, count = cleared });

			await m_notices.DeletedInRoomAsync(roomID, shown);
			return Result.Success(new RoomClearResponse { Cleared = cleared });
		}

		// Every copy reloads the room through the catalog signal a catalog edit sends, so players hear of it as of a rename
		public async Task<Result<Empty>> ModerateAsync(Database.ModerationActor actor, int roomID, RoomModerationRequest request)
		{
			if (request.SlowModeS is int slow && (slow < 0 || slow > MaximumSlowModeS))
			{
				return Result.Invalid("slow_mode_s");
			}
			if (request.Reason != null && request.Reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				ChatRoomRow? row = await m_rooms.ForUpdateAsync(db, roomID);
				if (row == null)
				{
					return Result.NotFound("room");
				}
				// a session in a room with enabled children sits in one of them, so a slow mode or lock there would hold for nobody
				if (await m_rooms.HasEnabledChildrenAsync(db, roomID))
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
				await m_audit.AddAuditEntry(db, actor, ModerationActions.RoomModeration, AuditTargetKinds.Room, roomID, request.Reason,
					new { before, after = new { slow_mode_s = row.SlowModeS, locked = row.Locked } });
				await tx.CommitAsync();
			}

			await m_signals.ChangedAsync(db, CatalogResources.Channels, DateTime.UtcNow.Ticks);
			return Result.Success();
		}
	}

	public static class RoomWiring
	{
		public static IServiceCollection AddRooms(this IServiceCollection services) => services.AddBroadcasts().AddCatalogs()
			.AddSingleton<RoomRepository>()
			.AddSingleton<RoomService>();
	}
}
