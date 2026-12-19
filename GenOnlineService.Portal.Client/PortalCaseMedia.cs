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
using System.Text.Json;

namespace GenOnlineService.Portal.Client
{
	// A video or screenshot on a signal of a case. url is an address of the service, which checks the staff session before it sends the file
	public sealed record PortalCaseMedia
	{
		public long Id { get; init; }
		public string? SignalKind { get; init; }
		public long? SignalId { get; init; }
		public string Kind { get; init; } = "";
		public string Url { get; init; } = "";
		public string ContentType { get; init; } = "";
		public long SizeBytes { get; init; }
		public string? Caption { get; init; }
		public long? MatchId { get; init; }
		public double? AtS { get; init; }
		public string Source { get; init; } = "";
		public string? ExternalMediaId { get; init; }
		public DateTime AddedAt { get; init; }
		public string AddedByKind { get; init; } = "";
		public PortalMember? AddedBy { get; init; }
	}

	// Where a media of the player's history stands: waiting (its signal is in review), closed (a case decided it), reviewed or unknown
	public sealed record PortalCaseMediaContext
	{
		public string Status { get; init; } = "";
		public long? CaseId { get; init; }
		public string? Outcome { get; init; }
		public DateTime? ClosedAt { get; init; }
		public long? SanctionId { get; init; }
		public string? SanctionType { get; init; }
		public string? SanctionState { get; init; }
	}

	public sealed record PortalPlayerMediaItem
	{
		public PortalCaseMedia Media { get; init; } = new PortalCaseMedia();
		public PortalCaseMediaContext Case { get; init; } = new PortalCaseMediaContext();
	}

	// A signal of the player that a media can be linked to
	public sealed record PortalPlayerSignal
	{
		public string Kind { get; init; } = "";
		public long Id { get; init; }
		public DateTime At { get; init; }
		public bool Waiting { get; init; }
		public long? CaseId { get; init; }
		public long? MatchId { get; init; }
		public string? Category { get; init; }
	}

	public sealed record PortalPlayerSignals
	{
		public IReadOnlyList<PortalPlayerSignal> Signals { get; init; } = [];
	}

	public sealed record PortalPlayerMediaList
	{
		public IReadOnlyList<PortalPlayerMediaItem> Media { get; init; } = [];
	}

	// The fields of an upload next to the file
	public sealed record PortalCaseMediaUpload
	{
		// null for a media of the player only
		public string? SignalKind { get; init; }
		public long? SignalId { get; init; }
		public string Kind { get; init; } = PortalCaseMediaKinds.Screenshot;
		public string? Caption { get; init; }
		public long? MatchId { get; init; }
		public double? AtS { get; init; }
	}

	// One picture or video for the lightbox
	public sealed record PortalLightboxItem(bool Video, string Url, string Title, string? Detail);

	public static class PortalCaseMediaKinds
	{
		public const string Video = "video";
		public const string Screenshot = "screenshot";

		public static string Title(string kind, int count) => kind == Video ? (count == 1 ? "video" : "videos") : (count == 1 ? "screenshot" : "screenshots");

		// what the file picker offers; the service reads the real type from the file
		public static string Accept(string kind) => kind == Video ? "video/mp4,video/webm,.mp4,.webm" : "image/png,image/jpeg,image/webp,.png,.jpg,.jpeg,.webp";
	}

	public static class PortalCaseMediaText
	{
		// m:ss, or h:mm:ss past an hour
		public static string InGame(double seconds)
		{
			TimeSpan at = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
			return at.TotalHours >= 1 ? $"{(int)at.TotalHours}:{at.Minutes:00}:{at.Seconds:00}" : $"{at.Minutes}:{at.Seconds:00}";
		}

		// 12:34, 1:02:03 or plain seconds; null for an empty field, false for one that is not a time
		public static bool TryParseInGame(string? text, out double? seconds)
		{
			seconds = null;
			if (String.IsNullOrWhiteSpace(text))
			{
				return true;
			}
			string[] parts = text.Trim().Split(':');
			if (parts.Length > 3 || parts.Any(p => p.Length == 0 || !p.All(Char.IsAsciiDigit)))
			{
				return false;
			}
			double total = 0;
			for (int i = 0; i < parts.Length; ++i)
			{
				if (!Int32.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int value) || (i > 0 && value >= 60))
				{
					return false;
				}
				total = total * 60 + value;
			}
			if (total > 24 * 3600)
			{
				return false;
			}
			seconds = total;
			return true;
		}

