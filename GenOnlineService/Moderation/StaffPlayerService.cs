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
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Investigation;
using GenOnlineService.Names;
using GenOnlineService.Portal.Client;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// The accounts as staff see them; the caller has checked the permission
	public sealed class StaffPlayerService(IDbContextFactory<AppDbContext> dbFactory, StaffPlayerRepository lists, InspectionRepository inspection, SanctionService sanctionService, SanctionRepository sanctionRows, OffenceRepository offenceRows,
		UserRepository users, DisplayNameRepository nameRows, GameSessions gameSessions, SessionRegistry registry, RatingRepository ratingRows)
	{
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

		public async Task<(Database.StaffPlayerList List, StaffPlayerListResponse Response)> ListAsync(StaffPlayerListArgs args, bool antiCheat, DateTime utcNow, int skip, int take, CancellationToken cancellationToken = default)
		{
			IReadOnlySet<long> onlineIDs = OnlineIDs();
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.StaffPlayerList list = await lists.ListAsync(db, new Database.StaffPlayerQuery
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

		private IReadOnlySet<long> OnlineIDs()
		{
			var online = new HashSet<long>();
			foreach (var byUser in registry.GetUserDataCache().Values)
			{
				foreach (long userID in byUser.Keys)
				{
					if (registry.GetSharedDataForUser(userID) != null)
					{
						online.Add(userID);
					}
				}
			}
			return online;
		}

		// The account with its sessions, ratings and sanctions, nothing here is personal data beyond the public profile
		public async Task<Result<PortalPlayer>> GetAsync(long userID, CancellationToken cancellationToken = default, AgreementService? agreements = null)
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
				user = await users.Find(db, userID, cancellationToken);
				if (user == null)
				{
					return Result.NotFound("user");
				}
				ratings = await ratingRows.GetGames(db, userID);
				roleRows = await Database.Moderation.GetRoles(db, userID);

				lifts = (await sanctionRows.LiftedOf(db, userID, cancellationToken))
					.ToDictionary(s => s.ID, s => (s.LiftedByKind, s.LiftedByID, String.IsNullOrEmpty(s.LiftReason) ? null : s.LiftReason));
				lifters = await nameRows.GetBulk(db, lifts.Values.Where(l => l.Kind == AuditActorKinds.User && l.By != null).Select(l => l.By!.Value).ToHashSet());
				agreed = agreements == null ? [] : await agreements.LatestAsync(db, userID, cancellationToken);
				makers = await SanctionMakersAsync(db, userID, cancellationToken);
				edits = await SanctionEditsAsync(db, userID, cancellationToken);
				offences = await offenceRows.TitlesByID(db, cancellationToken);
				together = await SanctionedTogetherAsync(db, userID, cancellationToken);
			}

			Result<SanctionsResponse> sanctions = await sanctionService.ListAsync(userID, activeOnly: false);
			if (!sanctions.Ok)
			{
				return new Failure(sanctions.Code!, sanctions.Params!);
			}

			var sessions = new List<PortalPlayerSession>();
			foreach ((EUserSessionType sessionType, string kind) in s_sessionKinds)
			{
				if (gameSessions.Get(userID, sessionType) is GameSessionRegistration registration)
				{
					sessions.Add(new PortalPlayerSession { Kind = kind, ClientId = registration.ClientID, RegisteredAt = registration.RegisteredAt });
				}
			}

			Int64 lobbyID = registry.GetAllDataFromUser(userID).Select(session => session.currentLobbyID).FirstOrDefault(id => id != -1, -1);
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
				Online = registry.GetSharedDataForUser(userID) != null,
				Agreements = (agreements?.Settings.Required ?? Enumerable.Empty<AgreementDocument>()).Select(d => new PortalAgreement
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
					LiftedBy = lift.Kind == AuditActorKinds.User && lift.By is long lifter && RealtimeMembers.StaffOf(lifter, lifters) is Member liftedBy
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

		// The other accounts of each sanction given to linked accounts in one step, by sanction id. A sibling whose account or row
		// is gone drops out, so the count is what is left.
		internal async Task<Dictionary<long, List<PortalMember>>> SanctionedTogetherAsync(AppDbContext db, long userID, CancellationToken cancellationToken = default)
		{
			List<Sanction> mine = await sanctionRows.GroupedOf(db, userID, cancellationToken);
			if (mine.Count == 0)
			{
				return [];
			}
			List<Guid?> groups = mine.Select(s => s.GroupID).Distinct().ToList();
			List<Sanction> others = await sanctionRows.OthersInGroups(db, groups, userID, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, others.Select(o => o.UserID).ToHashSet());
			return mine.ToDictionary(s => s.ID, s => others.Where(o => o.GroupID == s.GroupID && names.ContainsKey(o.UserID)).OrderBy(o => o.UserID)
				.Select(o => new PortalMember { Id = o.UserID, Name = names[o.UserID].Name, Tag = PlayerTags.Of(names[o.UserID].Tag) }).ToList());
		}

		// The changes to each sanction of a player, oldest first, which only the sanction_edit rows of the audit log keep
		private async Task<Dictionary<long, List<PortalSanctionEdit>>> SanctionEditsAsync(AppDbContext db, long userID, CancellationToken cancellationToken)
		{
			List<AuditLogEntry> rows = await Database.Moderation.SanctionEditRowsOf(db, userID, cancellationToken);
			Dictionary<long, (string Name, int Tag)> names = await nameRows.GetBulk(db, rows.Where(r => r.ActorID != null).Select(r => r.ActorID!.Value).ToHashSet());

			var edits = new Dictionary<long, List<PortalSanctionEdit>>();
			foreach (var row in rows)
			{
				JsonElement details = JsonDocument.Parse(row.Details!).RootElement;
				JsonElement from = details.GetProperty("from");
				JsonElement to = details.GetProperty("to");
				Member? by = row.ActorID is long actor ? RealtimeMembers.StaffOf(actor, names) : null;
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
		private async Task<Dictionary<long, (string Kind, string? Name)>> SanctionMakersAsync(AppDbContext db, long userID, CancellationToken cancellationToken)
		{
			List<Sanction> made = await sanctionRows.SanctionsOf(db, userID, cancellationToken);
			var automated = made.Where(s => s.CreatedByKind == AuditActorKinds.Automation).ToList();
			var rows = new List<(DateTime At, string Action, string Actor)>();
			if (automated.Count > 0)
			{
				List<DateTime> times = automated.Select(s => s.CreatedAt).Distinct().ToList();
				rows = (await Database.Moderation.AutomationRowsAt(db, userID, times, cancellationToken))
					.Select(e => (e.CreatedAt, e.Action, e.Actor)).ToList();
			}
			return made.ToDictionary(s => s.ID, s => (s.CreatedByKind,
				s.CreatedByKind == AuditActorKinds.Automation ? rows.Where(r => r.At == s.CreatedAt && r.Action == s.Type).Select(r => r.Actor).FirstOrDefault() : (string?)null));
		}

		// Sign-ins, devices, addresses and possible duplicates, after one audit row an hour per staff member and player;
		// addresses carry their GeoIP facts and MAC addresses their vendor, without enrichment the files of the service are used.
		// With raw the devices also carry the value the client sent, after a device_reveal audit row on every call
		public async Task<Result<PortalInspection>> InspectAsync(Database.ModerationActor actor, long userID, CancellationToken cancellationToken = default, StaffEnrichment? enrichment = null, bool raw = false)
		{
			enrichment ??= new StaffEnrichment(MaxMindAddressDirectory.Default, OuiRegistry.Default);
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}

			await Database.Moderation.LogInspection(db, actor, userID, DateTime.UtcNow, StaffPlayerActions.InspectionAuditWindow);

			List<UserIdentity> identities = await users.IdentitiesByProvider(db, userID, cancellationToken);
			Database.LastSession? last = await inspection.GetLastSession(db, userID, cancellationToken);
			List<Database.InspectedDevice> devices = await inspection.GetDevices(db, userID, cancellationToken);
			if (raw)
			{
				// every reveal is a row, unlike the inspection window; a failed write shows nothing
				await Database.Moderation.AddAuditEntry(db, actor, ModerationActions.DeviceReveal, AuditTargetKinds.User, userID, null,
					new { devices = devices.Count(d => d.ValueRaw != null) });
			}
			List<Database.InspectedAddress> addresses = await inspection.GetAddresses(db, userID, cancellationToken);
			List<Database.InspectedMachine> machines = await inspection.GetMachines(db, userID, cancellationToken);
			List<Database.DuplicateAccount> duplicates = await inspection.GetDuplicates(db, userID, cancellationToken);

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

		// The facts the player list shows, so the page always agrees with it
		public async Task<PortalPlayer> WithFactsAsync(PortalPlayer player, bool antiCheat, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.StaffPlayerFacts facts = await lists.FactsOfAsync(db, player.Id, antiCheat, DateTime.UtcNow, cancellationToken);
			int waiting = facts.Flagged ? await lists.WaitingSignalsAsync(db, player.Id, antiCheat, cancellationToken) : 0;
			return player with { Flagged = facts.Flagged, WaitingSignals = waiting, Matches = facts.Matches };
		}

		// What a caller with roles.manage may change on the player
		public async Task<PortalPlayer> WithRoleActionsAsync(PortalPlayer player, Database.ModerationActor actor, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			int callerRank = await RoleRules.CallerRankAsync(db, actor);
			int targetRank = await RoleRules.RankAsync(db, player.Id);
			Int64? discordBotUser = await Database.DiscordBotLinks.Get(db, player.Id);
			return player with
			{
				AssignableRoles = RoleRules.Assignable(actor, callerRank, player.Id, targetRank),
				DiscordBotUserId = discordBotUser?.ToString(),
				CanLinkDiscordBot = RoleRules.Check(actor, callerRank, player.Id, targetRank, []) == null
			};
		}
	}
}
