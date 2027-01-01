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

using GenOnlineService;
using Microsoft.EntityFrameworkCore;		
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Primitives;
using System.Text.Json;

public class AnticheatModuleReport
{
	public Int64 ReportId { get; set; }
	public Int64 UserId { get; set; }
	public Int64 MatchId { get; set; }
	public string ModuleName { get; set; } = null!;
	public string ModulePath { get; set; } = null!;
	public Int64 ModuleSize { get; set; }
	// null for rows stored before the column existed; the lists then show the match start
	public DateTime? CreatedAt { get; set; }

	public DateTime? ReviewedAt { get; set; }
	public Int64? ReviewedBy { get; set; }

	// null while waiting, for rows reviewed before cases existed and, with ReviewedBy also null, for rows CloseAllowedModules closed
	public Int64? CaseID { get; set; }
}

public readonly record struct AcModuleReport(string ModuleName, string ModulePath, int ModuleSize);

// Directories are compared without the drive letter, lower case with forward slashes, as the hub cleans module paths
internal static class AntiCheatModuleAllowList
{
	// Windows, its side by side store and the driver store, where every GPU, audio and input driver loads from
	public static readonly IReadOnlyList<string> DefaultDirectories =
	[
		"/windows/system32",
		"/windows/syswow64",
		"/windows/winsxs",
		"/windows/microsoft.net",
	];

	// Overlays that hook the game, each only from the folder its vendor installs it to
	public static readonly IReadOnlyList<(string Module, string DirectoryPart)> DefaultOverlays =
	[
		("gameoverlayrenderer.dll", "/steam"),
		("discordhook.dll", "/discord/"),
		("rtsshooks.dll", "/rivatuner statistics server"),
		("graphics-hook32.dll", "/obs-studio/"),
	];

	// Files of the game and of Steam, each only from the folder it is installed to. A name listed here is never allowed by
	// allowed_modules alone. steam_api.dll is missing because it lies in the game folder, which players put anywhere.
	// shortcut: a player can write to these folders, so a renamed cheat inside one still passes; compare file hashes if that is abused
	public static readonly IReadOnlyDictionary<string, string> GameFolders = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["genonline_zerohour.exe"] = "/genonline/",
		["genonline_generals.exe"] = "/genonline/",
		["discord-rpc.dll"] = "/genonline/",
		["genonline_eos.dll"] = "/genonline/",
		["eossdk-win32-shipping.dll"] = "/genonline/",
		["steamclient.dll"] = "/steam/",
		["steam.dll"] = "/steam/",
		["tier0_s.dll"] = "/steam/",
		["vstdlib_s.dll"] = "/steam/",
		["cserhelper.dll"] = "/steam/",
	};

	internal sealed class Snapshot
	{
		public string[] Modules = Array.Empty<string>();
		public string[] Paths = Array.Empty<string>();
	}

	private static readonly object s_lock = new();
	private static volatile Snapshot? s_snapshot = null;
	private static IDisposable? s_reloadRegistration = null;

	private static Snapshot? GetSnapshot()
	{
		Snapshot? snapshot = s_snapshot;
		if (snapshot != null)
		{
			return snapshot;
		}

		IConfiguration? config = GenOnlineService.Program.g_Config;
		if (config == null)
		{
			return null;
		}

		lock (s_lock)
		{
			if (s_reloadRegistration == null)
			{
				s_reloadRegistration = ChangeToken.OnChange(() => config.GetReloadToken(), () => Reload());
			}

			return Reload();
		}
	}

	private static Snapshot? Reload()
	{
		IConfiguration? config = GenOnlineService.Program.g_Config;
		if (config == null)
		{
			return null;
		}

		Snapshot snapshot = Read(config.GetSection("AC"));
		s_snapshot = snapshot;
		return snapshot;
	}

	internal static Snapshot Read(IConfiguration acSettings) => new()
	{
		Modules = acSettings.GetSection("allowed_modules").Get<List<string>>()?.Select(m => m.ToLowerInvariant()).ToArray() ?? Array.Empty<string>(),
		// an empty entry or a bare drive would cover every path
		Paths = acSettings.GetSection("allowed_module_paths").Get<List<string>>()?.Select(DirectoryOf).Where(d => d.Length > 0).ToArray() ?? Array.Empty<string>()
	};

	// c:/windows/system32 and d:/windows/system32 both become /windows/system32
	private static string DirectoryOf(string path)
	{
		string clean = path.Replace('\\', '/').ToLowerInvariant().TrimEnd('/');
		// Windows can name a module through the \\?\ or \\.\ device prefix, which points at the same file
		string device = clean.TrimStart('/');
		if (device.StartsWith("?/", StringComparison.Ordinal) || device.StartsWith("./", StringComparison.Ordinal))
		{
			clean = device.Substring(2);
		}
		return clean.Length >= 2 && clean[1] == ':' ? clean.Substring(2) : clean;
	}

	private static bool IsIn(string directory, string allowed) =>
		directory == allowed || directory.StartsWith(allowed + "/", StringComparison.Ordinal);

	public static bool IsAllowed(string moduleFilename, string modulePath) => IsAllowed(moduleFilename, modulePath, GetSnapshot());

	internal static bool IsAllowed(string moduleFilename, string modulePath, Snapshot? snapshot)
	{
		string module = moduleFilename.ToLowerInvariant();
		string directory = DirectoryOf(modulePath);
		if ((directory + "/").Contains("/../", StringComparison.Ordinal) || (directory + "/").Contains("/./", StringComparison.Ordinal))
		{
			return false;
		}
		if (DefaultDirectories.Any(d => IsIn(directory, d)) || DefaultOverlays.Any(o => o.Module == module && (directory + "/").Contains(o.DirectoryPart, StringComparison.Ordinal)))
		{
			return true;
		}
		if (snapshot != null && snapshot.Paths.Any(d => IsIn(directory, d)))
		{
			return true;
		}
		if (GameFolders.TryGetValue(module, out string? folder))
		{
			return (directory + "/").Contains(folder, StringComparison.Ordinal);
		}
		return snapshot != null && Array.IndexOf(snapshot.Modules, module) >= 0;
	}

	internal static bool IsAllowedByDefault(string moduleFilename, string modulePath) => IsAllowed(moduleFilename, modulePath, null);
}

