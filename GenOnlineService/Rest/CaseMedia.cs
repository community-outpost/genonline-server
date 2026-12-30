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
using GenOnlineService.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	// url is an address of this service, which checks the caller and then sends the file or a short-lived signed link to it
	public sealed record CaseMediaView
	{
		public long Id { get; init; }

		// null for a media of the player that backs up no signal
		public string? SignalKind { get; init; }
		public long? SignalId { get; init; }
		public string Kind { get; init; } = "";
		public string Url { get; init; } = "";
		public string ContentType { get; init; } = "";
		public long SizeBytes { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Caption { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? MatchId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public double? AtS { get; init; }
		public string Source { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? ExternalMediaId { get; init; }
		public DateTime AddedAt { get; init; }
		public string AddedByKind { get; init; } = "";

		// the staff member, when a person added it
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public Member? AddedBy { get; init; }
	}

	// Where a media of the player's history stands: the signal still waits, or the case that decided it, with the case's sanction
	public sealed record CaseMediaContext
	{
		// waiting (the signal is still in review), closed (a case decided it), reviewed (decided outside a case) or unknown (the signal row is gone)
		public string Status { get; init; } = "";
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? CaseId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? Outcome { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public DateTime? ClosedAt { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public long? SanctionId { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? SanctionType { get; init; }

		// active, lifted, expired or deleted (the sanction record was removed or purged)
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? SanctionState { get; init; }
	}

	public sealed record PlayerMediaItem
	{
		public CaseMediaView Media { get; init; } = new CaseMediaView();
		public CaseMediaContext Case { get; init; } = new CaseMediaContext();
	}

	public sealed record PlayerMediaResponse
	{
		public IReadOnlyList<PlayerMediaItem> Media { get; init; } = [];
	}

	public sealed record CaseMediaLinkRequest
	{
		public string? SignalKind { get; init; }
		public long? SignalId { get; init; }
	}

	public sealed record PlayerSignalsResponse
	{
		public IReadOnlyList<CaseMediaActions.PlayerSignal> Signals { get; init; } = [];
	}

	// The multipart form of an upload, for the API document only
	public sealed record CaseMediaUpload
	{
		// both or neither: without them the media belongs to the player only
		public string? SignalKind { get; init; }
		public long? SignalId { get; init; }
		public string Kind { get; init; } = "";

		// the file: a PNG, JPEG or WebP screenshot, or an MP4 or WebM video
		public string File { get; init; } = "";
		public string? Caption { get; init; }
		public long? MatchId { get; init; }

		// seconds into the game
		public double? AtS { get; init; }
	}

	// CaseMedia:store picks where the files go:
	// - match_data (default): the match data bucket (MatchData:s3_*), under the private prefix case-media/. Nothing there is made public,
	//   and a read is a 302 to a signed link that lives 5 minutes (CaseMedia:signed_links false sends the bytes through the service instead).
	//   Uploads are off while MatchData:upload_match_data is false.
	// - disk: files under CaseMedia:disk_path, sent by the service, for a single host or development.
	// CaseMedia:max_screenshot_bytes (default 8 MiB) and CaseMedia:max_video_bytes (default 64 MiB) cap the files.
	public sealed class CaseMediaSettings
	{
		public const string Prefix = "case-media/";
		public const long DefaultMaxScreenshotBytes = 8L * 1024 * 1024;
		public const long DefaultMaxVideoBytes = 64L * 1024 * 1024;
		public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);

		private readonly Func<IMatchDataStore?> m_store;

		public CaseMediaSettings(Func<IMatchDataStore?> store, long maxScreenshotBytes = DefaultMaxScreenshotBytes, long maxVideoBytes = DefaultMaxVideoBytes, bool signedLinks = true)
		{
			m_store = store;
			MaxScreenshotBytes = maxScreenshotBytes;
			MaxVideoBytes = maxVideoBytes;
			SignedLinks = signedLinks;
		}

		// Without a store the media of a case still list, but nothing can be added or read
		public static CaseMediaSettings Off { get; } = new CaseMediaSettings(() => null);

		public IMatchDataStore? Store => m_store();

		public long MaxScreenshotBytes { get; }
		public long MaxVideoBytes { get; }
		public bool SignedLinks { get; }

		public long MaxBytesOf(string kind) => kind == CaseMediaKinds.Video ? MaxVideoBytes : MaxScreenshotBytes;

		public static CaseMediaSettings Read(IConfiguration config)
		{
			IConfigurationSection section = config.GetSection("CaseMedia");
			long screenshots = section.GetValue<long?>("max_screenshot_bytes") ?? DefaultMaxScreenshotBytes;
			long videos = section.GetValue<long?>("max_video_bytes") ?? DefaultMaxVideoBytes;
			if (screenshots <= 0 || videos <= 0 || videos > 1024L * 1024 * 1024)
			{
				throw new InvalidOperationException("CaseMedia:max_screenshot_bytes and CaseMedia:max_video_bytes must be positive, and at most 1 GiB.");
			}
			bool signed = section.GetValue<bool?>("signed_links") ?? true;
			string store = section.GetValue<string>("store") ?? "match_data";
			switch (store)
			{
				case "match_data":
					return new CaseMediaSettings(() => S3CredentialManager.Store, screenshots, videos, signed);
				case "disk":
					string? path = section.GetValue<string>("disk_path");
					if (String.IsNullOrWhiteSpace(path))
					{
						throw new InvalidOperationException("CaseMedia:store disk needs CaseMedia:disk_path.");
					}
					DiskObjectStore disk = new(path);
					return new CaseMediaSettings(() => disk, screenshots, videos, signed);
				default:
					throw new InvalidOperationException($"CaseMedia:store must be match_data or disk, not {store}.");
			}
		}
	}

	public static class CaseMediaActions
	{
		public const double MaxSeconds = 24 * 3600;

		// The type comes from the file's first bytes, never from its name or the browser's word: a screenshot is a PNG, JPEG or
		// WebP, a video an MP4 (ISO base media) or WebM
		public static (string Kind, string ContentType, string Extension)? Sniff(ReadOnlySpan<byte> head)
		{
			if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
			{
				return (CaseMediaKinds.Screenshot, "image/png", "png");
			}
			if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
			{
				return (CaseMediaKinds.Screenshot, "image/jpeg", "jpg");
			}
			if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WEBP"u8))
			{
				return (CaseMediaKinds.Screenshot, "image/webp", "webp");
			}
			if (head.Length >= 12 && head.Slice(4, 4).SequenceEqual("ftyp"u8))
			{
				return (CaseMediaKinds.Video, "video/mp4", "mp4");
			}
			// an EBML header whose document type is webm (Matroska files that are not WebM are refused)
			if (head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3 && head[..Math.Min(head.Length, 64)].IndexOf("webm"u8) > 0)
			{
				return (CaseMediaKinds.Video, "video/webm", "webm");
			}
			return null;
		}

		public static Failure TooLarge(string field, long max) => Result.Fail(RestCodes.TooLarge, new { Field = field, Max = max });

		public static string FileUrl(long id) => $"/api/v1/admin/case-media/{id}/file";

		public static CaseMediaView ViewOf(PlayerCards cards, CaseMedia media, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new CaseMediaView
		{
			Id = media.ID,
			SignalKind = media.SignalKind,
			SignalId = media.SignalID,
			Kind = media.Kind,
			Url = FileUrl(media.ID),
			ContentType = media.ContentType,
			SizeBytes = media.SizeBytes,
			Caption = media.Caption,
			MatchId = media.MatchID > 0 ? media.MatchID : null,
			AtS = media.AtS,
			Source = media.Source,
			ExternalMediaId = media.ExternalMediaID,
			AddedAt = media.AddedAt,
			AddedByKind = media.AddedByKind,
			AddedBy = media.AddedByKind == AuditActorKinds.User && media.AddedByID is long by ? cards.StaffOf(by, names) : null
		};

		public sealed record PlayerSignal
		{
			public string Kind { get; init; } = "";
			public long Id { get; init; }
			public DateTime At { get; init; }
			public bool Waiting { get; init; }
			[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
			public long? CaseId { get; init; }
			[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
			public long? MatchId { get; init; }
			[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
			public string? Category { get; init; }
		}

		public const int MaxSignalsListed = 100;

		// Reads the optional fields of an upload; the failure names the field
		public static Failure? ReadFields(IFormCollection form, out string? caption, out long matchID, out double? atS)
		{
			caption = null;
			matchID = 0;
			atS = null;
			string? rawCaption = form["caption"].FirstOrDefault();
			if (rawCaption != null && rawCaption.Length > CaseMediaConfiguration.CaptionMaxLength)
			{
				return Result.Invalid("caption");
			}
			string cleaned = TextSanitizer.Clean(rawCaption, CaseMediaConfiguration.CaptionMaxLength).Trim();
			caption = cleaned.Length == 0 ? null : cleaned;
			string? rawMatch = form["match_id"].FirstOrDefault();
			if (!String.IsNullOrWhiteSpace(rawMatch) && (!Int64.TryParse(rawMatch, NumberStyles.None, CultureInfo.InvariantCulture, out matchID) || matchID <= 0))
			{
				return Result.Invalid("match_id");
			}
			string? rawAt = form["at_s"].FirstOrDefault();
			if (!String.IsNullOrWhiteSpace(rawAt))
			{
				if (!Double.TryParse(rawAt, NumberStyles.Float, CultureInfo.InvariantCulture, out double at) || !Double.IsFinite(at) || at < 0 || at > MaxSeconds)
				{
					return Result.Invalid("at_s");
				}
				atS = at;
			}
			return null;
		}
	}

	// Staff add, read and remove the videos and screenshots of a case. A report's media is for any staff member, the other kinds need
	// anticheat.review: the same rule as reading and deciding the signal itself.
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class CaseMediaController : ControllerBase
	{
		private readonly CaseMediaService m_media;
		private readonly IAuthorizationService m_authorization;
		private readonly CaseMediaSettings m_settings;

		public CaseMediaController(CaseMediaService media, IAuthorizationService authorization)
		{
			m_media = media;
			m_authorization = authorization;
			m_settings = media.Settings;
		}

		// a person: a service account token reviews no signals
		private long? Account => RoleRules.AccountOf(CallerActors.Of(User));

		private async Task<bool> MayWorkAsync(string signalKind) => Account != null && (CaseSignalKinds.NeedsAntiCheatReview(signalKind)
			? (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded
			: await StaffAccess.HasAnyAsync(m_authorization, User, PermissionGroups.Moderate));

		// may work some signal kind, as the case pages
		private async Task<bool> MayWorkAnyAsync() => await MayWorkAsync(CaseSignalKinds.Report) || await MayWorkAsync(CaseSignalKinds.RuleMatch);

		// a media of the player only is for anyone who works cases
		private Task<bool> MayWorkOnAsync(string? signalKind) => signalKind == null ? MayWorkAnyAsync() : MayWorkAsync(signalKind);

		private async Task<List<string>> WorkableKindsAsync()
		{
			List<string> kinds = new();
			foreach (string signalKind in CaseSignalKinds.All)
			{
				if (await MayWorkAsync(signalKind))
				{
					kinds.Add(signalKind);
				}
			}
			return kinds;
		}

		private static Failure Forbidden(string? signalKind) =>
			Result.Forbidden(signalKind != null && CaseSignalKinds.NeedsAntiCheatReview(signalKind) ? Permissions.AnticheatReview : Permissions.ModerationKick);

		private static IActionResult TooLarge(string field, long max) => RestResults.Fail(CaseMediaActions.TooLarge(field, max));

		private static IActionResult Fail<T>(Result<T> result) where T : class => RestResults.Fail(new Failure(result.Code!, result.Params!));

		[EndpointSummary("Adds a video or screenshot to a signal of the player's case, or to the player only.")]
		[EndpointDescription("A multipart/form-data body: signal_kind and signal_id name a signal of the player (leave both out for a media of the player only, at most 200), kind is screenshot or video, file is a PNG, JPEG or WebP screenshot or an MP4 or WebM video (the type is read from the file's first bytes). "
			+ "Optional: caption, match_id and at_s (seconds into the game). 413 past CaseMedia:max_screenshot_bytes or max_video_bytes, or past 50 media on one signal. 503 while no store is configured.")]
		[ProducesResponseType<CaseMediaView>(StatusCodes.Status201Created)]
		[RequirePermission(PermissionGroups.Cases)]
		[ApiRequestBody(typeof(CaseMediaUpload))]
		[DisableRequestSizeLimit]
		[HttpPost("~/api/v1/admin/players/{userID:long}/case/media")]
		[HttpPost("~/api/v1/admin/players/{userID:long}/media")]
		public async Task<IActionResult> Add(long userID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			IMatchDataStore? store = m_settings.Store;
			if (store == null)
			{
				return RestResults.Fail(RestCodes.ServiceUnavailable, new { Field = "store" });
			}
			if (!Request.HasFormContentType)
			{
				return RestResults.Invalid("body");
			}

			// the largest file plus room for the other fields; the per-kind cap is checked below
			long limit = Math.Max(m_settings.MaxVideoBytes, m_settings.MaxScreenshotBytes) + 64 * 1024;
			if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
			{
				bodySize.MaxRequestBodySize = limit;
			}
			if (Request.ContentLength > limit)
			{
				return TooLarge("file", m_settings.MaxVideoBytes);
			}
			IFormCollection form;
			try
			{
				HttpContext.Features.Set<IFormFeature>(new FormFeature(Request, new FormOptions { MultipartBodyLengthLimit = limit, ValueCountLimit = 32 }));
				form = await Request.ReadFormAsync(cancellationToken);
			}
			catch (InvalidDataException)
			{
				return TooLarge("file", m_settings.MaxVideoBytes);
			}
			catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
			{
				return TooLarge("file", m_settings.MaxVideoBytes);
			}

			string? signalKind = form["signal_kind"].FirstOrDefault();
			string? rawSignalID = form["signal_id"].FirstOrDefault();
			signalKind = String.IsNullOrEmpty(signalKind) ? null : signalKind;
			long signalID = 0;
			if (signalKind != null || !String.IsNullOrEmpty(rawSignalID))
			{
				if (!CaseSignalKinds.IsKnown(signalKind))
				{
					return RestResults.Invalid("signal_kind");
				}
				if (!Int64.TryParse(rawSignalID, NumberStyles.None, CultureInfo.InvariantCulture, out signalID) || signalID <= 0)
				{
					return RestResults.Invalid("signal_id");
				}
			}
			if (!await MayWorkOnAsync(signalKind))
			{
				return RestResults.Fail(Forbidden(signalKind));
			}
			string? kind = form["kind"].FirstOrDefault();
			if (!CaseMediaKinds.IsKnown(kind))
			{
				return RestResults.Invalid("kind");
			}
			if (CaseMediaActions.ReadFields(form, out string? caption, out long matchID, out double? atS) is Failure invalid)
			{
				return RestResults.Fail(invalid);
			}
			IFormFile? file = form.Files.GetFile("file");
			if (file == null || file.Length == 0)
			{
				return RestResults.Invalid("file");
			}
			long max = m_settings.MaxBytesOf(kind!);
			if (file.Length > max)
			{
				return TooLarge("file", max);
			}
			byte[] bytes = new byte[file.Length];
			await using (Stream read = file.OpenReadStream())
			{
				await read.ReadExactlyAsync(bytes, cancellationToken);
			}
			if (CaseMediaActions.Sniff(bytes) is not { } type || type.Kind != kind)
			{
				return RestResults.Invalid("file");
			}

			var upload = new NewCaseMedia(userID, signalKind, signalID, type.Kind, type.ContentType, type.Extension, bytes, caption, matchID, atS);
			Result<CaseMediaView> added = await m_media.AddAsync(store, upload, CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), cancellationToken);
			return added.Ok ? RestResults.Created(added.Data!) : Fail(added);
		}

		[EndpointSummary("Reads the file of a case video or screenshot.")]
		[EndpointDescription("The file is private. With a bucket that signs links the answer is a 302 to a link that lives 5 minutes, otherwise the file itself (ranges allowed). 503 while no store is configured.")]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/case-media/{mediaID:long}/file")]
		public async Task<IActionResult> File(long mediaID)
		{
			// not audited: a page loads up to 24 thumbnails and a video player sends range requests; the list read that led here is (case_media_view, case_view)
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			CaseMedia? media = await m_media.GetAsync(mediaID, cancellationToken);
			if (media == null)
			{
				return RestResults.NotFound("media");
			}
			if (!await MayWorkOnAsync(media.SignalKind))
			{
				return RestResults.Fail(Forbidden(media.SignalKind));
			}
			IMatchDataStore? store = m_settings.Store;
			if (store == null)
			{
				return RestResults.Fail(RestCodes.ServiceUnavailable, new { Field = "store" });
			}
			Response.Headers["X-Content-Type-Options"] = "nosniff";
			Response.Headers["Referrer-Policy"] = "no-referrer";
			if (m_settings.SignedLinks && await store.SignedReadUrlAsync(media.ObjectKey, media.ContentType, CaseMediaSettings.LinkLifetime, cancellationToken) is string link)
			{
				Response.Headers.CacheControl = "private, no-store";
				return Redirect(link);
			}
			// a store that reads as a stream sends only the range asked for, the others hand over the whole file
			Stream? stream = await store.OpenReadAsync(media.ObjectKey, cancellationToken);
			StoredObject? stored = stream == null ? await store.GetAsync(media.ObjectKey, cancellationToken) : null;
			if (stream == null && stored == null)
			{
				return RestResults.NotFound("file");
			}
			Response.Headers.CacheControl = "private, max-age=600";
			Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
			Response.Headers.ContentDisposition = "inline";
			return stream != null ? File(stream, media.ContentType, enableRangeProcessing: true) : File(stored!.Bytes, media.ContentType, enableRangeProcessing: true);
		}

		[EndpointSummary("Lists the videos and screenshots kept about the player, newest first, with the state of the case that holds each.")]
		[EndpointDescription("kind narrows to video or screenshot. Paged (page, per_page up to 100, X-Total). A media is deleted 90 days after the sanction of its case ended; without a sanction 90 days after the case closed, "
			+ "and without a case 90 days after it was added, unless its signal still waits. Until then closing a case, lifting a sanction and the purge of resolved reports keep it listed. "
			+ "A report's media is listed for any staff member, the other kinds for anticheat.review. Every call is in the audit log (case_media_view).")]
		[ProducesResponseType<PlayerMediaResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[ApiQueryParameter("kind", "string", "video or screenshot", Enum = ["video", "screenshot"])]
		[HttpGet("~/api/v1/admin/players/{userID:long}/media")]
		public async Task<IActionResult> History(long userID, [FromQuery] string? kind)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			List<string> kinds = await WorkableKindsAsync();
			if (kinds.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			if (kind != null && !CaseMediaKinds.IsKnown(kind))
			{
				return RestResults.Invalid("kind");
			}
			(OffsetPage page, Failure? invalid) = Paging.ReadOffset(Request);
			if (invalid != null)
			{
				return RestResults.Fail(invalid.Value);
			}
			Result<PlayerMediaPage> read = await m_media.HistoryAsync(CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), userID, kinds, kind, page, cancellationToken);
			if (!read.Ok)
			{
				return Fail(read);
			}
			Paging.WriteOffsetHeaders(HttpContext, page, read.Data!.Total);
			return RestResults.Ok(new PlayerMediaResponse { Media = read.Data.Items });
		}

		[EndpointSummary("Lists the player's open and past signals that a media can be linked to, newest first.")]
		[EndpointDescription("At most 100. Only the signal kinds the caller works: reports for any staff member, the other kinds for anticheat.review. Every call is in the audit log (case_media_view).")]
		[ProducesResponseType<PlayerSignalsResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/media/signals")]
		public async Task<IActionResult> Signals(long userID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			List<string> kinds = await WorkableKindsAsync();
			if (kinds.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			Result<PlayerSignalsResponse> read = await m_media.SignalsAsync(CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), userID, kinds, cancellationToken);
			return read.Ok ? RestResults.Ok(read.Data!) : Fail(read);
		}

		[EndpointSummary("Links a video or screenshot of the player only to one of the player's signals.")]
		[EndpointDescription("The media then shows on the case of that signal. 409 when it is already linked; a linked media is not moved.")]
		[ProducesResponseType<CaseMediaView>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Cases)]
		[ApiRequestBody(typeof(CaseMediaLinkRequest))]
		[HttpPost("~/api/v1/admin/case-media/{mediaID:long}/link")]
		public async Task<IActionResult> Link(long mediaID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			CaseMediaLinkRequest? request;
			try
			{
				request = await System.Text.Json.JsonSerializer.DeserializeAsync<CaseMediaLinkRequest>(Request.Body, ApiResults.Json, cancellationToken);
			}
			catch (System.Text.Json.JsonException)
			{
				return RestResults.Invalid("body");
			}
			if (request == null || !CaseSignalKinds.IsKnown(request.SignalKind))
			{
				return RestResults.Invalid("signal_kind");
			}
			if (request.SignalId is not > 0)
			{
				return RestResults.Invalid("signal_id");
			}
			if (!await MayWorkAsync(request.SignalKind!))
			{
				return RestResults.Fail(Forbidden(request.SignalKind));
			}
			Result<CaseMediaView> linked = await m_media.LinkAsync(CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), mediaID, request.SignalKind!, request.SignalId.Value, cancellationToken);
			return linked.Ok ? RestResults.Ok(linked.Data!) : Fail(linked);
		}

		[EndpointSummary("Removes a video or screenshot from a case, with its file.")]
		[EndpointDescription("The staff member who added the media removes it; anyone else also needs sanctions.delete (403 with that permission).")]
		[RequirePermission(PermissionGroups.Cases)]
		[HttpDelete("~/api/v1/admin/case-media/{mediaID:long}")]
		public async Task<IActionResult> Delete(long mediaID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			Result<Empty> deleted = await m_media.DeleteAsync(CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), mediaID,
				async signalKind => await MayWorkOnAsync(signalKind) ? null : Forbidden(signalKind),
				async permission => (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(permission))).Succeeded ? null : Result.Forbidden(permission), cancellationToken);
			return deleted.Ok ? NoContent() : Fail(deleted);
		}
	}
}
