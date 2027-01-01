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

using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace GenOnlineService.Api
{

	public sealed class ProfileController : ApiControllerBase
	{
		private readonly PlayerNames m_names;
		private readonly MatchReportService m_reports;
		private readonly GenOnlineService.Service.MatchFileService m_matchFiles;
		private readonly MatchChat m_matchChat;
		private readonly FeedbackService m_feedback;
		private readonly GenOnlineService.Playlists.PlaylistCatalog m_playlists;

		public ProfileController(MatchReportService reports, GenOnlineService.Service.MatchFileService matchFiles, IAuthorizationService authorization, PlayerNames names, MatchChat matchChat, FeedbackService feedback, GenOnlineService.Playlists.PlaylistCatalog playlists) : base(authorization)
		{
			m_playlists = playlists;
			m_feedback = feedback;
			m_names = names;
			m_reports = reports;
			m_matchFiles = matchFiles;
			m_matchChat = matchChat;
		}

		[EndpointSummary("Changes the display name of the caller.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(UpdateMeRequest))]
		[HttpPatch("~/api/v1/me")]
		public async Task<IActionResult> UpdateMe()
		{
			(UpdateMeRequest? body, Failure? malformed) = await ReadBodyAsync<UpdateMeRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await m_names.RenameSelfAsync(Me, body?.Name));
		}

		[EndpointSummary("Submits the result of the caller in a match.")]
		[ProducesResponseType<MatchResultResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(MatchResultRequest))]
		[HttpPut("~/api/v1/matches/{matchID:long}/results/me")]
		public async Task<IActionResult> SubmitResult(long matchID)
		{
			(MatchResultRequest? body, Failure? malformed) = await ReadBodyAsync<MatchResultRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.Answer(await m_reports.SubmitResultAsync(Me, matchID, body ?? new MatchResultRequest()));
		}

		[EndpointSummary("Mirrors one line of the in-game chat of a match the caller plays in.")]
		[ProducesResponseType<SendMatchChatResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(SendMatchChatRequest))]
		[HttpPost("~/api/v1/matches/{matchID:long}/chat")]
		public async Task<IActionResult> SendMatchChat(long matchID)
		{
			(SendMatchChatRequest? body, Failure? malformed) = await ReadBodyAsync<SendMatchChatRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.Answer(await m_matchChat.SendAsync(Me, matchID, body ?? new SendMatchChatRequest()));
		}

		// A description of 2000 characters with its context fits in about 8 KB, larger bodies are refused before parsing
		[EndpointSummary("Takes a bug report, balance note, feature request or other feedback from the feedback screen of the game.")]
		[ProducesResponseType<FeedbackResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(FeedbackRequest))]
		[HttpPost("~/api/v1/feedback")]
		[RequestSizeLimit(16384)]
		public async Task<IActionResult> SendFeedback()
		{
			(FeedbackRequest? body, Failure? malformed) = await ReadBodyAsync<FeedbackRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.Answer(await m_feedback.SubmitAsync(Me, body ?? new FeedbackRequest()));
		}

		// 128 events fit in about 16 KB, larger bodies are refused before parsing
		[EndpointSummary("Reports what the caller saw happen in a match it plays in: removals, disconnect votes and a desync.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(MatchEventsRequest))]
		[HttpPost("~/api/v1/matches/{matchID:long}/events")]
		[RequestSizeLimit(32768)]
		public async Task<IActionResult> ReportEvents(long matchID)
		{
			(MatchEventsRequest? body, Failure? malformed) = await ReadBodyAsync<MatchEventsRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.NoContent(await m_reports.SubmitEventsAsync(Me, matchID, body ?? new MatchEventsRequest()));
		}

		// A repeated report changes nothing, and only the storage can make a file uploaded
		[EndpointSummary("Reports how the upload of one match file of the caller ended.")]
		[ProducesResponseType<GenOnlineService.Service.MatchFileReportResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(GenOnlineService.Service.MatchFileReportRequest))]
		[HttpPost("~/api/v1/matches/{matchID:long}/files/me/report")]
		public async Task<IActionResult> ReportFile(long matchID)
		{
			(GenOnlineService.Service.MatchFileReportRequest? body, Failure? malformed) = await ReadBodyAsync<GenOnlineService.Service.MatchFileReportRequest>();
			if (malformed != null)
			{
				return ApiResults.Fail(malformed.Value);
			}
			return ApiResults.Answer(await m_matchFiles.ReportAsync(S3CredentialManager.Store, Me, matchID, body ?? new GenOnlineService.Service.MatchFileReportRequest(), DateTime.UtcNow));
		}

		[EndpointSummary("Lists the matchmaking playlists; If-None-Match with the ETag answers 304.")]
		[ProducesResponseType<PlaylistsResponse>(StatusCodes.Status200OK)]
		[ProducesResponseType(StatusCodes.Status304NotModified)]
		[HttpGet("~/api/v1/matchmaking/playlists")]
		public IActionResult GetPlaylists()
		{
			byte[] body = JsonSerializer.SerializeToUtf8Bytes(MatchActions.Playlists(m_playlists.Current), ApiResults.Json);
			string etag = "\"" + Convert.ToHexString(SHA256.HashData(body), 0, 16).ToLowerInvariant() + "\"";
			Response.Headers[HeaderNames.ETag] = etag;
			Response.Headers[HeaderNames.CacheControl] = "no-cache";

			if (Request.Headers.IfNoneMatch.Any(value => value != null && value.Split(',').Any(tag => tag.Trim() == etag || tag.Trim() == "*")))
			{
				return StatusCode(StatusCodes.Status304NotModified);
			}
			return File(body, "application/json");
		}
	}
}