public class AnticheatProbeReport
{
	public Int64 ReportId { get; set; }
	public Int64 UserId { get; set; }
	public Int64 MatchId { get; set; }
	public string Reason { get; set; } = null!;
	// null for rows stored before the column existed; the lists then show the match start
	public DateTime? CreatedAt { get; set; }
	public DateTime? ReviewedAt { get; set; }
	public Int64? ReviewedBy { get; set; }

	// null while waiting and for rows reviewed before cases existed
	public Int64? CaseID { get; set; }
}

public class AnticheatIllegalRequest
{
	public Int64 ReportId { get; set; }
	public Int64 UserId { get; set; }

	// 0 when the lobby had no match yet
	public Int64 MatchId { get; set; }
	public Int64 LobbyId { get; set; }

	// the hub method that was refused
	public string Request { get; set; } = null!;

	// what was attempted, built from fixed words and game numbers, never from free player text
	public string Detail { get; set; } = null!;

	// the lobby state and whether the lobby is a quick match
	public string State { get; set; } = null!;
	public DateTime CreatedAt { get; set; }
	public DateTime? ReviewedAt { get; set; }
	public Int64? ReviewedBy { get; set; }

	// null while waiting and for rows reviewed before cases existed
	public Int64? CaseID { get; set; }
}

// One Easy Anti-Cheat decision about a player in one match or lobby as game clients reported it
public class AnticheatEacFinding
{
	public Int64 ReportId { get; set; }

	// the player the decision names
	public Int64 UserId { get; set; }

	// 0 when the report named no match or no lobby
	public Int64 MatchId { get; set; }
	public Int64 LobbyId { get; set; }

	// action_required or integrity_violation
	public string Kind { get; set; } = null!;

	// true when the player reported the decision about themselves
	public bool SelfReported { get; set; }
	public DateTime CreatedAt { get; set; }
	public DateTime? ReviewedAt { get; set; }
	public Int64? ReviewedBy { get; set; }
	public Int64? CaseID { get; set; }

	// client for a game client report, epic for an active sanction that Epic returned
	public string Source { get; set; } = AnticheatEacSources.Client;