		public static string Title(PortalCaseMedia media) => !String.IsNullOrEmpty(media.Caption) ? media.Caption : media.Kind == PortalCaseMediaKinds.Video ? "Video" : "Screenshot";

		public static string Detail(PortalCaseMedia media) => String.Join(" · ", new[]
		{
			media.MatchId is long match ? "match " + match.ToString(CultureInfo.InvariantCulture) : null,
			media.AtS is double at ? "at " + InGame(at) : null,
			"added by " + AddedBy(media)
		}.Where(s => s != null));

		// Open or closed, and what the case decided, in a few words
		public static string StateOf(PortalCaseMediaContext context) => context.Status switch
		{
			"waiting" => "Open case",
			"closed" => "Closed · " + OutcomeOf(context),
			"open" => "Open case",
			"reviewed" => "Closed · reviewed outside a case",
			"unlinked" => "Not linked to a case",
			_ => "Signal no longer kept"
		};

		public static string OutcomeOf(PortalCaseMediaContext context)
		{
			if (context.Outcome != "sanctioned")
			{
				return context.Outcome == "elsewhere" ? "handled elsewhere" : "no action";
			}
			string what = context.SanctionType ?? "sanction";
			return context.SanctionState switch
			{
				"lifted" => $"{what}, later lifted",
				"expired" => $"{what}, ended",
				"deleted" => $"{what}, record later removed",
				"active" => $"{what}, active",
				_ => "sanctioned"
			};
		}

		// the badge tone of the state: open cases stand out, lifted or removed sanctions are muted
		public static string ToneOf(PortalCaseMediaContext context) => context.Status switch
		{
			"waiting" or "open" => "open",
			"closed" when context.Outcome == "sanctioned" && context.SanctionState is "active" => "sanctioned",
			"closed" when context.Outcome == "sanctioned" => "ended",
			_ => "closed"
		};

		public static string AddedBy(PortalCaseMedia media) => media.AddedBy?.FullName ?? (media.AddedByKind == "service_account" ? "a service account" : "the service");

		// How long a media is kept, in one sentence for the profile list and the case upload dialog
		public const string Retention = "A video or screenshot is deleted 90 days after the sanction of its case ended; without a sanction 90 days after the case closed, and without a case 90 days after it was added.";

		// The host's rule for a delete: the staff member who added the media, or anyone who may delete sanction records
		public static bool MayRemove(PortalCaseMedia media, PortalSessionInfo? session) =>
			session != null && (session.Can(PermissionNames.SanctionsDelete) || (media.AddedByKind == "user" && media.AddedBy?.Id == session.UserId));

		// The host's refusal of an upload as a sentence
		public static string UploadError(PortalError failure, string kind)
		{
			string? field = failure.Params is JsonElement p && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("field", out JsonElement f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
			long? max = failure.Params is JsonElement q && q.ValueKind == JsonValueKind.Object && q.TryGetProperty("max", out JsonElement m) && m.ValueKind == JsonValueKind.Number ? m.GetInt64() : null;
			return (failure.Error, field) switch
			{
				("payload_too_large", "player") => $"This player holds the most unlinked media allowed ({max}). Link or remove one first.",
				("payload_too_large", "signal") => $"This signal holds the most media allowed ({max}). Remove one first.",
				("payload_too_large", _) => max is long bytes ? $"The file is larger than {PortalText.Bytes(bytes)}." : "The file is too large.",
				("invalid_argument", "file") => kind == PortalCaseMediaKinds.Video ? "The file is not an MP4 or WebM video." : "The file is not a PNG, JPEG or WebP image.",
				("invalid_argument", "caption") => "The caption is too long.",
				("invalid_argument", "match_id") => "The match id is not valid.",
				("invalid_argument", "at_s") => "The time in the game is not valid.",
				("service.unavailable", _) => "Uploads are off: the service has no storage for case media.",
				("413", _) => "The file is too large.",
				_ => PortalText.Error(failure.Error)
			};
		}
	}
}
