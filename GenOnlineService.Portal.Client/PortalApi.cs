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

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace GenOnlineService.Portal.Client
{
	public readonly record struct PortalOutcome(bool Ok, string? Error)
	{
		public static readonly PortalOutcome Success = new PortalOutcome(true, null);
	}

	public readonly record struct PortalAnswer<T>(T? Value, string? Error) where T : class
	{
		public bool Ok => Error == null && Value != null;
	}

	// A refused client change names the field and carries the sentence of the shared checks
	public readonly record struct PortalClientOutcome<T>(T? Value, string? Error, string? Message) where T : class
	{
		public bool Ok => Error == null && Value != null;

		public string Text => Message ?? PortalText.Error(Error);
	}

	public sealed record PortalMotdImage(string Id, int Width, int Height);

	public readonly record struct PortalFlagOutcome<T>(T? Value, string? Error, string? Field) where T : class
	{
		public bool Ok => Error == null && Value != null;
	}

	// Calls /api/v1 with the sign-in cookie; the session and antiforgery token come from the host page's <meta> tags
	public sealed class PortalApi
	{
		private const string SessionMeta = "go-portal-session";
		private const string CsrfHeaderMeta = "csrf-header";
		private const string CsrfTokenMeta = "csrf-token";

		// /api/v1 pages hold at most this many rows
		private const int MaximumPerPage = 100;

		private readonly HttpClient m_http;
		private readonly NavigationManager m_navigation;
		private readonly IJSRuntime m_js;
		private PortalSessionInfo? m_session;

		public PortalApi(HttpClient http, NavigationManager navigation, IJSRuntime js)
		{
			m_http = http;
			m_navigation = navigation;
			m_js = js;
		}

		public PortalSessionInfo? Session => m_session;

		public event Action? SessionChanged;

		// Null when the page carries no session, the browser then leaves for the sign-in page
		public async Task<PortalSessionInfo?> LoadSessionAsync()
		{
			if (m_session != null)
			{
				return m_session;
			}

			string? json = await MetaAsync(SessionMeta);
			PortalSessionInfo? session = String.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PortalSessionInfo>(json, PortalJson.Options);
			if (session == null)
			{
				SignIn();
				return null;
			}

			m_session = session with { CsrfHeader = await MetaAsync(CsrfHeaderMeta) ?? "", CsrfToken = await MetaAsync(CsrfTokenMeta) ?? "" };
			SessionChanged?.Invoke();
			return m_session;
		}

		public Task<PortalAnswer<PortalOverview>> GetOverviewAsync(CancellationToken cancellationToken = default) => GetAsync<PortalOverview>(PortalRoutes.Overview, cancellationToken);

		public async Task<PortalAnswer<PortalCaseList>> ListCasesAsync(IReadOnlyCollection<string>? kinds, string claimed, int start, int count, CancellationToken cancellationToken = default, string escalated = "all")
		{
			string kind = kinds == null || kinds.Count == 0 ? "" : "&kind=" + Uri.EscapeDataString(String.Join(",", kinds));
			(PortalAnswer<PortalCaseList> answer, int total) = await GetPageAsync<PortalCaseList>($"{PortalRoutes.Cases}?claimed={Uri.EscapeDataString(claimed)}&escalated={Uri.EscapeDataString(escalated)}{kind}&{PageOf(start, count)}", cancellationToken);
			return answer.Value == null ? answer : answer with { Value = answer.Value with { Total = total } };
		}

		// The host writes an audit row for both reads, they show chat and anti-cheat evidence
		public Task<PortalAnswer<PortalCase>> GetWaitingCaseAsync(long userID) => GetAsync<PortalCase>($"{PortalRoutes.AdminPlayers}/{userID}/case");

		public Task<PortalAnswer<PortalReporterScoreResponse>> GetReporterScoreAsync(long userID) => GetAsync<PortalReporterScoreResponse>($"{PortalRoutes.AdminPlayers}/{userID}/reporter_score");

		public Task<PortalAnswer<PortalCase>> GetDecidedCaseAsync(long caseID) => GetAsync<PortalCase>($"{PortalRoutes.Cases}/{caseID}");

		// takeOver with a note replaces a live claim of another staff member, who gets a notice with the note
		public Task<PortalAnswer<PortalCaseSummary>> ClaimCaseAsync(long userID, bool takeOver = false, string? note = null) =>
			SendForAsync<PortalCaseSummary>(HttpMethod.Put, $"{PortalRoutes.AdminPlayers}/{userID}/case/claim", new { take_over = takeOver, note });

		public Task<PortalAnswer<PortalCaseSummary>> EscalateCaseAsync(long userID, string note) =>
			SendForAsync<PortalCaseSummary>(HttpMethod.Post, $"{PortalRoutes.AdminPlayers}/{userID}/case/escalate", new { note });

		public Task<PortalAnswer<PortalCaseSummary>> ReturnCaseAsync(long userID, string note) =>
			SendForAsync<PortalCaseSummary>(HttpMethod.Delete, $"{PortalRoutes.AdminPlayers}/{userID}/case/escalate", new { note });

		public Task<PortalAnswer<PortalStaffNotices>> GetNoticesAsync() => GetAsync<PortalStaffNotices>(PortalRoutes.Notices);

		public Task<PortalOutcome> MarkNoticesSeenAsync() => SendAsync(HttpMethod.Post, $"{PortalRoutes.Notices}/seen", new { });

		// A null value without an error means nothing is left in the queue
		public async Task<PortalAnswer<PortalClaimedCase>> ClaimNextCaseAsync(string? kind, string claimed)
		{
			string query = "?claimed=" + Uri.EscapeDataString(claimed) + (String.IsNullOrEmpty(kind) ? "" : "&kind=" + Uri.EscapeDataString(kind));
			(HttpResponseMessage? response, string? error) = await SendCoreAsync(HttpMethod.Post, $"{PortalRoutes.Cases}/claim-next{query}", new { });
			using (response)
			{
				if (error != null || response!.StatusCode == HttpStatusCode.NoContent)
				{
					return new PortalAnswer<PortalClaimedCase>(null, error);
				}
				return new PortalAnswer<PortalClaimedCase>(await response.Content.ReadFromJsonAsync<PortalClaimedCase>(PortalJson.Options), null);
			}
		}

		public Task<PortalAnswer<PortalPlayerNotes>> GetPlayerNotesAsync(long userID) => GetAsync<PortalPlayerNotes>($"{PortalRoutes.AdminPlayers}/{userID}/notes");

		public Task<PortalAnswer<PortalPlayerNotes>> AddPlayerNoteAsync(long userID, string text) => SendForAsync<PortalPlayerNotes>(HttpMethod.Post, $"{PortalRoutes.AdminPlayers}/{userID}/notes", new { text });

		public Task<PortalOutcome> RemovePlayerNoteAsync(long userID, long noteID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.AdminPlayers}/{userID}/notes/{noteID}", new { });

		public Task<PortalAnswer<PortalWatchlist>> GetWatchlistAsync() => GetAsync<PortalWatchlist>(PortalRoutes.Watchlist);

		public Task<PortalAnswer<PortalWatchFeed>> GetWatchFeedAsync(DateTime? before) =>
			GetAsync<PortalWatchFeed>(before is DateTime at ? $"{PortalRoutes.Watchlist}/feed?before={Uri.EscapeDataString(at.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}" : $"{PortalRoutes.Watchlist}/feed");

		public Task<PortalAnswer<PortalWatch>> GetWatchAsync(long userID) => GetAsync<PortalWatch>($"{PortalRoutes.AdminPlayers}/{userID}/watch");

		public Task<PortalOutcome> WatchAsync(long userID, string reason) => SendAsync(HttpMethod.Put, $"{PortalRoutes.AdminPlayers}/{userID}/watch", new { reason });

		public Task<PortalOutcome> UnwatchAsync(long userID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.AdminPlayers}/{userID}/watch", new { });

		public Task<PortalOutcome> ReleaseCaseAsync(long userID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.AdminPlayers}/{userID}/case/claim", new { });

		public Task<PortalAnswer<PortalCaseClosed>> CloseCaseAsync(long userID, PortalCloseCase request) => SendForAsync<PortalCaseClosed>(HttpMethod.Post, $"{PortalRoutes.AdminPlayers}/{userID}/case/close", request);

		// A multipart upload of one video or screenshot; a refusal brings a sentence as the error, such as that the file is too large
		public async Task<PortalAnswer<PortalCaseMedia>> UploadCaseMediaAsync(long userID, PortalCaseMediaUpload upload, Stream file, string fileName, string? contentType)
		{
			PortalSessionInfo? session = await LoadSessionAsync();
			if (session == null)
			{
				return new PortalAnswer<PortalCaseMedia>(null, "unauthorized");
			}

			using var form = new MultipartFormDataContent();
			if (upload.SignalKind != null && upload.SignalId is long signalID)
			{
				form.Add(new StringContent(upload.SignalKind), "signal_kind");
				form.Add(new StringContent(signalID.ToString(CultureInfo.InvariantCulture)), "signal_id");
			}
			form.Add(new StringContent(upload.Kind), "kind");
			if (!String.IsNullOrWhiteSpace(upload.Caption))
			{
				form.Add(new StringContent(upload.Caption), "caption");
			}
			if (upload.MatchId is long matchID)
			{
				form.Add(new StringContent(matchID.ToString(CultureInfo.InvariantCulture)), "match_id");
			}
			if (upload.AtS is double at)
			{
				form.Add(new StringContent(at.ToString(CultureInfo.InvariantCulture)), "at_s");
			}
			var content = new StreamContent(file);
			content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(String.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
			form.Add(content, "file", String.IsNullOrEmpty(fileName) ? "upload" : fileName);

			// without a signal the media belongs to the player only
			using var request = new HttpRequestMessage(HttpMethod.Post, $"{PortalRoutes.AdminPlayers}/{userID}/{(upload.SignalKind == null ? "media" : "case/media")}") { Content = form };
			request.Headers.Add(session.CsrfHeader, session.CsrfToken);
			using HttpResponseMessage response = await m_http.SendAsync(request);
			if (response.IsSuccessStatusCode)
			{
				return new PortalAnswer<PortalCaseMedia>(await response.Content.ReadFromJsonAsync<PortalCaseMedia>(PortalJson.Options), null);
			}
			if (response.StatusCode == HttpStatusCode.Unauthorized)
			{
				SignIn();
				return new PortalAnswer<PortalCaseMedia>(null, "unauthorized");
			}
			return new PortalAnswer<PortalCaseMedia>(null, PortalCaseMediaText.UploadError(await FailureOfAsync(response), upload.Kind));
		}

		public Task<PortalAnswer<PortalPlayerSignals>> GetPlayerSignalsAsync(long userID) => GetAsync<PortalPlayerSignals>($"{PortalRoutes.AdminPlayers}/{userID}/media/signals");

		public Task<PortalAnswer<PortalCaseMedia>> LinkCaseMediaAsync(long mediaID, string signalKind, long signalID) =>
			SendForAsync<PortalCaseMedia>(HttpMethod.Post, $"api/v1/admin/case-media/{mediaID}/link", new { SignalKind = signalKind, SignalId = signalID });

		// Every video or screenshot ever added to the player's signals, newest first; closing a case or lifting a sanction keeps them
		public Task<PortalAnswer<PortalPage<PortalPlayerMediaItem>>> GetPlayerMediaAsync(long userID, string kind, int start, int count, CancellationToken cancellationToken = default) =>
			GetListAsync<PortalPlayerMediaList, PortalPlayerMediaItem>($"{PortalRoutes.AdminPlayers}/{userID}/media?kind={Uri.EscapeDataString(kind)}", start, count, list => list.Media, cancellationToken);

		public Task<PortalOutcome> RemoveCaseMediaAsync(long mediaID) => SendAsync(HttpMethod.Delete, $"api/v1/admin/case-media/{mediaID}", new { });

		// oldest first, the host does not count appeals and reports a next page instead
		public Task<PortalAnswer<PortalPage<PortalAppeal>>> ListAppealsAsync(string status, int start, int count, CancellationToken cancellationToken = default) =>
			GetListAsync<PortalAppealList, PortalAppeal>($"{PortalRoutes.Appeals}?status={Uri.EscapeDataString(status)}", start, count, list => list.Appeals, cancellationToken);

		public Task<PortalAnswer<PortalModeratorStats>> GetModeratorStatsAsync(string? from, string? to) =>
			GetAsync<PortalModeratorStats>(PortalRoutes.ModeratorStats + "?" + String.Join("&", new[] { ("from", from), ("to", to) }.Where(p => !String.IsNullOrEmpty(p.Item2)).Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2!))));

		public Task<PortalAnswer<PortalAppeal>> GetAppealAsync(long appealID) => GetAsync<PortalAppeal>($"{PortalRoutes.Appeals}/{appealID}");

		public Task<PortalAnswer<PortalPage<PortalFeedbackReport>>> ListFeedbackAsync(PortalFeedbackQuery query, int start, int count, CancellationToken cancellationToken = default)
		{
			string arguments = query.ToQuery();
			return GetListAsync<PortalFeedbackReports, PortalFeedbackReport>(PortalRoutes.FeedbackReports + (arguments.Length > 0 ? "?" + arguments : ""), start, count, list => list.Reports, cancellationToken);
		}

		public Task<PortalAnswer<PortalFeedbackReport>> GetFeedbackReportAsync(long reportID) => GetAsync<PortalFeedbackReport>($"{PortalRoutes.FeedbackReports}/{reportID}");

		public Task<PortalOutcome> SetFeedbackStatusAsync(long reportID, string status) => SendAsync(HttpMethod.Put, $"{PortalRoutes.FeedbackReports}/{reportID}/status", new { status });

		public Task<PortalAnswer<PortalFeedbackVersions>> GetFeedbackVersionsAsync() => GetAsync<PortalFeedbackVersions>($"{PortalRoutes.FeedbackReports}/client_versions");

		public Task<PortalOutcome> DecideAppealAsync(long appealID, string decision, string reason, DateTime? expiresAt, bool removeHardware = false)
		{
			return SendAsync(HttpMethod.Post, $"{PortalRoutes.Appeals}/{appealID}/decision", new PortalAppealDecision { Decision = decision, Reason = reason, ExpiresAt = expiresAt, RemoveHardware = removeHardware ? true : null });
		}

		public async Task<PortalAnswer<PortalPlayerPage>> SearchPlayersAsync(string search, int start, int count, CancellationToken cancellationToken)
		{
			(PortalAnswer<PortalPlayerPage> answer, int total) = await GetPageAsync<PortalPlayerPage>($"{PortalRoutes.PlayerSearch}?query={Uri.EscapeDataString(search)}&{PageOf(start, count)}", cancellationToken);
			return answer.Value == null ? answer : answer with { Value = answer.Value with { Total = total } };
		}

		// The top bar: account id, match id and names that start with the term, in one call
		public Task<PortalAnswer<PortalLookup>> LookupAsync(string term, CancellationToken cancellationToken) =>
			GetAsync<PortalLookup>($"{PortalRoutes.Lookup}?query={Uri.EscapeDataString(term)}", cancellationToken);

		public async Task<PortalAnswer<PortalPlayerPage>> ListPlayersAsync(PortalPlayerQuery query, int start, int count, CancellationToken cancellationToken)
		{
			string arguments = query.ToApiQuery();
			(PortalAnswer<PortalPlayerPage> answer, int total) = await GetPageAsync<PortalPlayerPage>($"{PortalRoutes.PlayerSearch}?{arguments}{(arguments.Length > 0 ? "&" : "")}{PageOf(start, count)}", cancellationToken);
			return answer.Value == null ? answer : answer with { Value = answer.Value with { Total = total } };
		}

		// Past 10,000 accounts the host does not count, so Total is null there and HasNext tells whether another page follows
		public Task<PortalAnswer<PortalPage<PortalPlayerRow>>> ListPlayerRowsAsync(PortalPlayerQuery query, int start, int count, CancellationToken cancellationToken)
		{
			string arguments = query.ToApiQuery();
			return GetListAsync<PortalPlayerPage, PortalPlayerRow>(PortalRoutes.PlayerSearch + (arguments.Length > 0 ? "?" + arguments : ""), start, count, list => list.Players, cancellationToken);
		}

		// The public board route, so the host counts every row and Total is set
		public Task<PortalAnswer<PortalPage<PortalLeaderboardEntry>>> ListLeaderboardAsync(string game, string period, string? start, int from, int count, CancellationToken cancellationToken) =>
			GetListAsync<PortalLeaderboard, PortalLeaderboardEntry>(PortalRoutes.LeaderboardQuery(game, period, start), from, count, list => list.Entries, cancellationToken);

		public Task<PortalAnswer<PortalPlayer>> GetPlayerAsync(long userID) => GetAsync<PortalPlayer>($"{PortalRoutes.Players}/{userID}/staff_view");

		// The host writes an audit row for this read, and with raw a device_reveal row on every call
		public Task<PortalAnswer<PortalInspection>> GetInspectionAsync(long userID, bool raw = false) => GetAsync<PortalInspection>($"{PortalRoutes.Players}/{userID}/inspection{(raw ? "?raw=true" : "")}");

		public Task<PortalAnswer<PortalMatch>> GetMatchAsync(long matchID) => GetAsync<PortalMatch>($"{PortalRoutes.Matches}/{matchID}");

		public Task<PortalAnswer<PortalRealtime>> GetRealtimeAsync(CancellationToken cancellationToken = default) => GetAsync<PortalRealtime>(PortalRoutes.StaffRealtime, cancellationToken);

		public Task<PortalAnswer<PortalLobbyList>> GetLobbiesAsync(CancellationToken cancellationToken = default) => GetAsync<PortalLobbyList>(PortalRoutes.StaffLobbies, cancellationToken);

		// The host writes an audit row for these reads, once an hour per staff member and player or lobby
		public Task<PortalAnswer<PortalPage<PortalConnectionReport>>> GetPlayerConnectionsAsync(long userID, int start, int count, CancellationToken cancellationToken) =>
			GetListAsync<PortalConnectionReports, PortalConnectionReport>($"{PortalRoutes.Players}/{userID}/connection_reports", start, count, list => list.Reports, cancellationToken);

		public Task<PortalAnswer<PortalPage<PortalConnectionReport>>> GetLobbyConnectionsAsync(long lobbyID, int start, int count, CancellationToken cancellationToken) =>
			GetListAsync<PortalConnectionReports, PortalConnectionReport>($"{PortalRoutes.Lobbies}/{lobbyID}/connection_reports", start, count, list => list.Reports, cancellationToken);

		// the host audits each search; raw (with a key only) reveals the value the client sent and writes a device_reveal row
		public async Task<PortalAnswer<PortalInvestigation>> InvestigateAsync(string kind, string? value, string? key, int page, int perPage, CancellationToken cancellationToken = default, bool raw = false)
		{
			string what = key != null ? "key=" + Uri.EscapeDataString(key) + (raw ? "&raw=true" : "") : "value=" + Uri.EscapeDataString(value ?? "");
			using HttpResponseMessage response = await m_http.GetAsync($"{PortalRoutes.StaffInvestigate}?kind={Uri.EscapeDataString(kind)}&{what}&page={Math.Max(page, 1)}&per_page={Math.Clamp(perPage, 1, MaximumPerPage)}", cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				if (response.StatusCode == HttpStatusCode.Unauthorized)
				{
					SignIn();
					return new PortalAnswer<PortalInvestigation>(null, "unauthorized");
				}
				return new PortalAnswer<PortalInvestigation>(null, await ErrorOfAsync(response));
			}

			PortalInvestigation? found = await response.Content.ReadFromJsonAsync<PortalInvestigation>(PortalJson.Options, cancellationToken);
			bool hasNext = response.Headers.TryGetValues("X-Next-Page", out IEnumerable<string>? next) && !String.IsNullOrEmpty(next.FirstOrDefault());
			return new PortalAnswer<PortalInvestigation>(found == null ? null : found with { HasNext = hasNext }, null);
		}

		// The match list, newest first; past 10,000 rows the host does not count, the page then only knows whether one follows
		public async Task<PortalAnswer<PortalMatchPage>> ListMatchesAsync(PortalMatchQuery query, int start, int count, CancellationToken cancellationToken)
		{
			string arguments = query.ToApiQuery();
			using HttpResponseMessage response = await m_http.GetAsync($"{PortalRoutes.MatchSearch}?{arguments}{(arguments.Length > 0 ? "&" : "")}{PageOf(start, count)}", cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				if (response.StatusCode == HttpStatusCode.Unauthorized)
				{
					SignIn();
					return new PortalAnswer<PortalMatchPage>(null, "unauthorized");
				}
				return new PortalAnswer<PortalMatchPage>(null, await ErrorOfAsync(response));
			}

			PortalMatchPage? page = await response.Content.ReadFromJsonAsync<PortalMatchPage>(PortalJson.Options, cancellationToken);
			int? total = response.Headers.TryGetValues("X-Total", out IEnumerable<string>? totals) && int.TryParse(totals.FirstOrDefault(), out int value) ? value : null;
			bool hasNext = response.Headers.TryGetValues("X-Next-Page", out IEnumerable<string>? next) && !String.IsNullOrEmpty(next.FirstOrDefault());
			return new PortalAnswer<PortalMatchPage>(page == null ? null : page with { Total = total, HasNext = hasNext }, null);
		}

		public Task<PortalOutcome> CreateSanctionAsync(long userID, string type, long? durationS, string? reason, long? offenceID = null, int? suggested = null, long? roomID = null, Layout.SanctionDecision.BanTargets? targets = null)
		{
			return SendAsync(HttpMethod.Post, $"{PortalRoutes.Players}/{userID}/sanctions", new PortalSanctionRequest { Type = type, DurationS = durationS, Reason = reason, OffenceId = offenceID, Suggested = suggested, RoomId = roomID,
				Devices = targets?.DeviceKeys, BlockedAddresses = targets?.BlockedAddresses, AddressBlockS = targets?.AddressBlockS });
		}

		public Task<PortalAnswer<PortalLinkedSanctions>> CreateLinkedSanctionsAsync(long userID, PortalLinkedSanctionsRequest request) =>
			SendForAsync<PortalLinkedSanctions>(HttpMethod.Post, $"{PortalRoutes.Players}/{userID}/sanctions/linked", request);

		public Task<PortalOutcome> KickFromLobbyAsync(long lobbyID, long userID, string reason) =>
			SendAsync(HttpMethod.Post, $"{PortalRoutes.StaffLobbies}/{lobbyID}/kick", new PortalLobbyKick { UserId = userID, Reason = reason });

		public Task<PortalOutcome> CloseLobbyAsync(long lobbyID, string reason) =>
			SendAsync(HttpMethod.Post, $"{PortalRoutes.StaffLobbies}/{lobbyID}/close", new PortalReasonRequest { Reason = reason });

		public Task<PortalAnswer<PortalLiveRooms>> GetLiveRoomsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalLiveRooms>($"{PortalRoutes.Rooms}/live", cancellationToken);

		public Task<PortalOutcome> ModerateRoomAsync(long roomID, PortalRoomModeration change) =>
			SendAsync(HttpMethod.Patch, $"{PortalRoutes.Rooms}/{roomID}/moderation", change);

		public Task<PortalAnswer<PortalRoomCleared>> ClearRoomAsync(long roomID, long sinceS, string reason) =>
			SendForAsync<PortalRoomCleared>(HttpMethod.Post, $"{PortalRoutes.Rooms}/{roomID}/clear", new PortalRoomClear { SinceS = sinceS, Reason = reason });

		public Task<PortalAnswer<PortalOffenceList>> ListOffencesAsync() => GetAsync<PortalOffenceList>(PortalRoutes.Offences);

		public Task<PortalAnswer<PortalOffenceSuggestion>> SuggestOffenceAsync(long userID, long offenceID) =>
			GetAsync<PortalOffenceSuggestion>($"{PortalRoutes.Players}/{userID}/offences/{offenceID}/suggestion");

		public Task<PortalAnswer<PortalOffenceList>> AddOffenceAsync(PortalOffenceRequest offence) =>
			SendForAsync<PortalOffenceList>(HttpMethod.Post, PortalRoutes.Offences, offence);

		public Task<PortalAnswer<PortalOffenceList>> UpdateOffenceAsync(long id, PortalOffenceRequest offence) =>
			SendForAsync<PortalOffenceList>(HttpMethod.Put, $"{PortalRoutes.Offences}/{id}", offence);

		public Task<PortalAnswer<PortalOffenceList>> ReorderOffencesAsync(IReadOnlyList<long> ids) =>
			SendForAsync<PortalOffenceList>(HttpMethod.Post, $"{PortalRoutes.Offences}/reorder", new { ids });

		public Task<PortalAnswer<PortalOffenceList>> DeleteOffenceAsync(long id) =>
			SendForAsync<PortalOffenceList>(HttpMethod.Delete, $"{PortalRoutes.Offences}/{id}", new { });

		public Task<PortalOutcome> LiftSanctionAsync(long sanctionID, string? reason, bool removeHardware = false)
		{
			return SendAsync(HttpMethod.Delete, $"{PortalRoutes.Sanctions}/{sanctionID}", new PortalLiftRequest { Reason = reason, RemoveHardware = removeHardware });
		}

		public Task<PortalOutcome> EditSanctionAsync(long sanctionID, PortalSanctionEditRequest change)
		{
			return SendAsync(HttpMethod.Patch, $"{PortalRoutes.Sanctions}/{sanctionID}", change);
		}

		public Task<PortalOutcome> EscalateSanctionAsync(long sanctionID, PortalSanctionEscalateRequest escalation)
		{
			return SendAsync(HttpMethod.Post, $"{PortalRoutes.Sanctions}/{sanctionID}/escalate", escalation);
		}

		public Task<PortalAnswer<PortalSanctionTargets>> GetSanctionTargetsAsync(long sanctionID) =>
			GetAsync<PortalSanctionTargets>($"{PortalRoutes.Sanctions}/{sanctionID}/targets");

		public Task<PortalOutcome> RemoveSanctionTargetAsync(long sanctionID, long targetID, string? reason) =>
			SendAsync(HttpMethod.Delete, $"{PortalRoutes.Sanctions}/{sanctionID}/targets/{targetID}", new PortalReasonRequest { Reason = reason });

		// The active bans that target any of these device keys
		public Task<PortalAnswer<PortalSanctionTargets>> GetDeviceBansAsync(IEnumerable<string> keys) =>
			GetAsync<PortalSanctionTargets>("api/v1/sanction_targets?" + String.Join("&", keys.Select(k => "key=" + Uri.EscapeDataString(k))));

		// A real delete of the record, where lifting only ends it
		public Task<PortalOutcome> DeleteSanctionAsync(long sanctionID, string? reason)
		{
			return SendAsync(HttpMethod.Delete, $"{PortalRoutes.Sanctions}/{sanctionID}/record", new PortalReasonRequest { Reason = reason });
		}

		public Task<PortalOutcome> DeleteRuleAsync(long id)
		{
			return SendAsync(HttpMethod.Delete, $"{PortalRoutes.Rules}/{id}", new { });
		}

		public Task<PortalOutcome> RenamePlayerAsync(long userID, string? name, string? reason)
		{
			return SendAsync(HttpMethod.Patch, $"{PortalRoutes.Players}/{userID}", new PortalRenameRequest { Name = name, Reason = reason });
		}

		// A placeholder replaces the name and the player picks a new one at the next sign-in, which the host forces
		public Task<PortalOutcome> ResetNameAsync(long userID, string? reason)
		{
			return SendAsync(HttpMethod.Post, $"{PortalRoutes.Players}/{userID}/reset_name", new PortalReasonRequest { Reason = reason });
		}

		// The answer carries the new password once
		public Task<PortalAnswer<PortalPasswordReset>> ResetPasswordAsync(long userID, string? reason)
		{
			return SendForAsync<PortalPasswordReset>(HttpMethod.Post, $"{PortalRoutes.Players}/{userID}/password_reset", new PortalReasonRequest { Reason = reason });
		}

		public Task<PortalOutcome> ResetTwoFactorAsync(long userID, string? reason)
		{
			return SendAsync(HttpMethod.Post, $"{PortalRoutes.Players}/{userID}/two_factor_reset", new PortalReasonRequest { Reason = reason });
		}

		// Hands each line of the live chat stream to onLine until the host ends the stream, and answers the error that stopped it
		public Task<string?> StreamChatLogAsync(string? conversation, long? userID, long? afterID, Action<string> onLine, CancellationToken cancellationToken)
		{
			var query = new List<string>();
			foreach ((string name, string? value) in new[] { ("conversation", conversation), ("user_id", userID?.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("after_id", afterID?.ToString(System.Globalization.CultureInfo.InvariantCulture)) })
			{
				if (value != null)
				{
					query.Add(name + "=" + Uri.EscapeDataString(value));
				}
			}
			return StreamLinesAsync(PortalRoutes.ChatLogs + "/live" + (query.Count == 0 ? "" : "?" + String.Join("&", query)), onLine, cancellationToken);
		}

		public Task<PortalAnswer<PortalWebChatRooms>> GetWebChatRoomsAsync() => GetAsync<PortalWebChatRooms>(PortalRoutes.WebChat + "/rooms");

		public Task<PortalAnswer<PortalWebChatOnline>> GetWebChatOnlineAsync() => GetAsync<PortalWebChatOnline>(PortalRoutes.WebChat + "/online");

		public Task<PortalAnswer<PortalWebChatPage>> GetWebChatMessagesAsync(string conversation, long? beforeID = null, int limit = 50) =>
			GetAsync<PortalWebChatPage>($"{PortalRoutes.WebChat}/messages?conversation={Uri.EscapeDataString(conversation)}&limit={limit}{(beforeID is long before ? "&before_id=" + before.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}");

		public Task<PortalAnswer<PortalWebChatPage>> GetWebChatPlayerLinesAsync(long userID, int limit) => GetAsync<PortalWebChatPage>($"{PortalRoutes.WebChat}/messages?user_id={userID}&limit={limit}");

		public async Task<PortalWebChatOutcome> SendWebChatAsync(string conversation, string content)
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(HttpMethod.Post, PortalRoutes.WebChat + "/messages", new PortalWebChatSend { Conversation = conversation, Content = content }, null);
			using (response)
			{
				return failure != null ? new PortalWebChatOutcome(null, failure) : new PortalWebChatOutcome(await response!.Content.ReadFromJsonAsync<PortalWebChatSent>(PortalJson.Options), null);
			}
		}

		public Task<PortalOutcome> ReadWebChatAsync(string conversation, long messageId) => SendAsync(HttpMethod.Post, PortalRoutes.WebChat + "/read", new PortalWebChatRead { Conversation = conversation, MessageId = messageId });

		public Task<PortalAnswer<PortalWebChatLine>> TranslateWebChatLineAsync(long id) => SendForAsync<PortalWebChatLine>(HttpMethod.Post, $"{PortalRoutes.WebChat}/messages/{id}/translate", new { });

		public Task<PortalAnswer<PortalWebChatTranslation>> TranslateWebChatTextAsync(string text, string target) =>
			SendForAsync<PortalWebChatTranslation>(HttpMethod.Post, PortalRoutes.WebChat + "/translate", new PortalWebChatTranslate { Text = text, Target = target });

		public Task<string?> StreamWebChatAsync(long? afterID, long awaySeconds, Action<string> onLine, CancellationToken cancellationToken) =>
			StreamLinesAsync(PortalRoutes.WebChat + "/live?away_s=" + awaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + (afterID is long after ? "&after_id=" + after.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""), onLine, cancellationToken);

		// Each line goes to onLine until the host ends the stream; answers the error that stopped it
		public Task<string?> StreamLiveCountsAsync(Action<string> onLine, CancellationToken cancellationToken) => StreamLinesAsync(PortalRoutes.Overview + "/live", onLine, cancellationToken);

		private async Task<string?> StreamLinesAsync(string path, Action<string> onLine, CancellationToken cancellationToken)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, path);
			request.SetBrowserResponseStreamingEnabled(true);
			try
			{
				using HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
				if (response.StatusCode == HttpStatusCode.Unauthorized)
				{
					SignIn();
					return "unauthorized";
				}
				if (!response.IsSuccessStatusCode)
				{
					return await ErrorOfAsync(response);
				}
				using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
				while (await reader.ReadLineAsync(cancellationToken) is string line)
				{
					onLine(line);
				}
				return null;
			}
			catch (Exception exception) when (exception is HttpRequestException or IOException)
			{
				return "unavailable";
			}
		}

		// Newest first, the next page continues before the last id, and the host audits every read
		public Task<PortalAnswer<PortalChatLogPage>> GetChatLogAsync(string? conversation, long? userID, string? from, string? to, long? beforeID, int limit, CancellationToken cancellationToken)
		{
			var query = new List<string> { "limit=" + limit };
			foreach ((string name, string? value) in new[] { ("conversation", conversation), ("user_id", userID?.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("from", from), ("to", to), ("before_id", beforeID?.ToString(System.Globalization.CultureInfo.InvariantCulture)) })
			{
				if (value != null)
				{
					query.Add(name + "=" + Uri.EscapeDataString(value));
				}
			}
			return GetAsync<PortalChatLogPage>(PortalRoutes.ChatLogs + "?" + String.Join("&", query), cancellationToken);
		}

		public Task<PortalAnswer<PortalChatConversations>> GetChatConversationsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalChatConversations>(PortalRoutes.ChatLogs + "/conversations", cancellationToken);

		// The line with its English translation, kept for the next read, or without one when it is English already
		public Task<PortalAnswer<PortalChatLogLine>> TranslateMessageAsync(long messageID) =>
			SendForAsync<PortalChatLogLine>(HttpMethod.Post, $"{PortalRoutes.ChatLogs}/{messageID.ToString(System.Globalization.CultureInfo.InvariantCulture)}/translate", new { });

		public Task<PortalOutcome> DeleteMessageAsync(string messageID, string? reason)
		{
			return SendAsync(HttpMethod.Delete, $"{PortalRoutes.Messages}/{Uri.EscapeDataString(messageID)}", new PortalReasonRequest { Reason = reason });
		}

		public Task<PortalAnswer<PortalSettings>> GetSettingsAsync() => GetAsync<PortalSettings>(PortalRoutes.Settings);

		// An empty message of the day stages no message, players see the draft only after it is published
		public Task<PortalAnswer<PortalSettings>> SaveMotdDraftAsync(string? motd)
		{
			// an explicit null stages an empty message, a dictionary writes it where the options would leave a null property out
			var body = new Dictionary<string, string?> { ["motd"] = String.IsNullOrEmpty(motd) ? null : motd };
			return SendForAsync<PortalSettings>(HttpMethod.Put, PortalRoutes.Settings + "/motd_draft", body);
		}

		// The draft text the page showed goes along, so a draft saved meanwhile is refused instead of published unseen
		public Task<PortalAnswer<PortalSettings>> PublishMotdDraftAsync(string? shown) =>
			SendForAsync<PortalSettings>(HttpMethod.Post, PortalRoutes.Settings + "/motd_draft/publish", new Dictionary<string, string?> { ["motd_draft"] = shown ?? "" });

		public Task<PortalAnswer<PortalSettings>> DiscardMotdDraftAsync() => SendForAsync<PortalSettings>(HttpMethod.Delete, PortalRoutes.Settings + "/motd_draft", new { });

		public Task<PortalAnswer<PortalPage<PortalClanSummary>>> ListClansAsync(string? query, int start, int count, CancellationToken cancellationToken = default) =>
			GetListAsync<PortalClanList, PortalClanSummary>(PortalRoutes.Clans + (String.IsNullOrWhiteSpace(query) ? "" : "?query=" + Uri.EscapeDataString(query.Trim())), start, count, list => list.Clans, cancellationToken);

		public Task<PortalAnswer<PortalClanCreated>> CreateClanAsync(string name, string tag, string? description, long ownerID) =>
			SendForAsync<PortalClanCreated>(HttpMethod.Post, PortalRoutes.Clans, new { name, tag, description, owner_id = ownerID });

		public Task<PortalAnswer<PortalClanDetail>> GetClanAsync(long clanID, CancellationToken cancellationToken = default) => GetAsync<PortalClanDetail>($"{PortalRoutes.Clans}/{clanID}", cancellationToken);

		// A field left null keeps its value
		public Task<PortalOutcome> UpdateClanAsync(long clanID, string? name, string? tag, string? description) =>
			SendAsync(HttpMethod.Patch, $"{PortalRoutes.Groups}/{clanID}/clan", new { name, tag, description });

		public Task<PortalOutcome> SetClanMemberLimitAsync(long clanID, int memberLimit) =>
			SendAsync(HttpMethod.Put, $"{PortalRoutes.Groups}/{clanID}/member_limit", new { member_limit = memberLimit });

		public Task<PortalOutcome> RemoveClanMemberAsync(long clanID, long userID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.Groups}/{clanID}/members/{userID}", new { });

		public Task<PortalOutcome> DisbandClanAsync(long clanID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.Groups}/{clanID}", new { });

		public Task<PortalAnswer<PortalRoomList>> ListRoomsAsync() => GetAsync<PortalRoomList>(PortalRoutes.Rooms);

		public Task<PortalAnswer<PortalRoomList>> AddRoomAsync(string name, long? parentID) =>
			SendForAsync<PortalRoomList>(HttpMethod.Post, PortalRoutes.Rooms, new { name, parent_id = parentID });

		// Only the fields in the change are sent
		public Task<PortalAnswer<PortalRoomList>> UpdateRoomAsync(long id, object change) =>
			SendForAsync<PortalRoomList>(HttpMethod.Patch, $"{PortalRoutes.Rooms}/{id}", change);

		public Task<PortalAnswer<PortalRoomList>> ReorderRoomsAsync(long? parentID, IReadOnlyList<long> ids) =>
			SendForAsync<PortalRoomList>(HttpMethod.Post, $"{PortalRoutes.Rooms}/reorder", new { parent_id = parentID, ids });

		// Where the host serves a stored message of the day image, to staff with settings.manage
		public static string MotdImageUrl(string id) => $"api/v1/motd-images/{id}";

		// The body is the raw file; a refusal brings the host's sentence as the error, such as that the image is too big
		public async Task<PortalAnswer<PortalMotdImage>> UploadMotdImageAsync(Stream file, string contentType)
		{
			PortalSessionInfo? session = await LoadSessionAsync();
			if (session == null)
			{
				return new PortalAnswer<PortalMotdImage>(null, "unauthorized");
			}

			using var content = new StreamContent(file);
			content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
			using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/application/motd-images") { Content = content };
			request.Headers.Add(session.CsrfHeader, session.CsrfToken);
			using HttpResponseMessage response = await m_http.SendAsync(request);
			if (response.IsSuccessStatusCode)
			{
				return new PortalAnswer<PortalMotdImage>(await response.Content.ReadFromJsonAsync<PortalMotdImage>(PortalJson.Options), null);
			}
			if (response.StatusCode == HttpStatusCode.Unauthorized)
			{
				SignIn();
				return new PortalAnswer<PortalMotdImage>(null, "unauthorized");
			}
			return new PortalAnswer<PortalMotdImage>(null, await ErrorOfAsync(response));
		}

		public Task<PortalAnswer<PortalAnnouncementResult>> SendAnnouncementAsync(string message)
		{
			return SendForAsync<PortalAnnouncementResult>(HttpMethod.Post, PortalRoutes.Announcements, new PortalAnnouncementRequest { Message = message });
		}

		// The words of the text rules, filtered and paged on the host
		public Task<PortalAnswer<PortalPage<PortalTextTerm>>> GetTextTermsAsync(string? query, string? language, string? category, string? severity, int start, int count, CancellationToken cancellationToken)
		{
			var filters = new List<string>();
			foreach ((string name, string? value) in new[] { ("query", query), ("language", language), ("category", category), ("severity", severity) })
			{
				if (!String.IsNullOrWhiteSpace(value))
				{
					filters.Add(name + "=" + Uri.EscapeDataString(value));
				}
			}
			return GetListAsync<PortalTextTerms, PortalTextTerm>($"{PortalRoutes.TextRules}/terms" + (filters.Count == 0 ? "" : "?" + String.Join("&", filters)), start, count, list => list.Terms, cancellationToken);
		}

		public Task<PortalAnswer<PortalTextTerm>> AddTextTermAsync(PortalTextTermRequest term) => SendForAsync<PortalTextTerm>(HttpMethod.Post, $"{PortalRoutes.TextRules}/terms", term);

		public Task<PortalAnswer<PortalTextTerm>> UpdateTextTermAsync(long id, PortalTextTermRequest change) => SendForAsync<PortalTextTerm>(HttpMethod.Patch, $"{PortalRoutes.TextRules}/terms/{id}", change);

		public Task<PortalOutcome> RemoveTextTermAsync(long id) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.TextRules}/terms/{id}", new { });

		public Task<PortalAnswer<PortalTextExceptions>> GetTextExceptionsAsync() => GetAsync<PortalTextExceptions>($"{PortalRoutes.TextRules}/exceptions");

		public Task<PortalAnswer<PortalTextException>> AddTextExceptionAsync(string term, string language) =>
			SendForAsync<PortalTextException>(HttpMethod.Post, $"{PortalRoutes.TextRules}/exceptions", new { term, language });

		public Task<PortalOutcome> RemoveTextExceptionAsync(long id) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.TextRules}/exceptions/{id}", new { });

		public Task<PortalAnswer<PortalTextDecisions>> GetTextDecisionsAsync() => GetAsync<PortalTextDecisions>($"{PortalRoutes.TextRules}/decisions");

		// The host validates the table before it stores it; a refusal brings the reason
		public async Task<(PortalAnswer<PortalTextDecisions> Answer, string? Reason)> SaveTextDecisionsAsync(PortalTextDecisionTable table)
		{
			PortalSessionInfo? session = await LoadSessionAsync();
			if (session == null)
			{
				return (new PortalAnswer<PortalTextDecisions>(null, "unauthorized"), null);
			}

			using var request = new HttpRequestMessage(HttpMethod.Put, $"{PortalRoutes.TextRules}/decisions") { Content = JsonContent.Create(table, options: PortalJson.Options) };
			request.Headers.Add(session.CsrfHeader, session.CsrfToken);
			using HttpResponseMessage response = await m_http.SendAsync(request);
			if (response.IsSuccessStatusCode)
			{
				return (new PortalAnswer<PortalTextDecisions>(await response.Content.ReadFromJsonAsync<PortalTextDecisions>(PortalJson.Options), null), null);
			}
			if (response.StatusCode == HttpStatusCode.Unauthorized)
			{
				SignIn();
				return (new PortalAnswer<PortalTextDecisions>(null, "unauthorized"), null);
			}
			try
			{
				PortalReasonError? error = await response.Content.ReadFromJsonAsync<PortalReasonError>(PortalJson.Options);
				return (new PortalAnswer<PortalTextDecisions>(null, String.IsNullOrEmpty(error?.Error) ? ((int)response.StatusCode).ToString() : error.Error), error?.Params?.Reason);
			}
			catch (JsonException)
			{
				return (new PortalAnswer<PortalTextDecisions>(null, ((int)response.StatusCode).ToString()), null);
			}
		}

		public Task<PortalAnswer<PortalTextTest>> TestTextAsync(string kind, string text) =>
			SendForAsync<PortalTextTest>(HttpMethod.Post, $"{PortalRoutes.TextRules}/test", new { kind, text });

		public Task<PortalAnswer<PortalRuleList>> ListRulesAsync(bool archived, CancellationToken cancellationToken = default) =>
			GetAsync<PortalRuleList>(PortalRoutes.Rules + (archived ? "?archived=true" : ""), cancellationToken);

		public Task<PortalAnswer<PortalRuleDetail>> GetRuleAsync(long id, CancellationToken cancellationToken = default) => GetAsync<PortalRuleDetail>($"{PortalRoutes.Rules}/{id}", cancellationToken);

		public Task<PortalAnswer<PortalRuleVersion>> GetRuleVersionAsync(long id, int number) => GetAsync<PortalRuleVersion>($"{PortalRoutes.Rules}/{id}/versions/{number}");

		public Task<PortalAnswer<PortalRuleCatalog>> GetRuleCatalogAsync() => GetAsync<PortalRuleCatalog>($"{PortalRoutes.Rules}/fields");

		public Task<PortalRuleOutcome<PortalRuleDetail>> CreateRuleAsync(string name, string? description, PortalRuleDocument document, string? comment) =>
			SendRuleAsync<PortalRuleDetail>(HttpMethod.Post, PortalRoutes.Rules, new { name, description, document, comment });

		// A new version from the version the editor started from, so another save meanwhile answers conflict {what: version}
		public Task<PortalRuleOutcome<PortalRuleDetail>> SaveRuleVersionAsync(long id, PortalRuleDocument document, string? comment, int baseVersion) =>
			SendRuleAsync<PortalRuleDetail>(HttpMethod.Post, $"{PortalRoutes.Rules}/{id}/versions", new { document, comment, base_version = baseVersion });

		public Task<PortalRuleOutcome<PortalRule>> UpdateRuleAsync(long id, string? name = null, string? description = null, string? mode = null, bool? enabled = null) =>
			SendRuleAsync<PortalRule>(HttpMethod.Patch, $"{PortalRoutes.Rules}/{id}", new { name, description, mode, enabled });

		public Task<PortalRuleOutcome<PortalRule>> ArchiveRuleAsync(long id, bool archive) =>
			SendRuleAsync<PortalRule>(HttpMethod.Post, $"{PortalRoutes.Rules}/{id}/{(archive ? "archive" : "restore")}", new { });

		public Task<PortalRuleOutcome<PortalRuleValidation>> ValidateRuleAsync(PortalRuleDocument document) =>
			SendRuleAsync<PortalRuleValidation>(HttpMethod.Post, $"{PortalRoutes.Rules}/validate", new { document });

		// Who the document would match now, saved or not, within the host's row and time limits
		public Task<PortalRuleOutcome<PortalRulePreview>> PreviewRuleAsync(PortalRuleDocument document) =>
			SendRuleAsync<PortalRulePreview>(HttpMethod.Post, $"{PortalRoutes.Rules}/preview", new { document });

		public Task<PortalRuleOutcome<PortalRuleSweep>> StartSweepAsync(long id) => SendRuleAsync<PortalRuleSweep>(HttpMethod.Post, $"{PortalRoutes.Rules}/{id}/sweep", new { });

		public Task<PortalAnswer<PortalRuleSweep>> GetSweepAsync(long id, CancellationToken cancellationToken = default) => GetAsync<PortalRuleSweep>($"{PortalRoutes.Rules}/{id}/sweep", cancellationToken);

		public Task<PortalRuleOutcome<PortalRuleSweep>> CancelSweepAsync(long id) => SendRuleAsync<PortalRuleSweep>(HttpMethod.Delete, $"{PortalRoutes.Rules}/{id}/sweep", new { });

		public async Task<PortalAnswer<PortalRuleMatchPage>> ListRuleMatchesAsync(PortalRuleMatchQuery query, int start, int count, CancellationToken cancellationToken)
		{
			string path = $"{PortalRoutes.RuleMatches}?{PageOf(start, count)}&{query.ToApiQuery()}";
			(PortalAnswer<PortalRuleMatchList> answer, int total) = await GetPageAsync<PortalRuleMatchList>(path, cancellationToken);
			return answer.Ok ? new PortalAnswer<PortalRuleMatchPage>(new PortalRuleMatchPage { Matches = answer.Value!.Matches, Total = total }, null) : new PortalAnswer<PortalRuleMatchPage>(null, answer.Error);
		}

		public Task<PortalOutcome> GrantRoleAsync(long userID, string role) => SendAsync(HttpMethod.Put, $"{PortalRoutes.Players}/{userID}/roles/{Uri.EscapeDataString(role)}", new { });

		public Task<PortalOutcome> RevokeRoleAsync(long userID, string role) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.Players}/{userID}/roles/{Uri.EscapeDataString(role)}", new { });

		public Task<PortalOutcome> LinkDiscordBotAsync(long userID, string discordUserID) => SendAsync(HttpMethod.Put, $"{PortalRoutes.Players}/{userID}/discord_bot_link", new { discord_user_id = discordUserID });

		public Task<PortalOutcome> UnlinkDiscordBotAsync(long userID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.Players}/{userID}/discord_bot_link", new { });

		public Task<PortalAnswer<PortalRoleList>> ListRolesAsync(CancellationToken cancellationToken = default) => GetAsync<PortalRoleList>(PortalRoutes.Roles, cancellationToken);

		public Task<PortalAnswer<PortalPermissionList>> ListPermissionsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalPermissionList>(PortalRoutes.Permissions, cancellationToken);

		public Task<PortalRuleOutcome<PortalRoleDefinition>> CreateRoleAsync(PortalRoleWrite role) => SendRuleAsync<PortalRoleDefinition>(HttpMethod.Post, PortalRoutes.Roles, role);

		public Task<PortalRuleOutcome<PortalRoleDefinition>> UpdateRoleAsync(string name, PortalRoleWrite change) => SendRuleAsync<PortalRoleDefinition>(HttpMethod.Patch, $"{PortalRoutes.Roles}/{Uri.EscapeDataString(name)}", change);

		// The whole order in one request, highest first and without everyone
		public Task<PortalRuleOutcome<PortalRoleList>> ReorderRolesAsync(IReadOnlyList<string> roles) => SendRuleAsync<PortalRoleList>(HttpMethod.Put, $"{PortalRoutes.Roles}/order", new PortalRoleOrder { Roles = roles });

		public Task<PortalOutcome> DeleteRoleAsync(string name) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.Roles}/{Uri.EscapeDataString(name)}", new { });

		// Up to 200 holders, with the total
		public Task<PortalAnswer<PortalPage<PortalRoleMember>>> RoleMembersAsync(string name, int start, int count, CancellationToken cancellationToken = default) =>
			GetListAsync<PortalRoleMembers, PortalRoleMember>($"{PortalRoutes.Roles}/{Uri.EscapeDataString(name)}/members", start, count, list => list.Members, cancellationToken);

		public Task<PortalAnswer<PortalAuditPage>> GetAuditAsync(PortalAuditQuery filter, long? afterID, int perPage, CancellationToken cancellationToken)
		{
			var query = new List<string> { "per_page=" + Math.Clamp(perPage, 1, MaximumPerPage) };
			string arguments = filter.ToApiQuery();
			if (arguments.Length > 0)
			{
				query.Add(arguments);
			}
			if (afterID is long after)
			{
				query.Add("after_id=" + after);
			}
			return GetAsync<PortalAuditPage>(PortalRoutes.AuditEvents + "?" + String.Join("&", query), cancellationToken);
		}

		// Uncounted pages with a next page flag, since the host does not count the audit log
		public Task<PortalAnswer<PortalPage<PortalAuditEvent>>> GetAuditAsync(PortalAuditQuery filter, int start, int count, CancellationToken cancellationToken)
		{
			string arguments = filter.ToApiQuery();
			return GetListAsync<PortalAuditPage, PortalAuditEvent>(PortalRoutes.AuditEvents + (arguments.Length > 0 ? "?" + arguments : ""), start, count, list => list.AuditEvents, cancellationToken);
		}

		public async Task<PortalAnswer<List<PortalIntegration>>> ListIntegrationsAsync(CancellationToken cancellationToken = default)
		{
			var integrations = new List<PortalIntegration>();
			for (int page = 1; ; page++)
			{
				PortalAnswer<PortalIntegrationPage> answer = await GetAsync<PortalIntegrationPage>($"{PortalRoutes.ServiceAccounts}?page={page}&per_page={MaximumPerPage}", cancellationToken);
				if (!answer.Ok)
				{
					return new PortalAnswer<List<PortalIntegration>>(null, answer.Error ?? "");
				}
				integrations.AddRange(answer.Value!.ServiceAccounts);
				if (answer.Value.ServiceAccounts.Count < MaximumPerPage)
				{
					return new PortalAnswer<List<PortalIntegration>>(integrations, null);
				}
			}
		}

		public Task<PortalAnswer<PortalIntegration>> GetIntegrationAsync(long id, CancellationToken cancellationToken = default) => GetAsync<PortalIntegration>($"{PortalRoutes.ServiceAccounts}/{id}", cancellationToken);

		// Every permission an integration may hold, each with whether the signed-in staff member may grant it
		public Task<PortalAnswer<PortalIntegrationPermissionPage>> ListIntegrationPermissionsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalIntegrationPermissionPage>($"{PortalRoutes.ServiceAccounts}/permissions", cancellationToken);

		public async Task<PortalAnswer<List<PortalIntegrationToken>>> ListIntegrationTokensAsync(long id, CancellationToken cancellationToken = default)
		{
			var tokens = new List<PortalIntegrationToken>();
			for (int page = 1; ; page++)
			{
				PortalAnswer<PortalIntegrationTokenPage> answer = await GetAsync<PortalIntegrationTokenPage>($"{PortalRoutes.ServiceAccounts}/{id}/personal_access_tokens?page={page}&per_page={MaximumPerPage}", cancellationToken);
				if (!answer.Ok)
				{
					return new PortalAnswer<List<PortalIntegrationToken>>(null, answer.Error ?? "");
				}
				tokens.AddRange(answer.Value!.PersonalAccessTokens);
				if (answer.Value.PersonalAccessTokens.Count < MaximumPerPage)
				{
					return new PortalAnswer<List<PortalIntegrationToken>>(tokens, null);
				}
			}
		}

		public Task<PortalAnswer<PortalIntegration>> CreateIntegrationAsync(string name, string? description)
		{
			return SendForAsync<PortalIntegration>(HttpMethod.Post, PortalRoutes.ServiceAccounts, new PortalCreateIntegrationRequest { Name = name, Description = description });
		}

		public Task<PortalAnswer<PortalIntegration>> UpdateIntegrationAsync(long id, PortalUpdateIntegrationRequest change)
		{
			return SendForAsync<PortalIntegration>(HttpMethod.Patch, $"{PortalRoutes.ServiceAccounts}/{id}", change);
		}

		// The answer carries the token's secret, shown once
		public Task<PortalAnswer<PortalCreatedToken>> CreateIntegrationTokenAsync(long id, PortalCreateTokenRequest token)
		{
			return SendForAsync<PortalCreatedToken>(HttpMethod.Post, $"{PortalRoutes.ServiceAccounts}/{id}/personal_access_tokens", token);
		}

		// Same scopes and allowed addresses; the old token keeps working for overlapMinutes, then stops
		public Task<PortalAnswer<PortalCreatedToken>> RotateIntegrationTokenAsync(long id, long tokenID, int overlapMinutes)
		{
			return SendForAsync<PortalCreatedToken>(HttpMethod.Post, $"{PortalRoutes.ServiceAccounts}/{id}/personal_access_tokens/{tokenID}/rotate?overlap_minutes={overlapMinutes}", new { });
		}

		public Task<PortalAnswer<PortalIntegrationClientPage>> ListIntegrationClientsAsync(long id, CancellationToken cancellationToken = default) => GetAsync<PortalIntegrationClientPage>($"{PortalRoutes.ServiceAccounts}/{id}/clients", cancellationToken);

		public Task<PortalAnswer<PortalPage<PortalAuditEvent>>> ListIntegrationAuditAsync(long id, int start, int count, CancellationToken cancellationToken = default) =>
			GetListAsync<PortalAuditPage, PortalAuditEvent>($"{PortalRoutes.ServiceAccounts}/{id}/audit_events", start, count, list => list.AuditEvents, cancellationToken);

		// The answer carries the secret of a confidential client, shown once
		public Task<PortalClientOutcome<PortalSavedClient>> CreateIntegrationClientAsync(long id, PortalCreateClientRequest client) => SendClientAsync(HttpMethod.Post, $"{PortalRoutes.ServiceAccounts}/{id}/clients", client);

		// A rotated secret is in the answer, shown once
		public Task<PortalClientOutcome<PortalSavedClient>> UpdateIntegrationClientAsync(long id, string clientID, PortalUpdateClientRequest change) => SendClientAsync(HttpMethod.Patch, $"{PortalRoutes.ServiceAccounts}/{id}/clients/{Uri.EscapeDataString(clientID)}", change);

		public Task<PortalAnswer<PortalIntegrationMemberPage>> ListIntegrationMembersAsync(long id, CancellationToken cancellationToken = default) => GetAsync<PortalIntegrationMemberPage>($"{PortalRoutes.ServiceAccounts}/{id}/members", cancellationToken);

		// player is a player id or Name#tag
		public Task<PortalAnswer<PortalIntegrationMember>> AddIntegrationMemberAsync(long id, string player) =>
			SendForAsync<PortalIntegrationMember>(HttpMethod.Post, $"{PortalRoutes.ServiceAccounts}/{id}/members", new PortalAddIntegrationMemberRequest { Player = player });

		public Task<PortalOutcome> RemoveIntegrationMemberAsync(long id, long userID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.ServiceAccounts}/{id}/members/{userID}", new { });

		// Removes the integration, its tokens and its clients for good, and signs its clients out
		public Task<PortalOutcome> DeleteIntegrationAsync(long id, string? reason) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.ServiceAccounts}/{id}", new PortalReasonRequest { Reason = reason });

		private async Task<PortalClientOutcome<PortalSavedClient>> SendClientAsync(HttpMethod method, string path, object body)
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(method, path, body, null);
			using (response)
			{
				return failure != null ? new PortalClientOutcome<PortalSavedClient>(null, failure.Error, failure.Message) : new PortalClientOutcome<PortalSavedClient>(await response!.Content.ReadFromJsonAsync<PortalSavedClient>(PortalJson.Options), null, null);
			}
		}

		public Task<PortalOutcome> RevokeIntegrationTokenAsync(long id, long tokenID) => SendAsync(HttpMethod.Delete, $"{PortalRoutes.ServiceAccounts}/{id}/personal_access_tokens/{tokenID}", new { });

		public Task<PortalAnswer<PortalPlaylistList>> ListPlaylistsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalPlaylistList>(PortalRoutes.Playlists, cancellationToken);

		public Task<PortalFlagOutcome<PortalPlaylist>> CreatePlaylistAsync(object playlist) => SendFlagAsync<PortalPlaylist>(HttpMethod.Post, PortalRoutes.Playlists, playlist, null);

		// version is the If-Match value, so a change made meanwhile is refused (conflict.stale)
		public Task<PortalFlagOutcome<PortalPlaylist>> SavePlaylistAsync(int id, int version, object change) => SendFlagAsync<PortalPlaylist>(HttpMethod.Put, $"{PortalRoutes.Playlists}/{id}", change, Quoted(version));

		public async Task<PortalOutcome> DeletePlaylistAsync(int id, int version)
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(HttpMethod.Delete, $"{PortalRoutes.Playlists}/{id}", new { }, Quoted(version));
			using (response)
			{
				return failure == null ? PortalOutcome.Success : new PortalOutcome(false, failure.Error);
			}
		}

		public Task<PortalAnswer<PortalFlagDraft>> GetFlagsAsync(CancellationToken cancellationToken = default) => GetAsync<PortalFlagDraft>(PortalRoutes.Flags, cancellationToken);

		public Task<PortalFlagOutcome<PortalDraftFlag>> CreateFlagAsync(PortalFlag flag) => SendFlagAsync<PortalDraftFlag>(HttpMethod.Post, PortalRoutes.Flags, flag, null);

		// One field of the draft; version is the If-Match value, so a change made meanwhile is refused (conflict.stale)
		public Task<PortalFlagOutcome<PortalDraftFlag>> SaveFlagAsync(PortalFlag flag, int version)
		{
			return SendFlagAsync<PortalDraftFlag>(HttpMethod.Put, $"{PortalRoutes.Flags}/{Uri.EscapeDataString(flag.Key)}", flag, Quoted(version));
		}

		public Task<PortalFlagOutcome<PortalDraftFlag>> ArchiveFlagAsync(string key, int version)
		{
			return SendFlagAsync<PortalDraftFlag>(HttpMethod.Delete, $"{PortalRoutes.Flags}/{Uri.EscapeDataString(key)}", new { }, Quoted(version));
		}

		public Task<PortalFlagOutcome<PortalDraftFlag>> RestoreFlagAsync(string key, int version)
		{
			return SendFlagAsync<PortalDraftFlag>(HttpMethod.Post, $"{PortalRoutes.Flags}/{Uri.EscapeDataString(key)}/restore", new { }, Quoted(version));
		}

		public Task<PortalAnswer<PortalFlagChanges>> GetDraftChangesAsync(CancellationToken cancellationToken = default) => GetAsync<PortalFlagChanges>(PortalRoutes.Flags + "/draft/changes", cancellationToken);

		// draftEtag is the draft the page showed, so a draft changed meanwhile is refused (conflict.stale)
		public Task<PortalFlagOutcome<PortalFlagRevision>> PublishFlagsAsync(string? comment, string draftEtag)
		{
			return SendFlagAsync<PortalFlagRevision>(HttpMethod.Post, PortalRoutes.Flags + "/draft/publish", new PortalFlagComment { Comment = comment }, draftEtag);
		}

		public Task<PortalFlagOutcome<PortalFlagDraft>> ResetFlagsAsync() => SendFlagAsync<PortalFlagDraft>(HttpMethod.Post, PortalRoutes.Flags + "/draft/reset", new { }, null);

		public Task<PortalFlagOutcome<PortalFlagDraft>> ImportFlagsAsync(JsonElement document) => SendFlagAsync<PortalFlagDraft>(HttpMethod.Post, PortalRoutes.Flags + "/draft/import", document, null);

		public async Task<PortalAnswer<List<PortalFlagRevision>>> ListFlagRevisionsAsync(CancellationToken cancellationToken = default)
		{
			var revisions = new List<PortalFlagRevision>();
			for (int page = 1; ; page++)
			{
				PortalAnswer<List<PortalFlagRevision>> answer = await GetAsync<List<PortalFlagRevision>>($"{PortalRoutes.FlagRevisions}?page={page}&per_page={MaximumPerPage}", cancellationToken);
				if (!answer.Ok)
				{
					return new PortalAnswer<List<PortalFlagRevision>>(null, answer.Error ?? "");
				}
				revisions.AddRange(answer.Value!);
				if (answer.Value!.Count < MaximumPerPage)
				{
					return new PortalAnswer<List<PortalFlagRevision>>(revisions, null);
				}
			}
		}

		public Task<PortalAnswer<PortalFlagRevision>> GetFlagRevisionAsync(int number) => GetAsync<PortalFlagRevision>($"{PortalRoutes.FlagRevisions}/{number}");

		public Task<PortalAnswer<PortalFlagChanges>> GetFlagRevisionChangesAsync(int number) => GetAsync<PortalFlagChanges>($"{PortalRoutes.FlagRevisions}/{number}/changes");

		public Task<PortalFlagOutcome<PortalFlagRevision>> RollbackFlagsAsync(int number, string? comment)
		{
			return SendFlagAsync<PortalFlagRevision>(HttpMethod.Post, $"{PortalRoutes.FlagRevisions}/{number}/rollback", new PortalFlagComment { Comment = comment }, null);
		}

		// False when the browser refuses the clipboard, the value is then copied by hand
		public async Task<bool> CopyAsync(string text)
		{
			try
			{
				await m_js.InvokeVoidAsync("navigator.clipboard.writeText", text);
				return true;
			}
			catch (JSException)
			{
				return false;
			}
		}

		// A form post the browser follows: with separate hosts the answer goes on to the login host, which a fetch may not follow
		public async Task SignOutAsync()
		{
			await m_js.InvokeVoidAsync("goPortalSignOut", PortalRoutes.SignOut);
		}

		public void SignIn()
		{
			string returnUrl = "/" + m_navigation.ToBaseRelativePath(m_navigation.Uri);
			m_navigation.NavigateTo($"{PortalRoutes.SignIn}?ReturnUrl={Uri.EscapeDataString(returnUrl)}", forceLoad: true);
		}

		private ValueTask<string?> MetaAsync(string name) => m_js.InvokeAsync<string?>("goPortalMeta", name);

		// The grids ask for rows from a start index, /api/v1 pages by page and per_page
		private static string PageOf(int start, int count)
		{
			int perPage = Math.Clamp(count, 1, MaximumPerPage);
			return $"page={start / perPage + 1}&per_page={perPage}";
		}

		private async Task<PortalAnswer<T>> GetAsync<T>(string path, CancellationToken cancellationToken = default) where T : class
		{
			(PortalAnswer<T> answer, _) = await GetPageAsync<T>(path, cancellationToken);
			return answer;
		}

		private async Task<(PortalAnswer<T> Answer, int Total)> GetPageAsync<T>(string path, CancellationToken cancellationToken) where T : class
		{
			using HttpResponseMessage response = await m_http.GetAsync(path, cancellationToken);
			if (response.IsSuccessStatusCode)
			{
				int total = response.Headers.TryGetValues("X-Total", out IEnumerable<string>? values) && int.TryParse(values.FirstOrDefault(), out int value) ? value : 0;
				return (new PortalAnswer<T>(await response.Content.ReadFromJsonAsync<T>(PortalJson.Options, cancellationToken), null), total);
			}

			if (response.StatusCode == HttpStatusCode.Unauthorized)
			{
				SignIn();
				return (new PortalAnswer<T>(null, "unauthorized"), 0);
			}
			return (new PortalAnswer<T>(null, await ErrorOfAsync(response)), 0);
		}

		// The grids read every paged list through here, so a list shows its count or a next page and never a silent cut
		private async Task<PortalAnswer<PortalPage<TItem>>> GetListAsync<TBody, TItem>(string path, int start, int count, Func<TBody, IReadOnlyList<TItem>> items, CancellationToken cancellationToken) where TBody : class
		{
			using HttpResponseMessage response = await m_http.GetAsync(path + (path.Contains('?') ? "&" : "?") + PageOf(start, count), cancellationToken);
			if (response.IsSuccessStatusCode)
			{
				int? total = response.Headers.TryGetValues("X-Total", out IEnumerable<string>? totals) && int.TryParse(totals.FirstOrDefault(), out int value) ? value : null;
				bool hasNext = response.Headers.TryGetValues("X-Next-Page", out IEnumerable<string>? next) && !String.IsNullOrEmpty(next.FirstOrDefault());
				TBody? body = await response.Content.ReadFromJsonAsync<TBody>(PortalJson.Options, cancellationToken);
				return new PortalAnswer<PortalPage<TItem>>(body == null ? null : new PortalPage<TItem>(items(body), total, hasNext), null);
			}

			if (response.StatusCode == HttpStatusCode.Unauthorized)
			{
				SignIn();
				return new PortalAnswer<PortalPage<TItem>>(null, "unauthorized");
			}
			return new PortalAnswer<PortalPage<TItem>>(null, await ErrorOfAsync(response));
		}

		private static string Quoted(int version) => "\"" + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

		private async Task<PortalFlagOutcome<TResult>> SendFlagAsync<TResult>(HttpMethod method, string path, object body, string? ifMatch) where TResult : class
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(method, path, body, ifMatch);
			using (response)
			{
				return failure != null ? new PortalFlagOutcome<TResult>(null, failure.Error, failure.Field) : new PortalFlagOutcome<TResult>(await response!.Content.ReadFromJsonAsync<TResult>(PortalJson.Options), null, null);
			}
		}

		private async Task<PortalRuleOutcome<TResult>> SendRuleAsync<TResult>(HttpMethod method, string path, object body) where TResult : class
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(method, path, body, null);
			using (response)
			{
				return failure != null ? new PortalRuleOutcome<TResult>(null, failure) : new PortalRuleOutcome<TResult>(await response!.Content.ReadFromJsonAsync<TResult>(PortalJson.Options), null);
			}
		}

		private async Task<PortalOutcome> SendAsync<T>(HttpMethod method, string path, T body)
		{
			(HttpResponseMessage? response, string? error) = await SendCoreAsync(method, path, body);
			using (response)
			{
				return error == null ? PortalOutcome.Success : new PortalOutcome(false, error);
			}
		}

		private async Task<PortalAnswer<TResult>> SendForAsync<TResult>(HttpMethod method, string path, object body) where TResult : class
		{
			(HttpResponseMessage? response, string? error) = await SendCoreAsync(method, path, body);
			using (response)
			{
				return error != null ? new PortalAnswer<TResult>(null, error) : new PortalAnswer<TResult>(await response!.Content.ReadFromJsonAsync<TResult>(PortalJson.Options), null);
			}
		}

		private async Task<(HttpResponseMessage? Response, string? Error)> SendCoreAsync<T>(HttpMethod method, string path, T body)
		{
			(HttpResponseMessage? response, PortalError? failure) = await SendRawAsync(method, path, body, null);
			return (response, failure?.Error);
		}

		private async Task<(HttpResponseMessage? Response, PortalError? Failure)> SendRawAsync<T>(HttpMethod method, string path, T body, string? ifMatch)
		{
			PortalSessionInfo? session = await LoadSessionAsync();
			if (session == null)
			{
				return (null, new PortalError { Error = "unauthorized" });
			}

			using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: PortalJson.Options) };
			request.Headers.Add(session.CsrfHeader, session.CsrfToken);
			if (ifMatch != null)
			{
				request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
			}

			HttpResponseMessage response = await m_http.SendAsync(request);
			if (response.IsSuccessStatusCode)
			{
				return (response, null);
			}

			using (response)
			{
				if (response.StatusCode == HttpStatusCode.Unauthorized)
				{
					SignIn();
					return (null, new PortalError { Error = "unauthorized" });
				}

				return (null, await FailureOfAsync(response));
			}
		}

		private static async Task<string> ErrorOfAsync(HttpResponseMessage response) => (await FailureOfAsync(response)).Error;

		private static async Task<PortalError> FailureOfAsync(HttpResponseMessage response)
		{
			var failure = new PortalError { Error = ((int)response.StatusCode).ToString() };
			try
			{
				PortalError? error = await response.Content.ReadFromJsonAsync<PortalError>(PortalJson.Options);
				if (!String.IsNullOrEmpty(error?.Error))
				{
					failure = error;
				}
			}
			catch (JsonException)
			{
				// a body that is not the error shape leaves the status code as the answer
			}
			return failure;
		}
	}

	public static class PortalClientSetup
	{
		public static void AddPortalClient(this IServiceCollection services, string baseAddress)
		{
			services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(baseAddress) });
			services.AddScoped<PortalApi>();
			services.AddScoped<PortalWebChatAlerts>();
			services.AddBlazorBlueprintComponents();
		}
	}
}