	// the Epic sanction, empty or null for a client report
	public string ReferenceId { get; set; } = "";
	public string? SanctionAction { get; set; }
	public DateTime? PlacedAt { get; set; }

	// null for a permanent sanction
	public DateTime? ExpiresAt { get; set; }
}

public static class AnticheatEacSources
{
	public const string Client = "client";
	public const string Epic = "epic";

	public const string EpicKind = "sanction";
}

// One reporter of a finding with the EAC codes and text that reporter saw
public class AnticheatEacWitness
{
	public Int64 WitnessId { get; set; }
	public Int64 FindingId { get; set; }
	public Int64 ReporterId { get; set; }

	// EOS_EAntiCheatCommonClientAction, 0 for an integrity violation
	public int Action { get; set; }

	// EOS_EAntiCheatCommonClientActionReason, 0 for an integrity violation
	public int ReasonCode { get; set; }

	// EOS_EAntiCheatClientViolationType, 0 for an action
	public int ViolationType { get; set; }

	// the EAC text, never shown to other players
	public string Details { get; set; } = null!;
	public DateTime CreatedAt { get; set; }
}

public static class AntiCheatReviewKinds
{
	public const string Modules = "modules";

	public const string Probes = "probes";

	public const string Devices = "devices";

	public const string IllegalRequests = "illegal_requests";

	public const string Eac = "eac";

	public const string Epic = "epic";

	public static readonly IReadOnlyList<string> All = [Modules, Probes, Devices, IllegalRequests, Eac, Epic];

	public static bool IsKnown(string? kind) => kind != null && All.Contains(kind);
}


public class AnticheatModuleReportConfiguration : IEntityTypeConfiguration<AnticheatModuleReport>
{
	public void Configure(EntityTypeBuilder<AnticheatModuleReport> entity)
	{
		entity.ToTable("anticheat_module_reports");

		entity.HasKey(e => e.ReportId);

		entity.Property(e => e.ReportId)
			.HasColumnName("report_id")
			.ValueGeneratedOnAdd();

		entity.Property(e => e.UserId)
			.HasColumnName("user_id");

		entity.Property(e => e.MatchId)
			.HasColumnName("match_id");

		entity.Property(e => e.ModuleName)
			.HasColumnName("module_name")
			.HasMaxLength(128)
			.IsRequired();

		entity.Property(e => e.ModulePath)
			.HasColumnName("module_path")
			.HasMaxLength(512)
			.IsRequired();

		entity.Property(e => e.ModuleSize)
			.HasColumnName("module_size");

		entity.Property(e => e.CreatedAt).HasColumnName("created_at");
		entity.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
		entity.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
		entity.HasIndex(e => e.ReviewedAt).HasDatabaseName("ix_anticheat_module_reports_reviewed_at");
		entity.Property(e => e.CaseID).HasColumnName("case_id");
		entity.HasIndex(e => e.CaseID).HasDatabaseName("ix_anticheat_module_reports_case");

		entity.HasIndex(e => new { e.UserId, e.MatchId, e.ModuleName })
			.IsUnique()
			.HasDatabaseName("ux_anticheat_module_reports_user_match_module");
	}
}

public class AnticheatProbeReportConfiguration : IEntityTypeConfiguration<AnticheatProbeReport>
{
	public void Configure(EntityTypeBuilder<AnticheatProbeReport> entity)
	{
		entity.ToTable("anticheat_probe_reports");

		entity.HasKey(e => e.ReportId);

		entity.Property(e => e.ReportId)
			.HasColumnName("report_id")
			.ValueGeneratedOnAdd();

		entity.Property(e => e.UserId)
			.HasColumnName("user_id");

		entity.Property(e => e.MatchId)
			.HasColumnName("match_id");

		entity.Property(e => e.Reason)
			.HasColumnName("reason")
			.HasMaxLength(256)
			.IsRequired();

		entity.Property(e => e.CreatedAt).HasColumnName("created_at");
		entity.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
		entity.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
		entity.HasIndex(e => e.ReviewedAt).HasDatabaseName("ix_anticheat_probe_reports_reviewed_at");
		entity.Property(e => e.CaseID).HasColumnName("case_id");
		entity.HasIndex(e => e.CaseID).HasDatabaseName("ix_anticheat_probe_reports_case");
	}
}

