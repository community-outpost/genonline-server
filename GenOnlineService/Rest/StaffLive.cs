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
using GenOnlineService.Failover;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	// The failover lease as "realtime status" prints it: holder and standby are null for none, expires_in_ms is null once expired
	public sealed record StaffRealtimeLease
	{
		public string? Holder { get; init; }
		public long Epoch { get; init; }
		public long? ExpiresInMs { get; init; }
		public string? Standby { get; init; }
		public bool HandoverRequested { get; init; }

		// now is the database time; a standby counts while its own lease runs
		public static StaffRealtimeLease Of(RealtimeLease lease, DateTime now) => new StaffRealtimeLease
		{
			Holder = lease.Holder.Length == 0 ? null : lease.Holder,
			Epoch = lease.Epoch,
			ExpiresInMs = lease.ExpiresAt > now ? (long)Math.Round((lease.ExpiresAt - now).TotalMilliseconds, MidpointRounding.AwayFromZero) : null,
			Standby = lease.Standby != null && lease.StandbyExpiresAt > now ? lease.Standby : null,
			HandoverRequested = lease.HandoverRequestedAt != null
		};
	}

	public sealed record StaffRealtimeCopy
	{
		public string Id { get; init; } = "";
		public bool Serving { get; init; }
		public bool Failover { get; init; }
	}

	public sealed record StaffRealtimeQueue
	{
		public int PlaylistId { get; init; }
		public string Name { get; init; } = "";
		public int Queued { get; init; }
	}

	// GET /api/v1/admin/realtime: the lease is null where the CLI refuses it (no PostgreSQL), the counts are this copy's
	public sealed record StaffRealtimeResponse
	{
		public StaffRealtimeCopy Copy { get; init; } = new StaffRealtimeCopy();
		public StaffRealtimeLease? Lease { get; init; }
		public int PlayersOnline { get; init; }
		public int LobbiesOpen { get; init; }
		public IReadOnlyList<StaffRealtimeQueue> Queues { get; init; } = [];
	}

	public sealed record StaffLobbyListResponse
	{
		public IReadOnlyList<LobbyInfo> Lobbies { get; init; } = [];
	}

	public sealed record StaffConnectionEvent
	{
		public string State { get; init; } = "";
		public long TMs { get; init; }
	}

	public sealed record StaffConnectionReport
	{
		public long Id { get; init; }
		public long LobbyId { get; init; }
		public Member Reporter { get; init; } = new Member();
		public Member Target { get; init; } = new Member();
		public int Attempt { get; init; }
		public string Outcome { get; init; } = "";
		public string Transport { get; init; } = "";
		public int IpVersion { get; init; }
		public IReadOnlyList<StaffConnectionEvent> Events { get; init; } = [];
		public DateTime CreatedAt { get; init; }
		public DateTime UpdatedAt { get; init; }
	}

	public sealed record StaffConnectionReportsResponse
	{
		public IReadOnlyList<StaffConnectionReport> Reports { get; init; } = [];
		[JsonIgnore]
		public int Total { get; init; }
	}

	public sealed record StaffLobbyKickRequest
	{
		[JsonPropertyName("user_id")] public long UserId { get; init; }
		public string? Reason { get; init; }
	}

	public sealed record StaffLobbyCloseRequest
	{
		public string? Reason { get; init; }
	}

	// Staff act on a lobby in setup on this copy through the host's kick and the empty lobby's delete, each audited once it happened
	public static class StaffLobbyControls
	{
		internal static Failure? CheckReason(string? reason)
		{
			if (String.IsNullOrWhiteSpace(reason))
			{
				return Result.Invalid("reason");
			}
			return reason.Length > ModerationManager.MaximumReasonLength ? SanctionActions.ReasonTooLong() : null;
		}

		private static Failure? Refusal(Lobby? lobby) => lobby == null ? Result.NotFound("lobby") : RealtimeHub.MovingRefusal(lobby);

		public static async Task<Result<Empty>> KickAsync(StaffRoleMap staffRoles, IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, LobbyManager? lobbies, Database.ModerationActor actor, long lobbyID, StaffLobbyKickRequest request)
		{
			long me = actor.UserID!.Value;
			if (CheckReason(request.Reason) is Failure bad)
			{
				return bad;
			}
			if (request.UserId <= 0 || request.UserId == me)
			{
				return Result.Invalid("user_id");
			}
			if (!staffRoles.CanModerate(me, request.UserId))
			{
				return Result.Fail(ErrorCodes.ModerationTargetOutranks);
			}
			Lobby? lobby = lobbies?.GetLobby(lobbyID);
			if (Refusal(lobby) is Failure refused)
			{
				return refused;
			}

			LobbyMembershipStatus status = await lobbies!.KickAsync(new KickLobbyMemberCommand(lobbyID, me, request.UserId, Staff: true));
			if (status == LobbyMembershipStatus.NotInSetup)
			{
				return Result.Fail(ErrorCodes.LobbyNotInSetup);
			}
			if (status != LobbyMembershipStatus.Success)
			{
				return Result.NotFound("user");
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await audit.LogAction(db, actor, ModerationActions.LobbyKick, AuditTargetKinds.Lobby, lobbyID, request.Reason, new { user_id = request.UserId });
			return Result.Success();
		}

		// A lobby holding staff who outrank the caller stays open, as a kick of each of them would be refused
		public static async Task<Result<Empty>> CloseAsync(StaffRoleMap staffRoles, IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, LobbyManager? lobbies, Database.ModerationActor actor, long lobbyID, StaffLobbyCloseRequest request)
		{
			long me = actor.UserID!.Value;
			if (CheckReason(request.Reason) is Failure bad)
			{
				return bad;
			}
			if (Refusal(lobbies?.GetLobby(lobbyID)) is Failure refused)
			{
				return refused;
			}

			(LobbyMembershipStatus status, long[] members) = await lobbies!.CloseAsync(lobbyID, member => member == me || staffRoles.CanModerate(me, member));
			if (status == LobbyMembershipStatus.NotInSetup)
			{
				return Result.Fail(ErrorCodes.LobbyNotInSetup);
			}
			if (status == LobbyMembershipStatus.Outranked)
			{
				return Result.Fail(ErrorCodes.ModerationTargetOutranks);
			}
			if (status != LobbyMembershipStatus.Success)
			{
				return Result.NotFound("lobby");
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await audit.LogAction(db, actor, ModerationActions.LobbyClose, AuditTargetKinds.Lobby, lobbyID, request.Reason, new { members });
			return Result.Success();
		}
	}

	public static class StaffLive
	{
		public static readonly TimeSpan LookupAuditWindow = TimeSpan.FromHours(1);

		public static async Task<StaffRealtimeResponse> StatusAsync(IDbContextFactory<AppDbContext> dbFactory, Failover.LeaseRepository leases, MatchmakingQueue matchmaking, int playersOnline, int lobbiesOpen, CancellationToken cancellationToken = default)
		{
			StaffRealtimeLease? lease = null;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
			{
				if (await leases.Read(db, cancellationToken) is RealtimeLease row)
				{
					lease = StaffRealtimeLease.Of(row, await leases.DatabaseNow(db, cancellationToken));
				}
			}

			return new StaffRealtimeResponse
			{
				Copy = new StaffRealtimeCopy { Id = CopyIdentity.ID, Serving = RealtimeFailover.Serving, Failover = RealtimeFailover.Enabled },
				Lease = lease,
				PlayersOnline = playersOnline,
				LobbiesOpen = lobbiesOpen,
				Queues = matchmaking.GetPlaylists().OrderBy(p => p.Key).Select(p => new StaffRealtimeQueue
				{
					PlaylistId = p.Key,
					Name = p.Value.Name,
					Queued = matchmaking.GetTotalQueuedPlayersInPlaylist(p.Key)
				}).ToList()
			};
		}

		public static StaffLobbyListResponse Lobbies(LobbyManager? lobbies) => new StaffLobbyListResponse
		{
			Lobbies = (lobbies?.GetLobbies() ?? []).Select(RealtimeLobbies.StateOf).OrderBy(lobby => lobby.Id).ToList()
		};

		// The audit row is written first and a failed write shows nothing, as connections player does
		public static async Task<Result<StaffConnectionReportsResponse>> OfPlayerAsync(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, ConnectionReportRepository reports, Identity.UserRepository users, Names.DisplayNameRepository nameRows, Database.ModerationActor actor, long userID, OffsetPage page, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			await reports.LogLookup(db, actor, AuditTargetKinds.User, userID, "player", DateTime.UtcNow, LookupAuditWindow);
			(List<ConnectionReport> rows, int total) = await reports.PageByPlayer(db, userID, page.Skip, page.PerPage, cancellationToken);
			return Result.Success(await ResponseOfAsync(cards, nameRows, db, rows) with { Total = total });
		}

		public static async Task<Result<StaffConnectionReportsResponse>> OfLobbyAsync(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, ConnectionReportRepository reports, Names.DisplayNameRepository nameRows, Database.ModerationActor actor, long lobbyID, OffsetPage page, CancellationToken cancellationToken = default)
		{
			if (lobbyID < 1)
			{
				return Result.Invalid("lobby_id");
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			await reports.LogLookup(db, actor, AuditTargetKinds.Lobby, lobbyID, "lobby", DateTime.UtcNow, LookupAuditWindow);
			// One lobby holds few reports, so the page is cut after pairing to keep the order of the pairs
			List<ConnectionReport> rows = await reports.GetByLobby(db, lobbyID, Int32.MaxValue, cancellationToken);
			List<ConnectionReport> paired = Database.ConnectionReports.InPairs(rows).SelectMany(pair => pair.Reports).ToList();
			return Result.Success(await ResponseOfAsync(cards, nameRows, db, paired.Skip(page.Skip).Take(page.PerPage)) with { Total = paired.Count });
		}

		private static async Task<StaffConnectionReportsResponse> ResponseOfAsync(PlayerCards cards, Names.DisplayNameRepository nameRows, AppDbContext db, IEnumerable<ConnectionReport> reports)
		{
			List<ConnectionReport> rows = reports.ToList();
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.SelectMany(r => new[] { r.ReporterID, r.TargetUserID }).ToHashSet());
			return new StaffConnectionReportsResponse
			{
				Reports = rows.Select(r => new StaffConnectionReport
				{
					Id = r.ID,
					LobbyId = r.LobbyID,
					Reporter = cards.StaffOf(r.ReporterID, names),
					Target = cards.StaffOf(r.TargetUserID, names),
					Attempt = r.Attempt,
					Outcome = r.Outcome,
					Transport = r.Transport,
					IpVersion = r.IpVersion,
					Events = Database.ConnectionReports.ParseEvents(r.Events).Select(e => new StaffConnectionEvent { State = e.State, TMs = e.TMs }).ToList(),
					CreatedAt = r.CreatedAt,
					UpdatedAt = r.UpdatedAt
				}).ToList()
			};
		}
	}

	// The realtime status needs server.stats, the lobbies and the connection reports any staff permission, a staff kick or close moderation.kick.
	// Connection reports name who played whom but never an address, so they are staff reads audited as connection_lookup like the connections CLI. Handover stays a CLI operation.
	[ApiController]
	[Authorize]
	public sealed class StaffLiveController : ControllerBase
	{
		private readonly PlayerCards m_cards;
		private readonly StaffRoleMap m_staffRoles;
		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;
		private readonly PlayerPresence m_presence;
		private readonly MatchmakingQueue m_matchmaking;
		private readonly ConnectionReportRepository m_reports;
		private readonly Identity.UserRepository m_users;
		private readonly Names.DisplayNameRepository m_names;
		private readonly Failover.LeaseRepository m_leases;

		public StaffLiveController(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, StaffRoleMap staffRoles, AuditRepository audit, IAuthorizationService authorization, PlayerPresence presence, MatchmakingQueue matchmaking, ConnectionReportRepository reports, Identity.UserRepository users, Names.DisplayNameRepository names, Failover.LeaseRepository leases)
		{
			m_cards = cards;
			m_staffRoles = staffRoles;
			m_leases = leases;
			m_audit = audit;
			m_names = names;
			m_users = users;
			m_presence = presence;
			m_matchmaking = matchmaking;
			m_reports = reports;
			m_dbFactory = dbFactory;
			m_authorization = authorization;
		}

		// a host without the lobby side (the in-process test pipeline) has no live lobbies
		private LobbyManager? LiveLobbies => HttpContext.RequestServices.GetService<LobbyManager>();

		[AllowSignInCookie]
		[RequirePermission(Permissions.ServerStats)]
		[EndpointSummary("Reads the realtime status: the failover lease, this copy, its players, lobbies and queues.")]
		[ProducesResponseType<StaffRealtimeResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/admin/realtime")]
		public async Task<IActionResult> Realtime()
		{
			return RestResults.Ok(await StaffLive.StatusAsync(m_dbFactory, m_leases, m_matchmaking, m_presence.SessionCount, LiveLobbies?.GetNumLobbies() ?? 0, HttpContext.RequestAborted));
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists every live lobby with its members for the staff pages.")]
		[ProducesResponseType<StaffLobbyListResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.Moderate, Permissions.ServerStats)]
		[HttpGet("~/api/v1/admin/lobbies")]
		public async Task<IActionResult> Lobbies()
		{
			return RestResults.Ok(StaffLive.Lobbies(LiveLobbies));
		}

		[AllowSignInCookie]
		[RequirePermission(Permissions.ModerationKick)]
		[EndpointSummary("Removes a player from a lobby in setup on this copy. The player stays signed in and may join again.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpPost("~/api/v1/admin/lobbies/{lobbyID:long}/kick")]
		public async Task<IActionResult> KickFromLobby(long lobbyID, [FromBody] StaffLobbyKickRequest? body)
		{
			return ApiResults.NoContent(await StaffLobbyControls.KickAsync(m_staffRoles, m_dbFactory, m_audit, LiveLobbies, CallerActors.Of(User), lobbyID, body ?? new StaffLobbyKickRequest()));
		}

		[AllowSignInCookie]
		[RequirePermission(Permissions.ModerationKick)]
		[EndpointSummary("Closes a lobby in setup on this copy. Every member leaves it.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpPost("~/api/v1/admin/lobbies/{lobbyID:long}/close")]
		public async Task<IActionResult> CloseLobby(long lobbyID, [FromBody] StaffLobbyCloseRequest? body)
		{
			return ApiResults.NoContent(await StaffLobbyControls.CloseAsync(m_staffRoles, m_dbFactory, m_audit, LiveLobbies, CallerActors.Of(User), lobbyID, body ?? new StaffLobbyCloseRequest()));
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the connection reports a player sent or that name the player.")]
		[ProducesResponseType<StaffConnectionReportsResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.PlayerRecords)]
		[HttpGet("~/api/v1/players/{userID:long}/connection_reports")]
		public async Task<IActionResult> OfPlayer(long userID)
		{
			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}
			return Paged(await StaffLive.OfPlayerAsync(m_dbFactory, m_cards, m_reports, m_users, m_names, CallerActors.Of(User), userID, page, HttpContext.RequestAborted), page);
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the connection reports of a lobby, pair by pair.")]
		[ProducesResponseType<StaffConnectionReportsResponse>(StatusCodes.Status200OK)]
		[RequirePermission(PermissionGroups.PlayerRecords)]
		[HttpGet("~/api/v1/lobbies/{lobbyID:long}/connection_reports")]
		public async Task<IActionResult> OfLobby(long lobbyID)
		{
			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}
			return Paged(await StaffLive.OfLobbyAsync(m_dbFactory, m_cards, m_reports, m_names, CallerActors.Of(User), lobbyID, page, HttpContext.RequestAborted), page);
		}

		private IActionResult Paged(Result<StaffConnectionReportsResponse> result, OffsetPage page)
		{
			if (result.Ok)
			{
				Paging.WriteOffsetHeaders(HttpContext, page, result.Data!.Total);
			}
			return ApiResults.Answer(result);
		}
	}
}
