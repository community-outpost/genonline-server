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
using GenOnlineService.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json.Serialization;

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

		public static string FileUrl(long id) => $"/api/v1/admin/case-media/{id}/file";

		public static CaseMediaView ViewOf(CaseMedia media, IReadOnlyDictionary<long, (string Name, int Tag)> names) => new CaseMediaView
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
			AddedBy = media.AddedByKind == AuditActorKinds.User && media.AddedByID is long by ? RealtimeMembers.Of(by, names) : null
		};

		public sealed record SignalState(long UserID, long? CaseID, bool Waiting);

		// The owner, deciding case and review state of signals of one kind; a purged signal is missing
		public static async Task<Dictionary<long, SignalState>> SignalStatesAsync(AppDbContext db, string kind, long[] ids, CancellationToken cancellationToken) => kind switch
		{
			CaseSignalKinds.Report => await db.PlayerReports.AsNoTracking().Where(r => ids.Contains(r.ID))
				.ToDictionaryAsync(r => r.ID, r => new SignalState(r.ReportedUserID, r.CaseID, r.Status == PlayerReportStatuses.Open), cancellationToken),
			CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches.AsNoTracking().Where(m => ids.Contains(m.ID))
				.ToDictionaryAsync(m => m.ID, m => new SignalState(m.UserID, m.CaseID, m.ReviewState == GenOnlineService.Rules.RuleReviewStates.Pending), cancellationToken),
			_ => await Database.AntiCheatReviews.Rows(db, kind).Where(r => ids.Contains(r.ReportID))
				.ToDictionaryAsync(r => r.ReportID, r => new SignalState(r.UserID, r.CaseID, r.ReviewedAt == null), cancellationToken)
		};

		// Every media of the player on signals of the kinds, newest first, with the state of its signal and case. The rows outlive the case
		// close, the lift of the sanction and the purge of the signal row, until CaseMediaStore.PurgeExpired deletes them 90 days after what
		// holds them ended.
		public static async Task<(int Total, List<PlayerMediaItem> Items)> HistoryAsync(AppDbContext db, long userID, IReadOnlyCollection<string> signalKinds, string? kind, int skip, int take, CancellationToken cancellationToken)
		{
			IQueryable<CaseMedia> query = db.CaseMedia.AsNoTracking().Where(m => m.UserID == userID && (m.SignalKind == null || signalKinds.Contains(m.SignalKind)));
			if (kind != null)
			{
				query = query.Where(m => m.Kind == kind);
			}
			int total = await query.CountAsync(cancellationToken);
			List<CaseMedia> rows = await query.OrderByDescending(m => m.AddedAt).ThenByDescending(m => m.ID).Skip(skip).Take(take).ToListAsync(cancellationToken);

			Dictionary<(string, long), SignalState> signals = new();
			foreach (IGrouping<string, CaseMedia> group in rows.Where(m => m.SignalKind != null).GroupBy(m => m.SignalKind!))
			{
				foreach ((long id, SignalState state) in await SignalStatesAsync(db, group.Key, group.Select(m => m.SignalID!.Value).Distinct().ToArray(), cancellationToken))
				{
					signals[(group.Key, id)] = state;
				}
			}
			long?[] caseIDs = rows.Select(m => m.CaseID ?? SignalOf(signals, m)?.CaseID).Where(id => id != null).Distinct().ToArray();
			Dictionary<long, ModerationCase> cases = caseIDs.Length == 0 ? [] : await db.ModerationCases.AsNoTracking().Where(c => caseIDs.Contains(c.ID)).ToDictionaryAsync(c => c.ID, cancellationToken);
			long?[] sanctionIDs = cases.Values.Select(c => c.SanctionID).Where(id => id != null).Distinct().ToArray();
			Dictionary<long, Sanction> sanctions = sanctionIDs.Length == 0 ? [] : await db.Sanctions.AsNoTracking().Where(s => sanctionIDs.Contains(s.ID)).ToDictionaryAsync(s => s.ID, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, rows.Where(m => m.AddedByKind == AuditActorKinds.User && m.AddedByID > 0).Select(m => m.AddedByID!.Value).ToHashSet());

			DateTime now = DateTime.UtcNow;
			List<PlayerMediaItem> items = new();
			foreach (CaseMedia media in rows)
			{
				SignalState? signal = SignalOf(signals, media);
				long? caseID = media.CaseID ?? signal?.CaseID;
				CaseMediaContext context;
				if (caseID is long id && cases.TryGetValue(id, out ModerationCase? decided))
				{
					Sanction? sanction = decided.SanctionID is long sid ? sanctions.GetValueOrDefault(sid) : null;
					context = new CaseMediaContext
					{
						Status = decided.Status == ModerationCaseStatuses.Closed ? "closed" : "open",
						CaseId = decided.ID,
						Outcome = decided.Outcome,
						ClosedAt = decided.ClosedAt,
						SanctionId = decided.SanctionID,
						SanctionType = sanction?.Type,
						SanctionState = decided.SanctionID == null ? (decided.Outcome == ModerationCaseOutcomes.Sanctioned ? "deleted" : null) : sanction == null ? "deleted"
							: sanction.LiftedAt != null ? "lifted" : sanction.ExpiresAt != null && sanction.ExpiresAt <= now ? "expired" : "active"
					};
				}
				else
				{
					context = new CaseMediaContext { Status = media.SignalKind == null ? "unlinked" : signal == null ? "unknown" : signal.Waiting ? "waiting" : "reviewed" };
				}
				items.Add(new PlayerMediaItem { Media = ViewOf(media, names), Case = context });
			}
			return (total, items);
		}

		private static SignalState? SignalOf(Dictionary<(string, long), SignalState> signals, CaseMedia media) =>
			media.SignalKind is string kind && media.SignalID is long id ? signals.GetValueOrDefault((kind, id)) : null;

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

		// The player's open and past signals of the kinds, newest first, for linking a media to one
		public static async Task<List<PlayerSignal>> SignalsOfAsync(AppDbContext db, long userID, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
		{
			List<PlayerSignal> found = new();
			foreach (string kind in kinds)
			{
				found.AddRange(kind switch
				{
					CaseSignalKinds.Report => await db.PlayerReports.AsNoTracking().Where(r => r.ReportedUserID == userID).OrderByDescending(r => r.CreatedAt).Take(MaxSignalsListed)
						.Select(r => new PlayerSignal { Kind = kind, Id = r.ID, At = r.CreatedAt, Waiting = r.Status == PlayerReportStatuses.Open, CaseId = r.CaseID, MatchId = r.MatchID, Category = r.Category }).ToListAsync(cancellationToken),
					CaseSignalKinds.RuleMatch => await db.AutomatedRuleMatches.AsNoTracking().Where(m => m.UserID == userID && m.ReviewState != GenOnlineService.Rules.RuleReviewStates.None).OrderByDescending(m => m.MatchedAt).Take(MaxSignalsListed)
						.Select(m => new PlayerSignal { Kind = kind, Id = m.ID, At = m.MatchedAt, Waiting = m.ReviewState == GenOnlineService.Rules.RuleReviewStates.Pending, CaseId = m.CaseID }).ToListAsync(cancellationToken),
					_ => await Database.AntiCheatReviews.Rows(db, kind).Where(r => r.UserID == userID).OrderByDescending(r => r.ReportedAt).Take(MaxSignalsListed)
						.Select(r => new PlayerSignal { Kind = kind, Id = r.ReportID, At = r.ReportedAt ?? DateTime.UnixEpoch, Waiting = r.ReviewedAt == null, CaseId = r.CaseID, MatchId = r.MatchID > 0 ? r.MatchID : null }).ToListAsync(cancellationToken)
				});
			}
			return found.OrderByDescending(s => s.At).Take(MaxSignalsListed).ToList();
		}

		// The case that decided the signal, read under the player's lock of Cases.Close: a close that ran meanwhile has set it, and a close
		// that comes later waits and then finds the media row. Runs inside the caller's transaction.
		private static async Task<long?> LockedCaseOfAsync(AppDbContext db, long userID, string signalKind, long signalID, CancellationToken cancellationToken)
		{
			await Database.Cases.LockPlayer(db, userID, cancellationToken);
			return (await SignalStatesAsync(db, signalKind, [signalID], cancellationToken)).GetValueOrDefault(signalID)?.CaseID;
		}

		// Links a media of the player only to a signal of the player; the caller checked the permission for the signal kind
		public static async Task<bool> LinkAsync(AppDbContext db, CaseMedia media, string signalKind, long signalID, Database.ModerationActor actor, long? tokenID, CancellationToken cancellationToken)
		{
			long? caseID;
			await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
			{
				caseID = await LockedCaseOfAsync(db, media.UserID, signalKind, signalID, cancellationToken);
				int linked = await db.CaseMedia.Where(m => m.ID == media.ID && m.SignalKind == null)
					.ExecuteUpdateAsync(s => s.SetProperty(m => m.SignalKind, signalKind).SetProperty(m => m.SignalID, signalID).SetProperty(m => m.CaseID, caseID), cancellationToken);
				if (linked == 0)
				{
					return false;
				}
				await transaction.CommitAsync(cancellationToken);
			}
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaLink, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = signalKind, signal_id = signalID, case_id = caseID, media_id = media.ID, kind = media.Kind, token_id = tokenID
			});
			return true;
		}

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

		// The row comes after the file, so a listed media always has its file; a file whose row failed is deleted again
		public static async Task<CaseMedia> AddAsync(AppDbContext db, IMatchDataStore store, CaseMedia media, byte[] bytes, Database.ModerationActor actor, CancellationToken cancellationToken)
		{
			await store.PutAsync(media.ObjectKey, new StoredObject(bytes, media.ContentType), cancellationToken);
			try
			{
				await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
				if (media.SignalKind is string signalKind && media.SignalID is long signalID)
				{
					// the case may have closed while the file was written
					media.CaseID = await LockedCaseOfAsync(db, media.UserID, signalKind, signalID, cancellationToken) ?? media.CaseID;
				}
				db.CaseMedia.Add(media);
				await db.SaveChangesAsync(cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				db.ChangeTracker.Clear();
			}
			catch
			{
				await DeleteFileAsync(store, media, CancellationToken.None);
				throw;
			}
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaAdd, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = media.SignalKind, signal_id = media.SignalID, media_id = media.ID, kind = media.Kind, content_type = media.ContentType, size_bytes = media.SizeBytes,
				match_id = media.MatchID > 0 ? media.MatchID : (long?)null, source = media.Source, external_media_id = media.ExternalMediaID, token_id = media.AddedByTokenID
			});
			return media;
		}

		// The row goes first: a file left behind by a failed delete is private and listed nowhere
		public static async Task DeleteAsync(AppDbContext db, IMatchDataStore? store, CaseMedia media, Database.ModerationActor actor, long? tokenID, CancellationToken cancellationToken)
		{
			await db.CaseMedia.Where(m => m.ID == media.ID).ExecuteDeleteAsync(cancellationToken);
			await Database.Moderation.LogAction(db, actor, ModerationActions.CaseMediaDelete, AuditTargetKinds.User, media.UserID, null, new
			{
				signal_kind = media.SignalKind, signal_id = media.SignalID, media_id = media.ID, kind = media.Kind, caption = media.Caption, source = media.Source,
				external_media_id = media.ExternalMediaID, added_by_id = media.AddedByID, token_id = tokenID
			});
			if (store != null)
			{
				await DeleteFileAsync(store, media, cancellationToken);
			}
		}

		private static async Task DeleteFileAsync(IMatchDataStore store, CaseMedia media, CancellationToken cancellationToken)
		{
			try
			{
				await store.DeleteAsync(media.ObjectKey, cancellationToken);
			}
			catch (Exception ex)
			{
				AppLog.For(typeof(CaseMediaActions)).LogWarning("Case media {MediaID}: the file {Key} could not be deleted: {Error}", media.ID, media.ObjectKey, ex.Message);
			}
		}
	}

	// Staff add, read and remove the videos and screenshots of a case. A report's media is for any staff member, the other kinds need
	// anticheat.review: the same rule as reading and deciding the signal itself.
	[ApiController]
	[Authorize]
	[AllowSignInCookie]
	public sealed class CaseMediaController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;
		private readonly CaseMediaSettings m_settings;

		public CaseMediaController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization, IServiceProvider services)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
			m_settings = services.GetService<CaseMediaSettings>() ?? CaseMediaSettings.Off;
		}

		// a person: a service account token reviews no signals
		private long? Account => RoleRules.AccountOf(CallerActors.Of(User));

		private async Task<bool> MayWorkAsync(string signalKind) => Account != null && (CaseSignalKinds.NeedsAntiCheatReview(signalKind)
			? (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded
			: await StaffAccess.IsStaffAsync(m_authorization, User));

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

		private static IActionResult Forbidden(string? signalKind) =>
			RestResults.Fail(Result.Forbidden(signalKind != null && CaseSignalKinds.NeedsAntiCheatReview(signalKind) ? Permissions.AnticheatReview : Permissions.ModerationKick));

		private static IActionResult TooLarge(string field, long max) => RestResults.Fail(Result.Fail(RestCodes.TooLarge, new { Field = field, Max = max }));

		[EndpointSummary("Adds a video or screenshot to a signal of the player's case, or to the player only.")]
		[EndpointDescription("A multipart/form-data body: signal_kind and signal_id name a signal of the player (leave both out for a media of the player only, at most 200), kind is screenshot or video, file is a PNG, JPEG or WebP screenshot or an MP4 or WebM video (the type is read from the file's first bytes). "
			+ "Optional: caption, match_id and at_s (seconds into the game). 413 past CaseMedia:max_screenshot_bytes or max_video_bytes, or past 50 media on one signal. 503 while no store is configured.")]
		[ProducesResponseType<CaseMediaView>(StatusCodes.Status201Created)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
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
				return Forbidden(signalKind);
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMediaActions.SignalState? signal = null;
			if (signalKind != null)
			{
				signal = (await CaseMediaActions.SignalStatesAsync(db, signalKind, [signalID], cancellationToken)).GetValueOrDefault(signalID);
				if (signal == null || signal.UserID != userID)
				{
					return RestResults.NotFound("signal");
				}
				if (await Database.CaseMediaStore.CountOf(db, signalKind, signalID, cancellationToken) >= Database.CaseMediaStore.MaxPerSignal)
				{
					return TooLarge("signal", Database.CaseMediaStore.MaxPerSignal);
				}
			}
			else
			{
				if (userID <= 0 || !await Database.Users.Exists(db, userID))
				{
					return RestResults.NotFound("user");
				}
				if (await Database.CaseMediaStore.CountUnlinked(db, userID, cancellationToken) >= Database.CaseMediaStore.MaxUnlinkedPerPlayer)
				{
					return TooLarge("player", Database.CaseMediaStore.MaxUnlinkedPerPlayer);
				}
			}
			Database.ModerationActor actor = CallerActors.Of(User);
			CaseMedia media = new CaseMedia
			{
				UserID = userID,
				SignalKind = signalKind,
				SignalID = signalKind == null ? null : signalID,
				Kind = type.Kind,
				ObjectKey = $"{CaseMediaSettings.Prefix}{userID}/{Guid.NewGuid():N}.{type.Extension}",
				ContentType = type.ContentType,
				SizeBytes = bytes.LongLength,
				Caption = caption,
				MatchID = matchID,
				AtS = atS,
				Source = CaseMediaSources.Staff,
				CaseID = signal?.CaseID,
				AddedAt = DateTime.UtcNow,
				AddedByKind = actor.Kind,
				AddedByID = actor.UserID,
				AddedByTokenID = ApiTokenPrincipals.TokenID(User)
			};
			await CaseMediaActions.AddAsync(db, store, media, bytes, actor, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new HashSet<long> { actor.UserID ?? 0 });
			return RestResults.Created(CaseMediaActions.ViewOf(media, names));
		}

		[EndpointSummary("Reads the file of a case video or screenshot.")]
		[EndpointDescription("The file is private. With a bucket that signs links the answer is a 302 to a link that lives 5 minutes, otherwise the file itself (ranges allowed). 503 while no store is configured.")]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
		[HttpGet("~/api/v1/admin/case-media/{mediaID:long}/file")]
		public async Task<IActionResult> File(long mediaID)
		{
			// not audited: a page loads up to 24 thumbnails and a video player sends range requests; the list read that led here is (case_media_view, case_view)
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			CaseMedia? media;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken))
			{
				media = await db.CaseMedia.AsNoTracking().FirstOrDefaultAsync(m => m.ID == mediaID, cancellationToken);
			}
			if (media == null)
			{
				return RestResults.NotFound("media");
			}
			if (!await MayWorkOnAsync(media.SignalKind))
			{
				return Forbidden(media.SignalKind);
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
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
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
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			(int total, List<PlayerMediaItem> items) = await CaseMediaActions.HistoryAsync(db, userID, kinds, kind, page.Skip, page.PerPage, cancellationToken);
			// the list hands out the evidence, so every read is audited, as a case read is
			await Database.Moderation.LogAction(db, CallerActors.Of(User), ModerationActions.CaseMediaView, AuditTargetKinds.User, userID, null, new
			{
				list = "media", kind, page = page.Page, per_page = page.PerPage, signal_kinds = kinds, shown = items.Count, token_id = ApiTokenPrincipals.TokenID(User)
			});
			Paging.WriteOffsetHeaders(HttpContext, page, total);
			return RestResults.Ok(new PlayerMediaResponse { Media = items });
		}

		[EndpointSummary("Lists the player's open and past signals that a media can be linked to, newest first.")]
		[EndpointDescription("At most 100. Only the signal kinds the caller works: reports for any staff member, the other kinds for anticheat.review. Every call is in the audit log (case_media_view).")]
		[ProducesResponseType<PlayerSignalsResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
		[HttpGet("~/api/v1/admin/players/{userID:long}/media/signals")]
		public async Task<IActionResult> Signals(long userID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			List<string> kinds = await WorkableKindsAsync();
			if (kinds.Count == 0)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await Database.Users.Exists(db, userID))
			{
				return RestResults.NotFound("user");
			}
			List<CaseMediaActions.PlayerSignal> signals = await CaseMediaActions.SignalsOfAsync(db, userID, kinds, cancellationToken);
			await Database.Moderation.LogAction(db, CallerActors.Of(User), ModerationActions.CaseMediaView, AuditTargetKinds.User, userID, null, new
			{
				list = "signals", signal_kinds = kinds, shown = signals.Count, token_id = ApiTokenPrincipals.TokenID(User)
			});
			return RestResults.Ok(new PlayerSignalsResponse { Signals = signals });
		}

		[EndpointSummary("Links a video or screenshot of the player only to one of the player's signals.")]
		[EndpointDescription("The media then shows on the case of that signal. 409 when it is already linked; a linked media is not moved.")]
		[ProducesResponseType<CaseMediaView>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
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
				return Forbidden(request.SignalKind);
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMedia? media = await db.CaseMedia.AsNoTracking().FirstOrDefaultAsync(m => m.ID == mediaID, cancellationToken);
			if (media == null)
			{
				return RestResults.NotFound("media");
			}
			if (media.SignalKind != null)
			{
				return RestResults.Fail(Result.Fail(RestCodes.Conflict, new { Field = "media" }));
			}
			long signalID = request.SignalId.Value;
			CaseMediaActions.SignalState? signal = (await CaseMediaActions.SignalStatesAsync(db, request.SignalKind!, [signalID], cancellationToken)).GetValueOrDefault(signalID);
			if (signal == null || signal.UserID != media.UserID)
			{
				return RestResults.NotFound("signal");
			}
			if (await Database.CaseMediaStore.CountOf(db, request.SignalKind!, signalID, cancellationToken) >= Database.CaseMediaStore.MaxPerSignal)
			{
				return TooLarge("signal", Database.CaseMediaStore.MaxPerSignal);
			}
			if (!await CaseMediaActions.LinkAsync(db, media, request.SignalKind!, signalID, CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), cancellationToken))
			{
				return RestResults.Fail(Result.Fail(RestCodes.Conflict, new { Field = "media" }));
			}
			CaseMedia linked = (await db.CaseMedia.AsNoTracking().FirstAsync(m => m.ID == mediaID, cancellationToken));
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, new HashSet<long> { linked.AddedByID ?? 0 });
			return RestResults.Ok(CaseMediaActions.ViewOf(linked, names));
		}

		[EndpointSummary("Removes a video or screenshot from a case, with its file.")]
		[EndpointDescription("The staff member who added the media removes it; anyone else also needs sanctions.delete (403 with that permission).")]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan, Permissions.AnticheatReview)]
		[HttpDelete("~/api/v1/admin/case-media/{mediaID:long}")]
		public async Task<IActionResult> Delete(long mediaID)
		{
			CancellationToken cancellationToken = HttpContext.RequestAborted;
			if (!await MayWorkAnyAsync())
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(cancellationToken);
			CaseMedia? media = await db.CaseMedia.AsNoTracking().FirstOrDefaultAsync(m => m.ID == mediaID, cancellationToken);
			if (media == null)
			{
				return RestResults.NotFound("media");
			}
			if (!await MayWorkOnAsync(media.SignalKind))
			{
				return Forbidden(media.SignalKind);
			}
			// evidence goes for good: the one who added it takes it back, anyone else needs the right to delete sanction records
			bool own = media.AddedByKind == AuditActorKinds.User && media.AddedByID != null && media.AddedByID == Account;
			if (!own && !(await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.SanctionsDelete))).Succeeded)
			{
				return RestResults.Fail(Result.Forbidden(Permissions.SanctionsDelete));
			}
			await CaseMediaActions.DeleteAsync(db, m_settings.Store, media, CallerActors.Of(User), ApiTokenPrincipals.TokenID(User), cancellationToken);
			return NoContent();
		}
	}
}