public class AnticheatIllegalRequestConfiguration : IEntityTypeConfiguration<AnticheatIllegalRequest>
{
	public const int RequestMaxLength = 32;
	public const int DetailMaxLength = 200;
	public const int StateMaxLength = 64;

	public void Configure(EntityTypeBuilder<AnticheatIllegalRequest> entity)
	{
		entity.ToTable("anticheat_illegal_requests");

		entity.HasKey(e => e.ReportId);

		entity.Property(e => e.ReportId)
			.HasColumnName("report_id")
			.ValueGeneratedOnAdd();

		entity.Property(e => e.UserId).HasColumnName("user_id");
		entity.Property(e => e.MatchId).HasColumnName("match_id");
		entity.Property(e => e.LobbyId).HasColumnName("lobby_id");

		entity.Property(e => e.Request)
			.HasColumnName("request")
			.HasMaxLength(RequestMaxLength)
			.IsRequired();

		entity.Property(e => e.Detail)
			.HasColumnName("detail")
			.HasMaxLength(DetailMaxLength)
			.IsRequired();

		entity.Property(e => e.State)
			.HasColumnName("state")
			.HasMaxLength(StateMaxLength)
			.IsRequired();

		entity.Property(e => e.CreatedAt).HasColumnName("created_at");
		entity.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
		entity.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
		entity.HasIndex(e => e.ReviewedAt).HasDatabaseName("ix_anticheat_illegal_requests_reviewed_at");
		entity.Property(e => e.CaseID).HasColumnName("case_id");
		entity.HasIndex(e => e.CaseID).HasDatabaseName("ix_anticheat_illegal_requests_case");
		entity.HasIndex(e => new { e.UserId, e.CreatedAt }).HasDatabaseName("ix_anticheat_illegal_requests_user_created");

		// one row per player, lobby and request, so a client that repeats the request does not flood the list
		entity.HasIndex(e => new { e.UserId, e.LobbyId, e.Request })
			.IsUnique()
			.HasDatabaseName("ux_anticheat_illegal_requests_user_lobby_request");
	}
}

public class AnticheatEacFindingConfiguration : IEntityTypeConfiguration<AnticheatEacFinding>
{
	public const int KindMaxLength = 32;
	public const int SourceMaxLength = 16;
	public const int ReferenceIdMaxLength = 64;
	public const int SanctionActionMaxLength = 64;

	public void Configure(EntityTypeBuilder<AnticheatEacFinding> entity)
	{
		entity.ToTable("anticheat_eac_findings");
		entity.HasKey(e => e.ReportId);
		entity.Property(e => e.ReportId).HasColumnName("report_id").ValueGeneratedOnAdd();
		entity.Property(e => e.UserId).HasColumnName("user_id");
		entity.Property(e => e.MatchId).HasColumnName("match_id");
		entity.Property(e => e.LobbyId).HasColumnName("lobby_id");
		entity.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(KindMaxLength).IsRequired();
		entity.Property(e => e.SelfReported).HasColumnName("self_reported");
		entity.Property(e => e.CreatedAt).HasColumnName("created_at");
		entity.Property(e => e.ReviewedAt).HasColumnName("reviewed_at");
		entity.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
		entity.Property(e => e.CaseID).HasColumnName("case_id");
		entity.Property(e => e.Source).HasColumnName("source").HasMaxLength(SourceMaxLength).IsRequired().HasDefaultValue(AnticheatEacSources.Client);
		entity.Property(e => e.ReferenceId).HasColumnName("reference_id").HasMaxLength(ReferenceIdMaxLength).IsRequired().HasDefaultValue("");
		entity.Property(e => e.SanctionAction).HasColumnName("sanction_action").HasMaxLength(SanctionActionMaxLength);
		entity.Property(e => e.PlacedAt).HasColumnName("placed_at");
		entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
		entity.HasIndex(e => e.ReviewedAt).HasDatabaseName("ix_anticheat_eac_findings_reviewed_at");
		entity.HasIndex(e => e.CaseID).HasDatabaseName("ix_anticheat_eac_findings_case");

		// reports about one player in one match from every witness meet in one finding, and an Epic sanction is one finding by its reference id
		entity.HasIndex(e => new { e.UserId, e.MatchId, e.LobbyId, e.Kind, e.SelfReported, e.ReferenceId })
			.IsUnique()
			.HasDatabaseName("ux_anticheat_eac_findings_target");
	}
}

