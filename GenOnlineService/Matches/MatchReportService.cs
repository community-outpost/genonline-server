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

using System.Collections.Concurrent;
using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Contracts;
using GenOnlineService.Service;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// What a player reports about a match: the result and what the game saw happen. Who may report comes from the stored roster
	public sealed class MatchReportService(IDbContextFactory<AppDbContext> dbFactory, LobbyManager lobbies, SessionRegistry sessions, MatchRepository matches,
		MatchFileRepository files, MatchEventRepository events, MatchFileService uploads)
	{
		// Answers kept so a repeated result with the same body gets the same upload targets
		private readonly ConcurrentDictionary<(long MatchID, long UserID), (string Body, MatchResultResponse Answer, DateTime At)> m_answers = new();

		private async Task<(int Slot, DateTime StartedAt, DateTime? FinishedAt)?> SeatOf(long matchID, long me)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await matches.FindSeat(db, matchID, me);
		}

		// Only a player of the match reports for it, the result is stored again on every call with a new body
		public async Task<Result<MatchResultResponse>> SubmitResultAsync(Int64 me, Int64 matchIDValue, MatchResultRequest request)
		{
			if (matchIDValue <= 0) return Result.Invalid("id");
			if (request.DurationS < 0) return Result.Invalid("duration_s");
			if (request.Stats == null) return Result.Invalid("stats");

			UInt64 matchID = (UInt64)matchIDValue;
			string body = JsonSerializer.Serialize(request, ApiResults.Json);
			(long, long) key = (matchIDValue, me);
			if (m_answers.TryGetValue(key, out var kept) && kept.Body == body && MatchActions.KeptAnswerUsable(kept.Answer, kept.At, DateTime.UtcNow))
			{
				return Result.Success(kept.Answer);
			}

			// Eligibility comes from the stored roster, so a retry after the realtime connection closed still counts
			var seat = await SeatOf(matchIDValue, me);
			if (seat == null)
			{
				return Result.NotFound("match");
			}
			if (DateTime.UtcNow - (seat.Value.FinishedAt ?? seat.Value.StartedAt) > MatchActions.ResultWindow)
			{
				return Result.Fail(ErrorCodes.MatchResultClosed);
			}
			int slotIndexInLobby = seat.Value.Slot;

			// The upload folder date follows the lobby creation time like the other uploads of the match, the match start when the lobby is gone
			Lobby? outcomeLobby = lobbies.GetLobbies().FirstOrDefault(lobby => lobby.MatchID == matchID);
			DateTime lobbyCreationTime = outcomeLobby?.TimeCreated ?? seat.Value.StartedAt;
			if (outcomeLobby == null)
			{
				foreach (UserSession session in sessions.GetAllDataFromUser(me))
				{
					if (session.WasPlayerInMatch(matchID, out _, out _, out DateTime createdAt))
					{
						lobbyCreationTime = createdAt;
						break;
					}
				}
			}

			// The lobby outlives a disconnected player's session, so the report is kept there for the winner decision
			outcomeLobby?.RecordPlayerOutcome(me, request.Won);

			bool loadScreenUploaded;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				loadScreenUploaded = await files.IsLoadScreenUploaded(db, matchIDValue, slotIndexInLobby);
			}
			if (!loadScreenUploaded)
			{
				loadScreenUploaded = await uploads.VerifyLoadScreenAsync(S3CredentialManager.Store, matchIDValue, slotIndexInLobby, DateTime.UtcNow);
			}

			DateTime? urlExpiry = S3CredentialManager.UrlExpiry();
			MatchResultResponse answer = await MatchActions.BuildAnswerAsync(
				(fileType, screenshotType) => S3CredentialManager.GetUploadTarget(fileType, screenshotType, matchID, me, slotIndexInLobby, lobbyCreationTime),
				MatchActions.WantsStatsURL(GenOnlineService.Flags.FlagCatalog.Get(MatchActions.StatsUploadFlag, true), request),
				GenOnlineService.Flags.FlagCatalog.Get(MatchActions.ReplayUploadFlag, true),
				urlExpiry,
				!loadScreenUploaded);

			MatchStats stats = request.Stats;
			bool outcomeChanged;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				outcomeChanged = await matches.CommitPlayerOutcome(db, slotIndexInLobby, matchID, request.Side,
					stats.BuildingsBuilt, stats.BuildingsKilled, stats.BuildingsLost, stats.UnitsBuilt, stats.UnitsKilled, stats.UnitsLost,
					(int)Math.Clamp(stats.TotalMoney, Int32.MinValue, Int32.MaxValue), request.Won, request.Desynced, (UInt32)request.DurationS);
			}
			// After the commit, so the published entry already holds this player's result and stats
			if (outcomeLobby != null)
			{
				outcomeLobby.MarkOutcomeSaved(me);
				await lobbies.FinalizeIfEveryPlayerReported(outcomeLobby, matchID);
			}

			// A resend of the same outcome is not counted again
			if (outcomeChanged)
			{
				GenOnlineService.Rules.RuleRunner.Raise(GenOnlineService.Rules.RuleEvent.Of(GenOnlineService.Rules.RuleTriggers.MatchResult, me, null,
					(GenOnlineService.Rules.RuleEventFields.MatchId, matchIDValue), (GenOnlineService.Rules.RuleEventFields.Won, request.Won),
					(GenOnlineService.Rules.RuleEventFields.Desynced, request.Desynced), (GenOnlineService.Rules.RuleEventFields.DurationS, (long)request.DurationS)));
			}

			DateTime now = DateTime.UtcNow;
			foreach (KeyValuePair<(long MatchID, long UserID), (string Body, MatchResultResponse Answer, DateTime At)> old in m_answers)
			{
				if (now - old.Value.At >= MatchActions.AnswerLifetime)
				{
					m_answers.TryRemove(old);
				}
			}
			m_answers[key] = (body, answer, now);
			return Result.Success(answer);
		}

		public async Task<Result<Empty>> SubmitEventsAsync(Int64 me, Int64 matchID, MatchEventsRequest request)
		{
			if (matchID <= 0) return Result.Invalid("id");

			var seat = await SeatOf(matchID, me);
			if (seat == null)
			{
				return Result.NotFound("match");
			}
			if (DateTime.UtcNow - (seat.Value.FinishedAt ?? seat.Value.StartedAt) > MatchActions.ResultWindow)
			{
				return Result.Fail(ErrorCodes.MatchResultClosed);
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			List<long> roster = await matches.GetRoster(db, matchID);

			Result<List<MatchEvent>> rows = MatchEventActions.Validate(request, roster);
			if (!rows.Ok)
			{
				return new Failure(rows.Code!, rows.Params!);
			}
			if (!await events.Append(db, matchID, me, rows.Data!))
			{
				return Result.Invalid("events");
			}
			return Result.Success();
		}
	}
}
