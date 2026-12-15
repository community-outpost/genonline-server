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
using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	public sealed record StaffPlayer
	{
		public long Id { get; init; }
		public string Name { get; init; } = "";
		public string? Tag { get; init; }
		public string State { get; init; } = "";
		public DateTime CreatedAt { get; init; }
		public DateTime? LastSignInAt { get; init; }
		public bool Online { get; init; }
		public bool Banned { get; init; }
		public bool Muted { get; init; }
		public IReadOnlyList<string> Roles { get; init; } = [];
		// an open report, or with anticheat.review an unreviewed anti-cheat row
		public bool Flagged { get; init; }
		public int Matches { get; init; }
		public int? Rating { get; init; }
	}

	public sealed record StaffPlayerListArgs
	{
		public string? Search { get; init; }
		public IReadOnlySet<string> Filters { get; init; } = new HashSet<string>();
		public TimeSpan? SignedInWithin { get; init; }
		public string? OrderBy { get; init; }
		public bool? Descending { get; init; }
	}

	public static class StaffPlayerFilters
	{
		public const string Online = "online";
		public const string Banned = "banned";
		public const string Muted = "muted";
		public const string Staff = "staff";
		public const string Flagged = "flagged";

		public static readonly string[] All = [Online, Banned, Muted, Staff, Flagged];
	}

	public sealed record StaffPlayerListResponse
	{
		public IReadOnlyList<StaffPlayer> Players { get; init; } = [];
	}

	// moderation.kick or higher, the rule of the report queue
	public static class StaffAccess
	{
		private static readonly string[] s_permissions = [Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan];

		public static async Task<bool> IsStaffAsync(IAuthorizationService authorization, ClaimsPrincipal user)
		{
			foreach (string permission in s_permissions)
			{
				if ((await authorization.AuthorizeAsync(user, PermissionPolicies.For(permission))).Succeeded)
				{
					return true;
				}
			}
			return false;
		}
	}

	public static class StaffPlayerActions
	{
		public const int MinSearchLength = 2;
		public const int MaxSearchLength = User.UsernameMaxLength;

		internal static readonly TimeSpan InspectionAuditWindow = TimeSpan.FromHours(1);

		private static readonly Dictionary<string, string> s_profileUrls = new(StringComparer.Ordinal)
		{
			[IdentityProviders.Steam] = "https://steamcommunity.com/profiles/",
			[IdentityProviders.Discord] = "https://discord.com/users/"
		};

		private static readonly (EUserSessionType SessionType, string Kind)[] s_sessionKinds =
		{
			(EUserSessionType.GameClient, "game"),
			(EUserSessionType.GameLauncher, "launcher"),
			(EUserSessionType.ChatClient, "chat")
		};

		// The limit counts the name: the #tag of a Name#tag search comes on top, so the longest stored name is found with its tag too
		public static (string? Search, Failure? Failure) ReadSearch(string? text)
		{
			string search = text?.Trim() ?? String.Empty;
			bool id = long.TryParse(search, NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > 0;
			if (Database.StaffPlayerLists.NamePart(search).Length > MaxSearchLength || (search.Length < MinSearchLength && !id))
			{
				return (null, Result.Invalid("query"));
			}
			return (search, null);
		}

		private static readonly Dictionary<string, TimeSpan> s_signInWindows = new(StringComparer.Ordinal)
		{
			["24h"] = TimeSpan.FromHours(24),
			["7d"] = TimeSpan.FromDays(7),
			["30d"] = TimeSpan.FromDays(30)
		};

		// The first value of a parameter given more than once, as query binding takes it; null when absent
		public static string? First(IQueryCollection query, string name) =>
			query.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

		public static (StaffPlayerListArgs Args, Failure? Failure) ReadList(IQueryCollection query)
		{
			string? search = null;
			string? queryText = First(query, "query");
			if (queryText != null && queryText.Trim().Length > 0)
			{
				(search, Failure? failure) = ReadSearch(queryText);
				if (failure != null)
				{
					return (new StaffPlayerListArgs(), failure);
				}
			}

			var filters = new HashSet<string>(StringComparer.Ordinal);
			if (First(query, "filter") is string filterText)
			{
				foreach (string filter in filterText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					if (!StaffPlayerFilters.All.Contains(filter))
					{
						return (new StaffPlayerListArgs(), Result.Invalid("filter"));
					}
					filters.Add(filter);
				}
			}

			TimeSpan? within = null;
			if (First(query, "signed_in_within") is { Length: > 0 } withinText)
			{
				if (!s_signInWindows.TryGetValue(withinText, out TimeSpan window))
				{
					return (new StaffPlayerListArgs(), Result.Invalid("signed_in_within"));
				}
				within = window;
			}

			string? orderBy = null;
			if (First(query, "order_by") is { Length: > 0 } orderText)
			{
				if (!Database.StaffPlayerOrders.All.Contains(orderText))
				{
					return (new StaffPlayerListArgs(), Result.Invalid("order_by"));
				}
				orderBy = orderText;
			}

			bool? descending = null;
			if (First(query, "sort") is { Length: > 0 } sortText)
			{
				// a search keeps its own order unless order_by names one, so a direction alone would do nothing
				if (search != null && orderBy == null)
				{
					return (new StaffPlayerListArgs(), Result.Invalid("sort"));
				}
				descending = sortText switch
				{
					"asc" => false,
					"desc" => true,
					_ => null
				};
				if (descending == null)
				{
					return (new StaffPlayerListArgs(), Result.Invalid("sort"));
				}
			}

			return (new StaffPlayerListArgs { Search = search, Filters = filters, SignedInWithin = within, OrderBy = orderBy, Descending = descending }, null);
		}

		public static async Task<(Database.StaffPlayerList List, StaffPlayerListResponse Response)> ListAsync(IDbContextFactory<AppDbContext> dbFactory, StaffPlayerListArgs args, IReadOnlySet<long> onlineIDs, bool antiCheat, DateTime utcNow, int skip, int take, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.StaffPlayerList list = await Database.StaffPlayerLists.ListAsync(db, new Database.StaffPlayerQuery
			{
				Term = args.Search,
				OnlyIDs = args.Filters.Contains(StaffPlayerFilters.Online) ? onlineIDs : null,
				Banned = args.Filters.Contains(StaffPlayerFilters.Banned),
				Muted = args.Filters.Contains(StaffPlayerFilters.Muted),
				Staff = args.Filters.Contains(StaffPlayerFilters.Staff),
				Flagged = args.Filters.Contains(StaffPlayerFilters.Flagged),
				AntiCheat = antiCheat,
				SignedInSince = args.SignedInWithin is TimeSpan within ? utcNow - within : null,
				OrderBy = args.OrderBy,
				Descending = args.Descending
			}, utcNow, skip, take, cancellationToken: cancellationToken);

			return (list, new StaffPlayerListResponse
			{
				Players = list.Players.Select(row =>
				{
					Database.StaffPlayerFacts facts = list.Facts[row.ID];
					return new StaffPlayer
					{
						Id = row.ID,
						Name = row.Name,
						Tag = PlayerTags.Of(row.NameTag),
						State = row.State,
						CreatedAt = row.CreatedAt,
						LastSignInAt = row.LastSignInAt,
						Online = onlineIDs.Contains(row.ID),
						Banned = facts.Banned,
						Muted = facts.Muted,
						Roles = facts.Roles,
						Flagged = facts.Flagged,
						Matches = facts.Matches,
						Rating = facts.Rating
					};
				}).ToArray()
			});
		}

		public static IReadOnlySet<long> OnlineIDs()
		{
			var online = new HashSet<long>();
			foreach (var byUser in WebSocketManager.GetUserDataCache().Values)
			{
				foreach (long userID in byUser.Keys)
				{
					if (WebSocketManager.GetSharedDataForUser(userID) != null)
					{
						online.Add(userID);
					}
				}
			}
			return online;
		}

		// The account with its sessions, ratings and sanctions, nothing here is personal data beyond the public profile
		public static async Task<Result<PortalPlayer>> GetAsync(IDbContextFactory<AppDbContext> dbFactory, long userID, CancellationToken cancellationToken = default, AgreementsSettings? agreements = null)
		{
			User? user;
			Dictionary<string, EloData> ratings;
			List<UserRole> roleRows;
			Dictionary<long, (string? Kind, long? By, string? Reason)> lifts;
			Dictionary<long, (string Name, int Tag)> lifters;
			Dictionary<string, UserAgreement> agreed;
			Dictionary<long, (string Kind, string? Name)> makers;
			Dictionary<long, List<PortalSanctionEdit>> edits;
			Dictionary<long, string> offences;
			Dictionary<long, List<PortalMember>> together;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken))
			{
				user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.ID == userID, cancellationToken);
				if (user == null)
				{
					return Result.NotFound("user");
				}
				ratings = await Database.PlayerRatings.GetGames(db, userID);
				roleRows = await Database.Moderation.GetRoles(db, userID);

				lifts = (await db.Sanctions.AsNoTracking()
					.Where(s => s.UserID == userID && s.LiftedAt != null)
					.Select(s => new { s.ID, s.LiftedByKind, s.LiftedByID, s.LiftReason })
					.ToListAsync(cancellationToken))
					.ToDictionary(s => s.ID, s => (s.LiftedByKind, s.LiftedByID, String.IsNullOrEmpty(s.LiftReason) ? null : s.LiftReason));
				lifters = await Database.DisplayNames.GetBulk(db, lifts.Values.Where(l => l.Kind == AuditActorKinds.User && l.By != null).Select(l => l.By!.Value).ToHashSet());
				agreed = await Agreements.LatestAsync(db, userID, cancellationToken);
				makers = await SanctionMakersAsync(db, userID, cancellationToken);
				edits = await SanctionEditsAsync(db, userID, cancellationToken);
				offences = await db.SanctionOffences.AsNoTracking().ToDictionaryAsync(o => o.ID, o => o.Title, cancellationToken);
				together = await SanctionedTogetherAsync(db, userID, cancellationToken);
			}

			Result<SanctionsResponse> sanctions = await SanctionActions.ListAsync(dbFactory, userID, activeOnly: false);
			if (!sanctions.Ok)
			{
				return new Failure(sanctions.Code!, sanctions.Params!);
			}

			var sessions = new List<PortalPlayerSession>();
			foreach ((EUserSessionType sessionType, string kind) in s_sessionKinds)
			{
				if (GameSessions.Get(userID, sessionType) is GameSessionRegistration registration)
				{
					sessions.Add(new PortalPlayerSession { Kind = kind, ClientId = registration.ClientID, RegisteredAt = registration.RegisteredAt });
				}
			}

			Int64 lobbyID = WebSocketManager.GetAllDataFromUser(userID).Select(session => session.currentLobbyID).FirstOrDefault(id => id != -1, -1);
			DateTime now = DateTime.UtcNow;
			return Result.Success(new PortalPlayer
			{
				Id = user.ID,
				Name = user.Username,
				Tag = PlayerTags.Of(user.NameTag),
				State = user.State,
				CreatedAt = user.CreatedAt,
				LastSignInAt = user.LastSignInAt,
				Roles = StaffRoles.RolesOf(userID).Order(StringComparer.Ordinal).ToList(),
				Online = WebSocketManager.GetSharedDataForUser(userID) != null,
				Agreements = (agreements?.Required ?? Enumerable.Empty<AgreementDocument>()).Select(d => new PortalAgreement
				{
					Document = d.Name,
					Version = d.Version!,
					AgreedVersion = agreed.GetValueOrDefault(d.Name)?.Version,
					AgreedAt = agreed.GetValueOrDefault(d.Name)?.AgreedAt,
					Current = agreed.GetValueOrDefault(d.Name)?.Version == d.Version
				}).ToList(),
				LobbyId = lobbyID == -1 ? null : lobbyID,
				Sessions = sessions,
				EloRating = ratings[ClientGames.ZeroHour].Rating,
				MonthlyEloRating = ratings[ClientGames.ZeroHour].MonthlyRating,
				EloMatches = ratings[ClientGames.ZeroHour].NumMatches,
				Ratings = ratings.Select(pair => new PortalGameRating { Game = pair.Key, EloRating = pair.Value.Rating, MonthlyEloRating = pair.Value.MonthlyRating, EloMatches = pair.Value.NumMatches }).ToList(),
				Sanctions = sanctions.Data!.Sanctions.Select(sanction => new PortalSanction
				{
					Id = sanction.Id,
					Type = SanctionActions.TypeName(sanction.Type),
					Reason = sanction.Reason,
					CreatedAt = sanction.CreatedAt,
					ExpiresAt = sanction.ExpiresAt,
					LiftedAt = sanction.LiftedAt,
					Hardware = sanction.Hardware,
					AddressBlock = sanction.AddressBlock,
					CreatedBy = sanction.CreatedBy is Member by ? new PortalMember { Id = by.Id, Name = by.Name, Tag = by.Tag } : null,
					CreatedByKind = makers.TryGetValue(sanction.Id, out var maker) ? maker.Kind : null,
					CreatedByName = maker.Name,
					LiftedByKind = lifts.TryGetValue(sanction.Id, out var lift) ? lift.Kind : null,
					LiftedBy = lift.Kind == AuditActorKinds.User && lift.By is long lifter && RealtimeMembers.Of(lifter, lifters) is Member liftedBy
						? new PortalMember { Id = liftedBy.Id, Name = liftedBy.Name, Tag = liftedBy.Tag } : null,
					LiftReason = lift.Reason,
					Edits = edits.GetValueOrDefault(sanction.Id) ?? [],
					ReplacesId = sanction.ReplacesId,
					OffenceTitle = sanction.OffenceId is long offence ? offences.GetValueOrDefault(offence) : null,
					Together = together.GetValueOrDefault(sanction.Id) ?? [],
					TogetherCount = together.GetValueOrDefault(sanction.Id)?.Count ?? 0,
					AcknowledgedAt = sanction.AcknowledgedAt,
					RoomId = sanction.RoomId,
					Active = sanction.Type is not (SanctionType.Kick or SanctionType.Warn) && sanction.LiftedAt == null && (sanction.ExpiresAt == null || sanction.ExpiresAt > now)
				}).ToList(),
				RoleGrants = roleRows.Select(r => new PortalRoleGrant { Role = r.Role, Source = r.Source }).ToList(),
				// each environment owns its names since the identity hub, so staff can always rename here
				CanRename = true
			});
		}

		// The accounts sanctioned together are what the duplicates tab shows, so staff without players.inspect learn only how many
		internal static PortalPlayer ForCaller(PortalPlayer player, bool canInspect) =>
			canInspect ? player : player with { Sanctions = player.Sanctions.Select(s => s with { Together = [] }).ToList() };

		// The other accounts of each sanction given to linked accounts in one step, by sanction id. A sibling whose account or row
		// is gone drops out, so the count is what is left.
		internal static async Task<Dictionary<long, List<PortalMember>>> SanctionedTogetherAsync(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			var mine = await db.Sanctions.AsNoTracking().Where(s => s.UserID == userID && s.GroupID != null).Select(s => new { s.ID, s.GroupID }).ToListAsync(cancellationToken);
			if (mine.Count == 0)
			{
				return [];
			}
			List<Guid?> groups = mine.Select(s => s.GroupID).Distinct().ToList();
			var others = await db.Sanctions.AsNoTracking().Where(s => groups.Contains(s.GroupID) && s.UserID != userID).Select(s => new { s.GroupID, s.UserID }).ToListAsync(cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, others.Select(o => o.UserID).ToHashSet());
			return mine.ToDictionary(s => s.ID, s => others.Where(o => o.GroupID == s.GroupID && names.ContainsKey(o.UserID)).OrderBy(o => o.UserID)
				.Select(o => new PortalMember { Id = o.UserID, Name = names[o.UserID].Name, Tag = PlayerTags.Of(names[o.UserID].Tag) }).ToList());
		}

		// The changes to each sanction of a player, oldest first, which only the sanction_edit rows of the audit log keep
		private static async Task<Dictionary<long, List<PortalSanctionEdit>>> SanctionEditsAsync(AppDbContext db, long userID, CancellationToken cancellationToken)
		{
			var rows = await db.AuditLog.AsNoTracking()
				.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.Action == ModerationActions.SanctionEdit && e.Details != null)
				.OrderBy(e => e.CreatedAt).ThenBy(e => e.ID)
				.Select(e => new { e.CreatedAt, e.ActorID, e.Reason, e.Details })
				.ToListAsync(cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await Database.DisplayNames.GetBulk(db, rows.Where(r => r.ActorID != null).Select(r => r.ActorID!.Value).ToHashSet());

			var edits = new Dictionary<long, List<PortalSanctionEdit>>();
			foreach (var row in rows)
			{
				JsonElement details = JsonDocument.Parse(row.Details!).RootElement;
				JsonElement from = details.GetProperty("from");
				JsonElement to = details.GetProperty("to");
				Member? by = row.ActorID is long actor ? RealtimeMembers.Of(actor, names) : null;
				PortalSanctionEdit edit = new PortalSanctionEdit
				{
					At = row.CreatedAt,
					By = by == null ? null : new PortalMember { Id = by.Id, Name = by.Name, Tag = by.Tag },
					Why = row.Reason,
					FromExpiresAt = TimeOf(from.GetProperty("expires_at")),
					ToExpiresAt = TimeOf(to.GetProperty("expires_at")),
					FromReason = from.GetProperty("reason").GetString(),
					ToReason = to.GetProperty("reason").GetString()
				};
				long sanctionID = details.GetProperty("sanction_id").GetInt64();
				if (!edits.TryAdd(sanctionID, [edit]))
				{
					edits[sanctionID].Add(edit);
				}
			}
			return edits;

			static DateTime? TimeOf(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : DateTime.SpecifyKind(value.GetDateTime(), DateTimeKind.Utc);
		}

		// The kind of actor that made each sanction of a player, and for an automated rule its actor name rule:<id>@v<version>,
		// which only the audit row the sanction was written with keeps
		private static async Task<Dictionary<long, (string Kind, string? Name)>> SanctionMakersAsync(AppDbContext db, long userID, CancellationToken cancellationToken)
		{
			var made = await db.Sanctions.AsNoTracking().Where(s => s.UserID == userID)
				.Select(s => new { s.ID, s.Type, s.CreatedAt, s.CreatedByKind }).ToListAsync(cancellationToken);
			var automated = made.Where(s => s.CreatedByKind == AuditActorKinds.Automation).ToList();
			var rows = new List<(DateTime At, string Action, string Actor)>();
			if (automated.Count > 0)
			{
				List<DateTime> times = automated.Select(s => s.CreatedAt).Distinct().ToList();
				rows = (await db.AuditLog.AsNoTracking()
					.Where(e => e.TargetKind == AuditTargetKinds.User && e.TargetID == userID && e.ActorKind == AuditActorKinds.Automation && times.Contains(e.CreatedAt))
					.Select(e => new { e.CreatedAt, e.Action, e.Actor })
					.ToListAsync(cancellationToken))
					.Select(e => (e.CreatedAt, e.Action, e.Actor)).ToList();
			}
			return made.ToDictionary(s => s.ID, s => (s.CreatedByKind,
				s.CreatedByKind == AuditActorKinds.Automation ? rows.Where(r => r.At == s.CreatedAt && r.Action == s.Type).Select(r => r.Actor).FirstOrDefault() : (string?)null));
		}

		// Sign-ins, devices, addresses and possible duplicates, after one audit row an hour per staff member and player;
		// addresses carry their GeoIP facts and MAC addresses their vendor, without enrichment the files of the service are used.
		// With raw the devices also carry the value the client sent, after a device_reveal audit row on every call
		public static async Task<Result<PortalInspection>> InspectAsync(IDbContextFactory<AppDbContext> dbFactory, Database.ModerationActor actor, long userID, CancellationToken cancellationToken = default, StaffEnrichment? enrichment = null, bool raw = false)
		{
			enrichment ??= new StaffEnrichment(MaxMindAddressDirectory.Default, OuiRegistry.Default);
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (!await Database.Users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}

			await Database.Moderation.LogInspection(db, actor, userID, DateTime.UtcNow, InspectionAuditWindow);

			List<UserIdentity> identities = await db.Identities.AsNoTracking().Where(i => i.UserID == userID).OrderBy(i => i.Provider).ToListAsync(cancellationToken);
			Database.LastSession? last = await Database.StaffInspection.GetLastSession(db, userID, cancellationToken);
			List<Database.InspectedDevice> devices = await Database.StaffInspection.GetDevices(db, userID, cancellationToken);
			if (raw)
			{
				// every reveal is a row, unlike the inspection window; a failed write shows nothing
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.DeviceReveal, AuditTargetKinds.User, userID, null,
					new { devices = devices.Count(d => d.ValueRaw != null) });
			}
			List<Database.InspectedAddress> addresses = await Database.StaffInspection.GetAddresses(db, userID, cancellationToken);
			List<Database.InspectedMachine> machines = await Database.StaffInspection.GetMachines(db, userID, cancellationToken);
			List<Database.DuplicateAccount> duplicates = await Database.StaffInspection.GetDuplicates(db, userID, cancellationToken);

			return Result.Success(new PortalInspection
			{
				LastIp = last?.Ip,
				LastCountry = last?.Country,
				LastSeenAt = last?.At,
				Identities = identities.Select(i => new PortalIdentity
				{
					Provider = i.Provider,
					ExternalId = i.ExternUid,
					LinkedAt = i.CreatedAt,
					LastUsedAt = i.LastUsedAt,
					ProfileUrl = s_profileUrls.TryGetValue(i.Provider, out string? prefix) ? prefix + Uri.EscapeDataString(i.ExternUid) : null
				}).ToList(),
				Devices = devices.Select(d => new PortalDevice
				{
					Kind = d.Kind,
					Fingerprint = d.Fingerprint,
					FirstSeenAt = d.FirstSeenAt,
					LastSeenAt = d.LastSeenAt,
					Key = d.Key,
					Vendor = enrichment.VendorOf(d.Kind, d.ValueRaw),
					HasValue = d.ValueRaw != null,
					Value = raw ? d.ValueRaw : null
				}).ToList(),
				Machines = machines.Select(m => new PortalMachine
				{
					Keys = m.Keys,
					FirstSeenAt = m.FirstSeenAt,
					LastSeenAt = m.LastSeenAt,
					Addresses = m.Addresses.Select(a => new PortalMachineAddress
					{
						Ip = a.Ip,
						Country = addresses.FirstOrDefault(s => s.Ip == a.Ip)?.Country ?? enrichment.Addresses.Lookup(a.Ip)?.Country,
						FirstSeenAt = a.FirstSeenAt,
						LastSeenAt = a.LastSeenAt,
						SignIns = a.SignIns
					}).ToList(),
					Matches = m.Matches.Select(x => new PortalMachineMatch { Id = x.MatchID, StartedAt = x.StartedAt }).ToList()
				}).ToList(),
				Addresses = addresses.Select(a =>
				{
					AddressFacts? facts = enrichment.Addresses.Lookup(a.Ip);
					// the country stored at sign-in stays, the database fills it for older rows
					return new PortalAddress { Ip = a.Ip, Country = a.Country ?? facts?.Country, FirstSeenAt = a.FirstSeenAt, LastSeenAt = a.LastSeenAt, Events = a.Events, City = facts?.City, Asn = facts?.Asn, NetworkOwner = facts?.NetworkOwner };
				}).ToList(),
				Duplicates = duplicates.Select(d => new PortalDuplicate
				{
					Id = d.UserID,
					Name = d.Name,
					Tag = PlayerTags.Of(d.NameTag),
					State = d.State,
					Match = d.Match,
					Shared = d.Shared,
					Kinds = d.Kinds,
					LastSeenAt = d.LastSeenAt,
					Sanctions = d.Sanctions.Select(s => new PortalDuplicateSanction { Type = s.Type, ExpiresAt = s.ExpiresAt }).ToList()
				}).ToList()
			});
		}
	}

	[ApiController]
	[Authorize]
	public sealed class StaffPlayersController : ControllerBase
	{
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly IAuthorizationService m_authorization;

		private readonly AccountsSettings m_accounts;

		public StaffPlayersController(IDbContextFactory<AppDbContext> dbFactory, IAuthorizationService authorization, AccountsSettings accounts)
		{
			m_dbFactory = dbFactory;
			m_authorization = authorization;
			m_accounts = accounts;
		}

		[AllowSignInCookie]
		[EndpointSummary("Searches player accounts for the staff pages.")]
		[ProducesResponseType<StaffPlayerListResponse>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/players/search")]
		public async Task<IActionResult> Search()
		{
			if (!await StaffAccess.IsStaffAsync(m_authorization, User))
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}

			(StaffPlayerListArgs args, Failure? failure) = StaffPlayerActions.ReadList(Request.Query);
			if (failure == null)
			{
				(OffsetPage page, Failure? pageFailure) = Paging.ReadOffset(Request);
				if (pageFailure == null)
				{
					bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
					(Database.StaffPlayerList list, StaffPlayerListResponse response) = await StaffPlayerActions.ListAsync(m_dbFactory, args, StaffPlayerActions.OnlineIDs(), antiCheat, DateTime.UtcNow, page.Skip, page.PerPage, HttpContext.RequestAborted);
					// past 10,000 rows the list is not counted, as the match list
					if (list.Total is int total)
					{
						Paging.WriteOffsetHeaders(HttpContext, page, total);
					}
					else
					{
						Paging.WriteOffsetHeaders(HttpContext, page, list.HasNext);
					}
					return RestResults.Ok(response);
				}
				failure = pageFailure;
			}
			return RestResults.Fail(failure.Value);
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads a player account as staff see it.")]
		[ProducesResponseType<PortalPlayer>(StatusCodes.Status200OK)]
		[ApiPermission(Permissions.ModerationKick, Permissions.ModerationMute, Permissions.ModerationBan)]
		[HttpGet("~/api/v1/players/{userID:long}/staff_view")]
		public async Task<IActionResult> StaffView(long userID)
		{
			if (!await StaffAccess.IsStaffAsync(m_authorization, User))
			{
				return RestResults.Fail(Result.Forbidden(Permissions.ModerationKick));
			}
			Result<PortalPlayer> player = await StaffPlayerActions.GetAsync(m_dbFactory, userID, HttpContext.RequestAborted, m_accounts.Agreements);
			if (player.Ok)
			{
				bool antiCheat = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.AnticheatReview))).Succeeded;
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
				Database.StaffPlayerFacts facts = await Database.StaffPlayerLists.FactsOfAsync(db, userID, antiCheat, DateTime.UtcNow, HttpContext.RequestAborted);
				int waiting = facts.Flagged ? await Database.StaffPlayerLists.WaitingSignalsAsync(db, userID, antiCheat, HttpContext.RequestAborted) : 0;
				player = Result.Success(player.Data! with { Flagged = facts.Flagged, WaitingSignals = waiting, Matches = facts.Matches });
				bool inspect = (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.PlayersInspect))).Succeeded;
				player = Result.Success(StaffPlayerActions.ForCaller(player.Data!, inspect));
			}
			if (player.Ok && (await m_authorization.AuthorizeAsync(User, PermissionPolicies.For(Permissions.RolesManage))).Succeeded)
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
				Database.ModerationActor actor = CallerActors.Of(User);
				int callerRank = await RoleRules.CallerRankAsync(db, actor);
				int targetRank = await RoleRules.RankAsync(db, userID);
				Int64? discordBotUser = await Database.DiscordBotLinks.Get(db, userID);
				player = Result.Success(player.Data! with
				{
					AssignableRoles = RoleRules.Assignable(actor, callerRank, userID, targetRank),
					DiscordBotUserId = discordBotUser?.ToString(),
					CanLinkDiscordBot = RoleRules.Check(actor, callerRank, userID, targetRank, []) == null
				});
			}
			return ApiResults.Answer(player);
		}

		// The personal data of a player, players.inspect and audited before it is read; ?raw=true adds the raw device
		// values, which only admins and owners hold players.inspect for, and writes a device_reveal row on every call
		[AllowSignInCookie]
		[Authorize(Policy = PermissionPolicies.Prefix + Permissions.PlayersInspect)]
		[EndpointSummary("Reads the devices and addresses of a player account.")]
		[ProducesResponseType<PortalInspection>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/players/{userID:long}/inspection")]
		public async Task<IActionResult> Inspect(long userID, [FromQuery] bool raw = false)
		{
			return ApiResults.Answer(await StaffPlayerActions.InspectAsync(m_dbFactory, CallerActors.Of(User), userID, HttpContext.RequestAborted, StaffEnrichment.Of(HttpContext.RequestServices), raw));
		}
	}
}
