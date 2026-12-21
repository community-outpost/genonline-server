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

using System.Text.Json;
using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime
{
	public static class MatchEventActions
	{
		// The client serves at most this many local API readers at once
		internal const long MaximumLocalApiReaders = 4;

		private static readonly JsonSerializerOptions s_detailsJson = RealtimeJson.Create();

		// The stored JSON of a local_api object, or null when it is missing or out of range
		internal static string? LocalApiDetails(MatchEventLocalApi? localApi)
		{
			if (localApi == null)
			{
				return null;
			}
			long playerS = localApi.PlayerS ?? 0;
			long observerS = localApi.ObserverS ?? 0;
			long maxReaders = localApi.MaxReaders ?? 0;
			long notAllowed = localApi.NotAllowed ?? 0;
			if (playerS < 0 || observerS < 0 || notAllowed < 0 || maxReaders < 0 || maxReaders > MaximumLocalApiReaders)
			{
				return null;
			}
			SortedDictionary<string, long> uses = new SortedDictionary<string, long>(StringComparer.Ordinal);
			foreach (KeyValuePair<string, long> use in localApi.Uses ?? new Dictionary<string, long>())
			{
				if (!Permissions.IsLocalApi(use.Key) || !Permissions.IsKnown(use.Key) || use.Value < 0)
				{
					return null;
				}
				uses[use.Key] = use.Value;
			}
			MatchEventLocalApi stored = new MatchEventLocalApi { PlayerS = playerS, ObserverS = observerS, MaxReaders = maxReaders, NotAllowed = notAllowed, Uses = uses };
			return JsonSerializer.Serialize(stored, s_detailsJson);
		}

		// A field that does not belong to the type is dropped
		internal static Result<List<MatchEvent>> Validate(MatchEventsRequest request, IReadOnlyCollection<long> roster)
		{
			IReadOnlyList<MatchEventItem>? events = request.Events;
			if (events == null || events.Count == 0 || events.Count > global::Database.MatchEvents.MaximumEvents)
			{
				return Result.Invalid("events");
			}

			List<MatchEvent> rows = new List<MatchEvent>(events.Count);
			HashSet<int> seqs = new HashSet<int>();
			foreach (MatchEventItem e in events)
			{
				if (e == null)
				{
					return Result.Invalid("events");
				}
				// A seq above the cap is refused, so the unique index bounds the rows of a reporter whatever the timing of its requests
				if (e.Seq is not int seq || seq < 1 || seq > global::Database.MatchEvents.MaximumEvents || !seqs.Add(seq))
				{
					return Result.Invalid("seq");
				}
				if (e.Frame is not long frame || frame < 0 || frame > UInt32.MaxValue)
				{
					return Result.Invalid("frame");
				}

				MatchEvent row = new MatchEvent { Seq = seq, Frame = frame };
				switch (e.Type)
				{
					case MatchEventTypes.PlayerRemoved:
						if (e.SubjectUserId is not long removed || !roster.Contains(removed))
						{
							return Result.Invalid("subject_user_id");
						}
						if (e.Reason is not string reason || !MatchRemovalReasons.All.Contains(reason))
						{
							return Result.Invalid("reason");
						}
						row.Type = MatchEventTypes.PlayerRemoved;
						row.SubjectUserID = removed;
						row.Reason = reason;
						break;

					case MatchEventTypes.Vote:
						if (e.SubjectUserId is not long target || !roster.Contains(target))
						{
							return Result.Invalid("subject_user_id");
						}
						if (e.ActorUserId is not long voter || voter == target || !roster.Contains(voter))
						{
							return Result.Invalid("actor_user_id");
						}
						row.Type = MatchEventTypes.Vote;
						row.SubjectUserID = target;
						row.ActorUserID = voter;
						break;

					case MatchEventTypes.Desync:
						row.Type = MatchEventTypes.Desync;
						break;

					case MatchEventTypes.LocalApi:
						string? details = LocalApiDetails(e.LocalApi);
						if (details == null)
						{
							return Result.Invalid("local_api");
						}
						row.Type = MatchEventTypes.LocalApi;
						row.Details = details;
						break;

					default:
						return Result.Invalid("type");
				}
				rows.Add(row);
			}
			return Result.Success(rows);
		}

		public static async Task<Result<Empty>> SubmitAsync(IDbContextFactory<AppDbContext> dbFactory, Int64 me, Int64 matchID, MatchEventsRequest request)
		{
			if (matchID <= 0) return Result.Invalid("id");

			var seat = await MatchActions.FindSeatAsync(dbFactory, matchID, me);
			if (seat == null)
			{
				return Result.NotFound("match");
			}
			if (DateTime.UtcNow - (seat.Value.FinishedAt ?? seat.Value.StartedAt) > MatchActions.ResultWindow)
			{
				return Result.Fail(ErrorCodes.MatchResultClosed);
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			List<long> roster = await db.MatchPlayers.AsNoTracking().Where(p => p.MatchId == matchID && p.UserId != null).Select(p => p.UserId!.Value).ToListAsync();

			Result<List<MatchEvent>> rows = Validate(request, roster);
			if (!rows.Ok)
			{
				return new Failure(rows.Code!, rows.Params!);
			}
			if (!await global::Database.MatchEvents.Append(db, matchID, me, rows.Data!))
			{
				return Result.Invalid("events");
			}
			return Result.Success();
		}
	}
}