public class AnticheatEacWitnessConfiguration : IEntityTypeConfiguration<AnticheatEacWitness>
{
	public const int DetailsMaxBytes = 512;

	public void Configure(EntityTypeBuilder<AnticheatEacWitness> entity)
	{
		entity.ToTable("anticheat_eac_witnesses");
		entity.HasKey(e => e.WitnessId);
		entity.Property(e => e.WitnessId).HasColumnName("witness_id").ValueGeneratedOnAdd();
		entity.Property(e => e.FindingId).HasColumnName("finding_id");
		entity.Property(e => e.ReporterId).HasColumnName("reporter_id");
		entity.Property(e => e.Action).HasColumnName("action");
		entity.Property(e => e.ReasonCode).HasColumnName("reason_code");
		entity.Property(e => e.ViolationType).HasColumnName("violation_type");
		entity.Property(e => e.Details).HasColumnName("details").HasMaxLength(DetailsMaxBytes).IsRequired();
		entity.Property(e => e.CreatedAt).HasColumnName("created_at");

		// shortcut: a repeat with the same codes and another text keeps the first text, key on a text hash if staff need every text
		entity.HasIndex(e => new { e.FindingId, e.ReporterId, e.Action, e.ReasonCode, e.ViolationType })
			.IsUnique()
			.HasDatabaseName("ux_anticheat_eac_witnesses_reporter_codes");
	}
}

	

namespace Database
{
	public sealed class AntiCheatReviewRow
	{
		public Int64 ReportID { get; init; }
		public Int64 UserID { get; init; }
		public Int64 MatchID { get; init; }
		public string? ModuleName { get; init; }
		public string? ModulePath { get; init; }
		public Int64? ModuleSize { get; init; }
		public string? Reason { get; init; }

		public Int64? LobbyID { get; init; }
		public string? Request { get; init; }
		public string? Detail { get; init; }
		public string? State { get; init; }

		public string? EacKind { get; init; }
		public bool? SelfReported { get; init; }

		public string? EpicReferenceId { get; init; }
		public string? EpicAction { get; init; }
		public DateTime? EpicPlacedAt { get; init; }
		public DateTime? EpicExpiresAt { get; init; }

		// null for a row stored before the other kinds kept the time
		public DateTime? ReportedAt { get; init; }

		public DateTime? ReviewedAt { get; init; }
		public Int64? ReviewedBy { get; init; }
		public Int64? CaseID { get; init; }
	}

	public sealed record EacEventReport(Int64 ReporterId, Int64 TargetUserId, Int64 MatchId, Int64 LobbyId, string Kind, int Action, int ReasonCode, int ViolationType, string Details, DateTime At);

	public static class AntiCheat
	{
		public const int ModuleNameMaxLength = 128;
		public const int ModulePathMaxLength = 512;

		public static string CleanModuleText(string? value, int maxLength)
		{
			return TextSanitizer.Clean(value, maxLength);
		}

		// shortcut: the queries live on AntiCheatRepository; these forward to one shared instance for the lobbies, the hub, the sign-in
		// devices and the match page, delete a line when its last caller takes the repository by constructor
		private static readonly AntiCheatRepository s_antiCheat = new();

		public static Task<bool> FlagAccountForReview_Modules(AppDbContext db, Int64 userId, ulong matchId, IReadOnlyList<AcModuleReport> modules) => s_antiCheat.FlagAccountForReview_Modules(db, userId, matchId, modules);
		public static Task FlagAccountForReview_SuspectProbes(AppDbContext db, Int64 userId, ulong matchId, string reason) => s_antiCheat.FlagAccountForReview_SuspectProbes(db, userId, matchId, reason);
		public static Task<bool> FlagAccountForReview_IllegalRequest(AppDbContext db, AnticheatIllegalRequest report) => s_antiCheat.FlagAccountForReview_IllegalRequest(db, report);
		public static Task<bool> RecordEacEvent(AppDbContext db, EacEventReport report) => s_antiCheat.RecordEacEvent(db, report);
	}
}