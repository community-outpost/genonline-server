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
using Microsoft.EntityFrameworkCore;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// Gives, changes, lifts and deletes the sanctions of players. A change is stored first, then the access reload and the notices apply it
	public sealed class SanctionService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, Names.LiveNames liveNames, SanctionRepository repository, OffenceRepository offences, UserRepository users, InspectionRepository inspection, Rooms.RoomRepository rooms, AccessControl access, ISanctionNotices notices, RoleRepository roleRows, Identity.DeviceRepository deviceRows)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(SanctionService));

		public Task<Result<CreateSanctionResponse>> CreateAsync(Int64 me, Int64 target, CreateSanctionRequest request, Func<string, Task<Failure?>> requirePermission, bool lobbyLines = false)
		{
			if (SanctionNotice.ParseContext(request.Context, out SanctionPlace? place) is Failure invalid)
			{
				return Task.FromResult<Result<CreateSanctionResponse>>(invalid);
			}
			return CreateAsync(SanctionActions.ApiActorOf(me, place?.ToString()), target, request, requirePermission, lobbyLines, place);
		}

		// A staff member's sanction through any route, whose actor names the route in the audit log and must carry the account
		public async Task<Result<CreateSanctionResponse>> CreateAsync(Database.ModerationActor actor, Int64 target, CreateSanctionRequest request, Func<string, Task<Failure?>> requirePermission, bool lobbyLines = false, SanctionPlace? place = null)
		{
			if (actor.UserID is not Int64 staff)
			{
				throw new ArgumentException("A staff sanction needs the acting account", nameof(actor));
			}
			if (request.Type is not SanctionType type)
			{
				return Result.Invalid("type");
			}

			Failure? failure = await requirePermission(SanctionActions.PermissionFor(type));
			if (failure != null)
			{
				return failure.Value;
			}
			if (request.RoomId != null && type != SanctionType.RoomMute)
			{
				return Result.Invalid("room_id");
			}
			if (request.OffenceId is long offenceID)
			{
				(SanctionOffence? offence, OffenceChoice? choice) = await ChooseOffenceAsync(offenceID, target, type, request);
				if (offence == null)
				{
					return Result.Invalid("offence_id");
				}
				actor = new Database.ModerationActor { Kind = actor.Kind, UserID = actor.UserID, Name = actor.Name, Source = actor.Source, Context = actor.Context, Offence = choice, Group = actor.Group };
				request = request with { Reason = String.IsNullOrWhiteSpace(request.Reason) ? offence.PlayerText : request.Reason };
			}

			(List<SanctionTarget> targets, Failure? invalidTarget) = await TargetsOfAsync(type, request);
			if (invalidTarget != null)
			{
				return invalidTarget.Value;
			}

			Result<CreateSanctionResponse> created = type switch
			{
				SanctionType.Kick => await KickAsync(actor, target, request.Reason),
				SanctionType.Warn => await WarnAsync(actor, target, request.DurationS, request.Reason),
				SanctionType.Mute => await MuteAsync(actor, target, request.DurationS, request.Reason),
				SanctionType.RoomMute => await RoomMuteAsync(actor, target, request.RoomId, request.DurationS, request.Reason),
				_ => await BanAsync(actor, target, request.DurationS, request.Reason, targets)
			};
			if (created.Ok && place is SanctionPlace at)
			{
				await notices.PostAsync(at, staff, target, type, request.DurationS, lobbyLines);
			}
			return created;
		}

		public const int MaximumLinkedAccounts = 10;

		// Sanctions the player and the linked accounts staff picked, one sanction each with a shared group. Every account is checked
		// before any is sanctioned, so one that would be refused refuses the group. Each then goes through CreateAsync alone, and a
		// failure after that stops only its own account.
		public async Task<Result<CreateLinkedSanctionsResponse>> CreateLinkedAsync(Database.ModerationActor actor, Int64 player, CreateLinkedSanctionsRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("A staff sanction needs the acting account", nameof(actor));
			// a kick needs the player online and a room mute needs a room, so neither fits a group
			if (request.Type is not SanctionType type || type is not (SanctionType.Warn or SanctionType.Mute or SanctionType.Ban))
			{
				return Result.Invalid("type");
			}
			// the accounts come from the duplicates tab, so only staff who may read it may name them
			if ((await requirePermission(SanctionActions.PermissionFor(type)) ?? await requirePermission(Permissions.PlayersInspect)) is Failure denied)
			{
				return denied;
			}
			long[] ids = request.UserIds ?? [];
			if (ids.Length is 0 or > MaximumLinkedAccounts || ids.Distinct().Count() != ids.Length)
			{
				return Result.Invalid("user_ids");
			}

			string? reason = request.Reason;
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, player))
			{
				return Result.NotFound("user");
			}
			if (request.OffenceId is long offenceID)
			{
				SanctionOffence? offence = await offences.GetEnabled(db, offenceID);
				if (offence == null)
				{
					return Result.Invalid("offence_id");
				}
				reason = String.IsNullOrWhiteSpace(reason) ? offence.PlayerText : reason;
			}
			Failure? invalid = (type is SanctionType.Ban or SanctionType.Warn && String.IsNullOrWhiteSpace(reason) ? Result.Invalid("reason") : (Failure?)null)
				?? (reason != null && reason.Length > ModerationManager.MaximumReasonLength ? SanctionActions.ReasonTooLong() : (Failure?)null)
				?? (type == SanctionType.Warn ? (request.DurationS == null ? (Failure?)null : Result.Invalid("duration_s")) : SanctionActions.CheckDuration(request.DurationS, required: type == SanctionType.Mute));
			if (invalid != null)
			{
				return invalid.Value;
			}

			// only accounts the duplicates tab lists, so the step never sanctions an arbitrary list
			HashSet<long> linked = (await inspection.GetDuplicates(db, player)).Select(d => d.UserID).Append(player).ToHashSet();
			if (!ids.All(linked.Contains))
			{
				return Result.Invalid("user_ids");
			}
			foreach (long id in ids)
			{
				if (CheckModeration(me, id, null) is Failure refused)
				{
					return Result.Fail(refused.Code, new { UserId = id });
				}
			}

			var group = new Database.SanctionGroup(Guid.NewGuid(), ids.Length);
			var member = new Database.ModerationActor { Kind = actor.Kind, UserID = actor.UserID, Name = actor.Name, Source = actor.Source, Context = actor.Context, Group = group };
			var single = new CreateSanctionRequest { Type = type, DurationS = request.DurationS, Reason = request.Reason, OffenceId = request.OffenceId, Suggested = request.Suggested };
			var results = new List<LinkedSanctionResult>();
			foreach (long id in ids)
			{
				Result<CreateSanctionResponse> created;
				try
				{
					created = await CreateAsync(member, id, single, requirePermission);
				}
				catch (Exception ex)
				{
					// the accounts already sanctioned stay, so the answer must still name each one
					s_log.LogError(ex, "Linked sanction of user {UserId} in group {GroupId} failed", id, group.ID);
					created = Result.Fail(GenOnlineService.Rest.RestCodes.ServiceUnavailable);
				}
				results.Add(new LinkedSanctionResult { UserId = id, SanctionId = created.Ok ? created.Data!.SanctionId : null, Error = created.Ok ? null : created.Code });
			}
			return Result.Success(new CreateLinkedSanctionsResponse { GroupId = group.ID, Results = results.ToArray() });
		}

		// Reads an enabled offence and recomputes its suggestion for the player, as the step the client sent may be stale. The audit
		// details keep both outcomes only when the staff member departs from the suggestion.
		private async Task<(SanctionOffence? Offence, OffenceChoice? Choice)> ChooseOffenceAsync(Int64 offenceID, Int64 target, SanctionType type, CreateSanctionRequest request)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			SanctionOffence? offence = await offences.GetEnabled(db, offenceID);
			if (offence == null)
			{
				return (null, null);
			}

			OffenceSuggestion suggestion = await offences.SuggestAsync(db, offence, target, DateTime.UtcNow);
			OffenceStep step = Database.Offences.LadderOf(offence)[suggestion.Step];
			long? durationS = type == SanctionType.Kick ? null : request.DurationS;
			bool departs = !step.Matches(type, durationS);
			object details = new
			{
				id = offence.ID,
				code = offence.Code,
				step = suggestion.Step,
				count = suggestion.Count,
				shown_step = request.Suggested,
				suggested = departs ? Outcome(step.Type, step.DurationS) : null,
				chosen = departs ? Outcome(type, durationS) : null
			};
			return (offence, new OffenceChoice(offence.ID, details));
		}

		private static object Outcome(SanctionType type, long? durationS) =>
			new { type = SanctionActions.TypeName(type), duration_s = durationS, permanent = type == SanctionType.Ban && durationS == null };

		public const int MaximumTargetDevices = 50;
		public const int MaximumBlockedAddresses = 10;
		public const long MaximumAddressBlockS = 7 * 86400;

		// Devices are keys the staff portal shows (the hex of a device hash), of any account, and only hardware kinds; an address block
		// needs its own end of at most seven days, since an address is soon someone else's
		private async Task<(List<SanctionTarget> Targets, Failure? Failure)> TargetsOfAsync(SanctionType type, CreateSanctionRequest request)
		{
			IReadOnlyList<string> keys = request.Devices ?? [];
			IReadOnlyList<string> addresses = request.BlockedAddresses ?? [];
			if (keys.Count == 0 && addresses.Count == 0)
			{
				return request.AddressBlockS == null ? ([], null) : ([], Result.Invalid("address_block_s"));
			}
			if (type != SanctionType.Ban)
			{
				return ([], Result.Invalid(keys.Count > 0 ? "devices" : "blocked_addresses"));
			}

			var targets = new List<SanctionTarget>();
			if (keys.Count > 0)
			{
				List<byte[]> hashes = new();
				foreach (string key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
				{
					byte[] hash;
					try
					{
						hash = Convert.FromHexString(key);
					}
					catch (FormatException)
					{
						return ([], Result.Invalid("devices"));
					}
					if (hash.Length != Device.ValueHmacLength)
					{
						return ([], Result.Invalid("devices"));
					}
					hashes.Add(hash);
				}
				if (hashes.Count > MaximumTargetDevices)
				{
					return ([], Result.Invalid("devices"));
				}

				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				var known = await deviceRows.KnownValues(db, hashes);
				known.RemoveAll(d => !SanctionTargetKinds.IsDevice(d.Kind));
				if (hashes.Any(h => !known.Any(d => d.ValueHmac.AsSpan().SequenceEqual(h))))
				{
					return ([], Result.Invalid("devices"));
				}
				targets.AddRange(known.Select(d => new SanctionTarget { Kind = d.Kind, ValueHmac = d.ValueHmac }));
			}

			if (addresses.Count > 0)
			{
				if (request.AddressBlockS is not long seconds || seconds < SanctionActions.MinimumDurationS || seconds > MaximumAddressBlockS)
				{
					return ([], Result.Invalid("address_block_s"));
				}
				List<string> ips = new();
				foreach (string address in addresses)
				{
					if (!System.Net.IPAddress.TryParse(address?.Trim(), out _))
					{
						return ([], Result.Invalid("blocked_addresses"));
					}
					ips.Add(IPHelpers.NormalizeIP(address.Trim()));
				}
				if (ips.Distinct().Count() > MaximumBlockedAddresses)
				{
					return ([], Result.Invalid("blocked_addresses"));
				}
				DateTime until = DateTime.UtcNow.AddSeconds(seconds);
				targets.AddRange(ips.Distinct().Select(ip => new SanctionTarget { Kind = SanctionTargetKinds.Ip, Ip = ip, ExpiresAt = until }));
			}
			else if (request.AddressBlockS != null)
			{
				return ([], Result.Invalid("address_block_s"));
			}
			return (targets, null);
		}

		// By any actor, such as an automated rule: staff are never sanctioned this way, a ban disconnects the player on every copy through the access reload,
		// and a ban or mute is refused with conflict while one of its type is active.
		public async Task<Result<CreateSanctionResponse>> ApplyAsync(Database.ModerationActor actor, Int64 target, SanctionType type, long? durationS, string? reason, IReadOnlyList<SanctionTarget>? targets = null)
		{
			if (target <= 0)
			{
				return Result.Invalid("id");
			}
			// a room mute names its room, which only staff pick
			if (type == SanctionType.RoomMute)
			{
				return Result.Invalid("type");
			}
			if (type is SanctionType.Ban or SanctionType.Warn && String.IsNullOrWhiteSpace(reason))
			{
				return Result.Invalid("reason");
			}
			if (reason != null && reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}
			Failure? duration = type switch
			{
				SanctionType.Mute => SanctionActions.CheckDuration(durationS, required: true),
				SanctionType.Ban => SanctionActions.CheckDuration(durationS, required: false),
				_ => null
			};
			if (duration != null)
			{
				return duration.Value;
			}
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				// a role holding a permission that needs a second factor keeps its holder out of automated sanctions
				if (await roleRows.IsExemptFromAutomationAsync(db, target))
				{
					return Result.Fail(ErrorCodes.ModerationTargetOutranks);
				}
			}

			return type switch
			{
				SanctionType.Kick => await KickAsActorAsync(actor, target, reason),
				SanctionType.Warn => await WarnAsActorAsync(actor, target, reason),
				SanctionType.Mute => await MuteAsActorAsync(actor, target, DateTime.UtcNow.AddSeconds(durationS!.Value), reason, unlessActive: true),
				_ => await BanAsActorAsync(actor, target, durationS == null ? null : DateTime.UtcNow.AddSeconds(durationS.Value), reason, targets, unlessActive: true)
			};
		}

		public static Failure AlreadyActive() => Result.Fail(GenOnlineService.Rest.RestCodes.Conflict, new { What = "sanction" });

		// Adds the sanction only while none of its type is active, null when one is. The row lock on the player makes
		// every other such add for this player wait for the commit, on every copy, so two never both see none.
		private async Task<Sanction?> AddUnlessActiveAsync(AppDbContext db, Int64 target, string type, string? reason, DateTime? expiresAt, Database.ModerationActor actor, IReadOnlyList<SanctionTarget>? targets = null)
		{
			await using var transaction = await db.Database.BeginTransactionAsync();
			await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM users WHERE id = {target} FOR UPDATE");
			if (await SanctionRepository.ActiveSanctions(db, type, DateTime.UtcNow).AnyAsync(s => s.UserID == target))
			{
				return null;
			}
			Sanction sanction = await repository.AddSanction(db, target, type, reason, expiresAt, actor, targets: targets);
			await transaction.CommitAsync();
			return sanction;
		}

		private async Task<Result<CreateSanctionResponse>> KickAsync(Database.ModerationActor actor, Int64 target, string? reason)
		{
			Failure? failure = CheckModeration(actor.UserID!.Value, target, reason);
			if (failure != null)
			{
				return failure.Value;
			}

			return await KickAsActorAsync(actor, target, reason);
		}

		private async Task<Result<CreateSanctionResponse>> KickAsActorAsync(Database.ModerationActor actor, Int64 target, string? reason)
		{
			// without a backplane only this copy can hold the target, with one another copy may
			bool here = notices.IsConnectedHere(target);
			if (!here && !notices.MayBeConnectedElsewhere)
			{
				return await TargetOfflineAsync(target);
			}
			if (reason?.Length > ModerationManager.MaximumReasonLength)
			{
				AppMetrics.RecordSecurityAction(EModerationAction.Kick.ToMetricLabel(), "reason_too_long");
				return SanctionActions.ReasonTooLong();
			}

			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				// The kick is stored before it is applied and kept only when it was applied, so the sanction, the audit row and the kick always agree
				await using var transaction = await db.Database.BeginTransactionAsync();
				Sanction kick = await repository.AddKick(db, target, reason ?? String.Empty, actor);
				if (await notices.KickAsync(target, reason, confirmElsewhere: !here) || here)
				{
					await transaction.CommitAsync();
					return Result.Success(new CreateSanctionResponse { SanctionId = kick.ID });
				}
				await transaction.RollbackAsync();
			}
			AppMetrics.RecordSecurityAction(EModerationAction.Kick.ToMetricLabel(), "target_offline");
			return await TargetOfflineAsync(target);
		}

		private async Task<Failure> TargetOfflineAsync(Int64 target)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await users.Exists(db, target) ? Result.Fail(ErrorCodes.ModerationTargetOffline) : Result.NotFound("user");
		}

		private async Task<Result<CreateSanctionResponse>> WarnAsync(Database.ModerationActor actor, Int64 target, long? durationS, string? reason)
		{
			Failure? failure = CheckModeration(actor.UserID!.Value, target, reason, reasonRequired: true);
			if (failure != null)
			{
				return failure.Value;
			}
			if (durationS != null)
			{
				return Result.Invalid("duration_s");
			}

			return await WarnAsActorAsync(actor, target, reason);
		}

		// Ends as it starts like a kick, so no check of active sanctions ever sees it. A player who is offline gets it at the next sign-in.
		private async Task<Result<CreateSanctionResponse>> WarnAsActorAsync(Database.ModerationActor actor, Int64 target, string? reason)
		{
			Sanction warning;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				if (!await users.Exists(db, target))
				{
					return Result.NotFound("user");
				}
				warning = await repository.AddWarning(db, target, reason!, actor);
			}

			await notices.TellAsync(target, SanctionActions.WarningNotice(warning));
			return Result.Success(new CreateSanctionResponse { SanctionId = warning.ID });
		}

		// The player closed the warning in the game. Only the player's own warning counts, and closing it again changes nothing.
		public async Task<Result<Empty>> AcknowledgeWarningAsync(Int64 me, Int64 sanctionID)
		{
			if (sanctionID <= 0)
			{
				return Result.Invalid("sanction_id");
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (await repository.AcknowledgeWarning(db, me, sanctionID, DateTime.UtcNow))
			{
				return Result.Success();
			}
			// someone else's warning looks like one that does not exist
			return Result.NotFound("sanction");
		}

		private async Task<Result<CreateSanctionResponse>> MuteAsync(Database.ModerationActor actor, Int64 target, long? durationS, string? reason)
		{
			Failure? failure = CheckModeration(actor.UserID!.Value, target, reason) ?? SanctionActions.CheckDuration(durationS, required: true);
			if (failure != null)
			{
				return failure.Value;
			}

			return await MuteAsActorAsync(actor, target, DateTime.UtcNow.AddSeconds(durationS!.Value), reason);
		}

		private async Task<Result<CreateSanctionResponse>> RoomMuteAsync(Database.ModerationActor actor, Int64 target, long? roomID, long? durationS, string? reason)
		{
			Failure? failure = CheckModeration(actor.UserID!.Value, target, reason) ?? SanctionActions.CheckDuration(durationS, required: true);
			if (failure != null)
			{
				return failure.Value;
			}
			if (roomID is not (>= 0 and <= Int16.MaxValue))
			{
				return Result.Invalid("room_id");
			}

			DateTime expiresAt = DateTime.UtcNow.AddSeconds(durationS!.Value);
			Sanction mute;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				if (!await rooms.ExistsAsync(db, roomID.Value))
				{
					return Result.Invalid("room_id");
				}
				if (!await users.Exists(db, target))
				{
					return Result.NotFound("user");
				}
				mute = await repository.AddSanction(db, target, SanctionTypes.RoomMute, reason, expiresAt, actor, (Int16)roomID.Value);
			}

			await notices.TellAsync(target, RoomMuteNotice(mute));
			return Result.Success(new CreateSanctionResponse { SanctionId = mute.ID });
		}

		private static ModerationNoticeEvent RoomMuteNotice(Sanction mute) => new ModerationNoticeEvent
		{
			Action = ModerationAction.Mute,
			Reason = String.IsNullOrEmpty(mute.Reason) ? null : mute.Reason,
			ExpiresAt = mute.ExpiresAt,
			ChannelId = Database.Chat.ChannelConversationKey(mute.RoomID ?? -1)
		};

		private async Task<Result<CreateSanctionResponse>> MuteAsActorAsync(Database.ModerationActor actor, Int64 target, DateTime expiresAt, string? reason, bool unlessActive = false)
		{
			Sanction mute;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				if (!await users.Exists(db, target))
				{
					return Result.NotFound("user");
				}
				Sanction? added = unlessActive
					? await AddUnlessActiveAsync(db, target, SanctionTypes.Mute, reason, expiresAt, actor)
					: await repository.AddSanction(db, target, SanctionTypes.Mute, reason, expiresAt, actor);
				if (added == null)
				{
					return AlreadyActive();
				}
				mute = added;

				// lobbies show the mute from the reloaded view
				await access.Reload(db);
			}

			ModerationNoticeEvent notice = new ModerationNoticeEvent { Action = ModerationAction.Mute, Reason = String.IsNullOrEmpty(reason) ? null : reason, ExpiresAt = expiresAt };
			await notices.TellAsync(target, notice);
			await notices.MuteChangedAsync(target, expiresAt);
			return Result.Success(new CreateSanctionResponse { SanctionId = mute.ID });
		}

		private async Task<Result<CreateSanctionResponse>> BanAsync(Database.ModerationActor actor, Int64 target, long? durationS, string? reason, IReadOnlyList<SanctionTarget> targets)
		{
			Failure? failure = CheckModeration(actor.UserID!.Value, target, reason, reasonRequired: true) ?? SanctionActions.CheckDuration(durationS, required: false);
			if (failure != null)
			{
				return failure.Value;
			}

			return await BanAsActorAsync(actor, target, durationS == null ? null : DateTime.UtcNow.AddSeconds(durationS.Value), reason, targets);
		}

		private async Task<Result<CreateSanctionResponse>> BanAsActorAsync(Database.ModerationActor actor, Int64 target, DateTime? expiresAt, string? reason, IReadOnlyList<SanctionTarget>? targets = null, bool unlessActive = false)
		{
			Sanction ban;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				if (!await users.Exists(db, target))
				{
					return Result.NotFound("user");
				}
				Sanction? added = unlessActive
					? await AddUnlessActiveAsync(db, target, SanctionTypes.Ban, reason, expiresAt, actor, targets)
					: await repository.AddSanction(db, target, SanctionTypes.Ban, reason, expiresAt, actor, targets: targets);
				if (added == null)
				{
					return AlreadyActive();
				}
				ban = added;

				// the reload refuses new connections and revokes and closes the game sessions at once
				await access.Reload(db);
			}
			return Result.Success(new CreateSanctionResponse { SanctionId = ban.ID });
		}

		// Any staff permission reads the list, kicks are never active
		public async Task<Result<SanctionsResponse>> ListAsync(Int64 target, bool activeOnly)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, target))
			{
				return Result.NotFound("user");
			}

			List<Sanction> rows = await repository.GetSanctions(db, target, activeOnly);
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, rows.Where(r => r.CreatedByID != null).Select(r => r.CreatedByID!.Value));
			List<long> ids = rows.Select(r => r.ID).ToList();
			HashSet<long> hardware = await repository.WithDeviceTargets(db, ids);
			DateTime now = DateTime.UtcNow;
			HashSet<long> blocks = await repository.WithAddressBlocks(db, ids, now);

			SanctionInfo[] sanctions = rows.Select(row => new SanctionInfo
			{
				Id = row.ID,
				Type = SanctionActions.TypeOf(row.Type),
				Reason = String.IsNullOrEmpty(row.Reason) ? null : row.Reason,
				CreatedAt = row.CreatedAt,
				ExpiresAt = row.Type is SanctionTypes.Kick or SanctionTypes.Warn ? null : row.ExpiresAt,
				LiftedAt = row.LiftedAt,
				Hardware = hardware.Contains(row.ID),
				AddressBlock = blocks.Contains(row.ID),
				AcknowledgedAt = row.AcknowledgedAt,
				CreatedBy = row.CreatedByID is long creator ? RealtimeMembers.StaffOf(creator, names) : null,
				ReplacesId = row.ReplacesID,
				OffenceId = row.OffenceID,
				RoomId = row.RoomID
			}).ToArray();
			return Result.Success(new SanctionsResponse { Sanctions = sanctions });
		}

		public const int MaximumLookupKeys = 50;

		private static SanctionTargetInfo InfoOf(SanctionTarget t, Member? player = null) => new SanctionTargetInfo
		{
			Id = t.ID,
			SanctionId = t.SanctionID,
			Kind = t.Kind,
			Fingerprint = t.ValueHmac == null ? null : Database.StaffInspection.FingerprintOf(t.ValueHmac),
			Key = t.ValueHmac == null ? null : Database.StaffInspection.KeyOf(t.ValueHmac),
			Ip = t.Ip,
			ExpiresAt = t.ExpiresAt,
			CreatedAt = t.CreatedAt,
			Player = player
		};

		// The devices and addresses one ban covers; moderation.ban, like lifting it
		public async Task<Result<SanctionTargetsResponse>> TargetsAsync(Int64 sanctionID, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationBan) is Failure denied)
			{
				return denied;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await repository.IsBan(db, sanctionID))
			{
				return Result.NotFound("sanction");
			}
			List<SanctionTarget> rows = await repository.TargetsOf(db, sanctionID);
			return Result.Success(new SanctionTargetsResponse { Targets = rows.Select(t => InfoOf(t)).ToArray() });
		}

		// Every active ban that targets one of these device keys, so staff can free a shared machine from all of them
		public async Task<Result<SanctionTargetsResponse>> DeviceBansAsync(IReadOnlyList<string> keys, Func<string, Task<Failure?>> requirePermission)
		{
			if (await requirePermission(Permissions.ModerationBan) is Failure denied)
			{
				return denied;
			}
			List<byte[]> hashes = new();
			foreach (string key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
			{
				byte[] hash;
				try
				{
					hash = Convert.FromHexString(key);
				}
				catch (FormatException)
				{
					return Result.Invalid("key");
				}
				if (hash.Length != Device.ValueHmacLength)
				{
					return Result.Invalid("key");
				}
				hashes.Add(hash);
			}
			if (hashes.Count == 0 || hashes.Count > MaximumLookupKeys)
			{
				return Result.Invalid("key");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			var rows = await repository.BansOnDevices(db, DateTime.UtcNow, hashes);
			Dictionary<long, (string Name, int Tag)> names = await liveNames.OfAsync(db, rows.Select(r => r.Owner).Distinct());
			return Result.Success(new SanctionTargetsResponse { Targets = rows.Select(r => InfoOf(r.Target, RealtimeMembers.StaffOf(r.Owner, names))).ToArray() });
		}

		// Removes one device or address from a ban, with a reason in the audit log; the ban itself stays. Needs moderation.ban, like lifting it.
		public async Task<Result<Empty>> RemoveTargetAsync(Database.ModerationActor actor, Int64 sanctionID, Int64 targetID, string? reason, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("Removing a ban target needs the acting account", nameof(actor));
			if (await requirePermission(Permissions.ModerationBan) is Failure denied)
			{
				return denied;
			}
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Sanction? sanction = await repository.GetBan(db, sanctionID);
			SanctionTarget? target = sanction == null ? null : await repository.GetTarget(db, sanctionID, targetID);
			if (sanction == null || target == null)
			{
				return Result.NotFound("sanction_target");
			}
			reason = reason?.Trim();
			if (CheckModeration(me, sanction.UserID, reason, reasonRequired: true) is Failure failure)
			{
				return failure;
			}

			await using var transaction = await db.Database.BeginTransactionAsync();
			// a concurrent removal already wrote its own row
			if (await repository.DeleteTargets(db, [targetID]) == 0)
			{
				return Result.Success();
			}
			audit.AddEntry(db, actor, ModerationActions.SanctionTargetRemove, AuditTargetKinds.User, sanction.UserID, reason, new
			{
				sanction_id = sanction.ID,
				kind = target.Kind,
				key = target.ValueHmac == null ? null : Database.StaffInspection.KeyOf(target.ValueHmac),
				ip = target.Ip,
				expires_at = target.ExpiresAt
			}, DateTime.UtcNow);
			await db.SaveChangesAsync();
			await transaction.CommitAsync();
			db.ChangeTracker.Clear();
			return Result.Success();
		}

		// Lifts one mute or ban of this environment, lifting one that already ended succeeds and is still audited
		public Task<Result<Empty>> LiftAsync(Int64 me, Int64 sanctionID, string? reason, Func<string, Task<Failure?>> requirePermission)
			=> LiftAsync(SanctionActions.ApiActorOf(me), sanctionID, reason, requirePermission);

		// removeHardware: see LiftSanctionRequest
		public async Task<Result<Empty>> LiftAsync(Database.ModerationActor actor, Int64 sanctionID, string? reason, Func<string, Task<Failure?>> requirePermission, bool removeHardware = false)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("Lifting a sanction needs the acting account", nameof(actor));
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Sanction? sanction = sanctionID > 0 ? await repository.GetSanction(db, sanctionID) : null;
			// a kick or a warning ended as it started, so there is nothing to lift or change
			if (sanction == null || sanction.Type is not (SanctionTypes.Mute or SanctionTypes.RoomMute or SanctionTypes.Ban))
			{
				return Result.NotFound("sanction");
			}

			string permission = SanctionActions.PermissionFor(SanctionActions.TypeOf(sanction.Type));
			Failure? failure = await requirePermission(permission) ?? CheckModeration(me, sanction.UserID, reason);
			if (failure != null)
			{
				return failure.Value;
			}

			// rows of a sign-in provider or another tool are managed there, like the bans revoke of the CLI
			if (sanction.Source != AuthoritySources.Local)
			{
				return Result.NotFound("sanction");
			}

			if (!removeHardware)
			{
				await LiftAndReloadAsync(db, sanction, reason, actor);
				return Result.Success();
			}

			if (sanction.Type != SanctionTypes.Ban)
			{
				return Result.Invalid("remove_hardware");
			}
			reason = reason?.Trim();
			if (String.IsNullOrEmpty(reason))
			{
				return Result.Invalid("reason");
			}
			HardwareUnlock unlock = await FindHardwareUnlockAsync(db, sanction, DateTime.UtcNow);
			if (unlock.Refusal(me) is Failure refused)
			{
				return refused;
			}

			await using (var transaction = await db.Database.BeginTransactionAsync())
			{
				await repository.LiftSanction(db, sanction.ID, reason, actor);
				await unlock.RemoveAsync(db, reason, actor);
				await transaction.CommitAsync();
			}
			await ReloadAfterLiftAsync(db, sanction);
			return Result.Success();
		}

		public async Task<HardwareUnlock> FindHardwareUnlockAsync(AppDbContext db, Sanction sanction, DateTime now) => new HardwareUnlock(staffRoles, repository, audit, sanction, await HardwareTargetsOfAsync(db, sanction, now));

		// The device targets that stop the player from signing in once the ban ends: those on another account's active ban that match
		// one of the player's own machine ids, volume serials or MACs (the same kind and hash, as EvasionCheck matches), with the owner
		// of each ban, and every device target of the ban itself, which ends with the lift anyway. The player's other active bans keep
		// theirs: a ban never matches its own player, so removing them would only let the next account on that machine through
		private async Task<List<(SanctionTarget Target, Int64 Owner)>> HardwareTargetsOfAsync(AppDbContext db, Sanction sanction, DateTime now)
		{
			List<(string Kind, byte[] ValueHmac)> mine = (await deviceRows.ValuesOf(db, sanction.UserID))
				.Where(d => SanctionTargetKinds.IsDevice(d.Kind)).Select(d => (d.Kind, d.ValueHmac)).ToList();
			List<byte[]> hashes = mine.Select(d => d.ValueHmac).ToList();
			List<(SanctionTarget Target, Int64 Owner)> found = new();
			if (hashes.Count > 0)
			{
				var matched = await repository.BansOnDevices(db, now, hashes, exceptOwner: sanction.UserID);
				// the same hash under another kind is another identifier
				found.AddRange(matched.Where(m => mine.Any(d => d.Kind == m.Target.Kind && d.ValueHmac.AsSpan().SequenceEqual(m.Target.ValueHmac)))
					.Select(m => (m.Target, m.Owner)));
			}
			List<SanctionTarget> own = await repository.DeviceTargetsOf(db, sanction.ID);
			found.AddRange(own.Select(t => (t, sanction.UserID)));
			return found;
		}

		// Changes the end or the reason the player reads of an active local mute or ban and keeps its ID. Any holder of the permission that
		// creates the type may change any such sanction, including one another staff member gave.
		public async Task<Result<Empty>> EditAsync(Database.ModerationActor actor, Int64 sanctionID, EditSanctionRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("Editing a sanction needs the acting account", nameof(actor));
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Sanction? sanction = sanctionID > 0 ? await repository.GetTracked(db, sanctionID) : null;
			// a kick or a warning ended as it started, so there is nothing to lift or change
			if (sanction == null || sanction.Type is not (SanctionTypes.Mute or SanctionTypes.RoomMute or SanctionTypes.Ban))
			{
				return Result.NotFound("sanction");
			}

			string? changeReason = request.ChangeReason?.Trim();
			Failure? failure = await requirePermission(SanctionActions.PermissionFor(SanctionActions.TypeOf(sanction.Type)))
				?? CheckModeration(me, sanction.UserID, changeReason, reasonRequired: true);
			if (failure != null)
			{
				return failure.Value;
			}
			if (sanction.Source != AuthoritySources.Local)
			{
				return Result.NotFound("sanction");
			}

			DateTime now = DateTime.UtcNow;
			if (!Database.SanctionRules.IsActive(sanction, now))
			{
				return Result.Invalid("sanction_id");
			}

			bool permanent = request.Permanent == true;
			bool changesEnd = permanent || request.ExpiresAt != null;
			string? reason = request.Reason == null ? sanction.Reason : request.Reason.Trim() is { Length: > 0 } trimmed ? trimmed : null;
			if ((!changesEnd && request.Reason == null) || (permanent && request.ExpiresAt != null))
			{
				return Result.Invalid("expires_at");
			}
			if (reason != null && reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}
			if (sanction.Type == SanctionTypes.Ban && reason == null)
			{
				return Result.Invalid("reason");
			}

			DateTime? fromExpires = sanction.ExpiresAt;
			string? fromReason = sanction.Reason;
			if (changesEnd && !Database.SanctionRules.TrySetExpiry(sanction, permanent ? null : request.ExpiresAt!.Value.ToUniversalTime(), now))
			{
				return Result.Invalid("expires_at");
			}
			sanction.Reason = reason;

			audit.AddEntry(db, actor, ModerationActions.SanctionEdit, AuditTargetKinds.User, sanction.UserID, changeReason,
				new
				{
					sanction_id = sanction.ID,
					type = sanction.Type,
					from = new { expires_at = fromExpires, reason = fromReason },
					to = new { expires_at = sanction.ExpiresAt, reason = sanction.Reason }
				}, now);
			try
			{
				await db.SaveChangesAsync();
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			if (sanction.Type == SanctionTypes.RoomMute)
			{
				await notices.TellAsync(sanction.UserID, RoomMuteNotice(sanction));
				return Result.Success();
			}

			// a ban end reaches the connection checks at once, a mute end reaches the lobby view
			await access.Reload(db);
			bool mute = sanction.Type == SanctionTypes.Mute;
			await notices.TellAsync(sanction.UserID, new ModerationNoticeEvent { Action = mute ? ModerationAction.Mute : ModerationAction.Ban, Reason = sanction.Reason, ExpiresAt = sanction.ExpiresAt });
			if (mute)
			{
				// another mute of the player may run longer
				Sanction? longest = await repository.GetActiveMute(db, sanction.UserID);
				await notices.MuteChangedAsync(sanction.UserID, longest == null ? null : AccessControl.MutedUntilOf(longest));
			}
			return Result.Success();
		}

		// Replaces an active local mute with a ban in one step. A type never changes in place because permissions, enforcement and appeals key on it.
		public async Task<Result<CreateSanctionResponse>> EscalateAsync(Database.ModerationActor actor, Int64 sanctionID, EscalateSanctionRequest request, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("Escalating a sanction needs the acting account", nameof(actor));
			if (await requirePermission(Permissions.ModerationBan) is Failure denied)
			{
				return denied;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Sanction? mute = sanctionID > 0 ? await repository.GetSanction(db, sanctionID) : null;
			if (mute == null)
			{
				return Result.NotFound("sanction");
			}

			string? reason = request.Reason?.Trim();
			string? changeReason = request.ChangeReason?.Trim();
			bool permanent = request.Permanent == true;
			Failure? failure = CheckModeration(me, mute.UserID, reason, reasonRequired: true)
				?? (String.IsNullOrEmpty(changeReason) ? Result.Invalid("change_reason") : changeReason.Length > ModerationManager.MaximumReasonLength ? SanctionActions.ReasonTooLong() : (Failure?)null)
				?? (permanent ? (request.DurationS == null ? null : Result.Invalid("duration_s")) : SanctionActions.CheckDuration(request.DurationS, required: true));
			if (failure != null)
			{
				return failure.Value;
			}

			// rows of a sign-in provider or another tool are managed there
			if (mute.Source != AuthoritySources.Local)
			{
				return Result.NotFound("sanction");
			}

			Sanction? ban = mute.Type == SanctionTypes.Mute
				? await repository.EscalateMute(db, mute.ID, reason!, permanent ? null : DateTime.UtcNow.AddSeconds(request.DurationS!.Value), changeReason!, actor)
				: null;
			if (ban == null)
			{
				return Result.Invalid("sanction_id");
			}

			// the reload disconnects the player on every copy with the ban notice, as a new ban does
			await access.Reload(db);
			return Result.Success(new CreateSanctionResponse { SanctionId = ban.ID });
		}

		// Removes a mute, ban or kick record of this environment with its appeal and evidence, ending an active mute or ban first as a lift does
		public async Task<Result<Empty>> DeleteAsync(Database.ModerationActor actor, Int64 sanctionID, string? reason, GenOnlineService.Service.IMatchDataStore? store, Func<string, Task<Failure?>> requirePermission)
		{
			Int64 me = actor.UserID ?? throw new ArgumentException("Deleting a sanction needs the acting account", nameof(actor));
			if (await requirePermission(Permissions.SanctionsDelete) is Failure denied)
			{
				return denied;
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			Sanction? sanction = sanctionID > 0 ? await repository.GetSanction(db, sanctionID) : null;
			if (sanction == null || sanction.Source != AuthoritySources.Local)
			{
				return Result.NotFound("sanction");
			}

			Failure? failure = CheckModeration(me, sanction.UserID, reason, reasonRequired: true);
			if (failure != null)
			{
				return failure.Value;
			}

			// a delete refused for a missing store must not end the sanction
			if (!await repository.CanDeleteSanctionRecord(db, store, sanction.ID))
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.ServiceUnavailable, new { What = "match_data" });
			}

			if (sanction.Type != SanctionTypes.Kick && sanction.LiftedAt == null && (sanction.ExpiresAt == null || sanction.ExpiresAt > DateTime.UtcNow))
			{
				await LiftAndReloadAsync(db, sanction, reason, actor);
			}

			return await repository.DeleteSanctionRecord(db, store, sanction.ID, reason!, actor)
				? Result.Success()
				: Result.Fail(GenOnlineService.Rest.RestCodes.ServiceUnavailable, new { What = "match_data" });
		}

		private async Task LiftAndReloadAsync(AppDbContext db, Sanction sanction, string? reason, Database.ModerationActor actor)
		{
			await repository.LiftSanction(db, sanction.ID, reason ?? String.Empty, actor);
			await ReloadAfterLiftAsync(db, sanction);
		}

		private async Task ReloadAfterLiftAsync(AppDbContext db, Sanction sanction)
		{
			if (sanction.Type == SanctionTypes.RoomMute)
			{
				// another mute in the same room may still run
				if (await repository.GetActiveRoomMute(db, sanction.UserID, sanction.RoomID ?? -1) == null)
				{
					await notices.TellAsync(sanction.UserID, new ModerationNoticeEvent { Action = ModerationAction.Unmute, ChannelId = Database.Chat.ChannelConversationKey(sanction.RoomID ?? -1) });
				}
				return;
			}

			// a ban lets the player connect again without waiting for the reload tick, a mute leaves the lobby view current
			await access.Reload(db);
			if (sanction.Type == SanctionTypes.Mute)
			{
				// another mute of the player may still run
				Sanction? remaining = await repository.GetActiveMute(db, sanction.UserID);
				if (remaining == null)
				{
					await notices.TellAsync(sanction.UserID, new ModerationNoticeEvent { Action = ModerationAction.Unmute });
				}
				await notices.MuteChangedAsync(sanction.UserID, remaining == null ? null : AccessControl.MutedUntilOf(remaining));
			}
		}

		// staff never act on themselves
		private Failure? CheckModeration(Int64 me, Int64 target, string? reason, bool reasonRequired = false)
		{
			if (target <= 0 || target == me)
			{
				return Result.Invalid("id");
			}
			if (reasonRequired && String.IsNullOrWhiteSpace(reason))
			{
				return Result.Invalid("reason");
			}
			if (reason != null && reason.Length > ModerationManager.MaximumReasonLength)
			{
				return SanctionActions.ReasonTooLong();
			}
			if (!staffRoles.CanModerate(me, target))
			{
				return Result.Fail(ErrorCodes.ModerationTargetOutranks);
			}
			return null;
		}
	}

	// The device targets a lift with remove_hardware takes away, found before the lift and removed in its transaction
	public sealed class HardwareUnlock(StaffRoleMap staffRoles, SanctionRepository repository, AuditRepository audit, Sanction sanction, List<(SanctionTarget Target, Int64 Owner)> targets)
	{
		// a ban of a staff member is only changed by someone who outranks them, as when removing one device. That holds for the
		// unlocked player too: an appeal decision checks no rank, and the lifted ban loses its device targets here
		public Failure? Refusal(Int64 me) =>
			targets.Select(t => t.Owner).Append(sanction.UserID).Distinct().Any(owner => !staffRoles.CanModerate(me, owner))
				? Result.Fail(ErrorCodes.ModerationTargetOutranks)
				: null;

		// Deletes the targets with one audit row per changed ban and saves; runs inside the caller's transaction
		public async Task RemoveAsync(AppDbContext db, string reason, Database.ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			foreach (var ban in targets.GroupBy(u => (u.Target.SanctionID, u.Owner)))
			{
				List<Int64> ids = ban.Select(u => u.Target.ID).ToList();
				// a concurrent removal already wrote its own rows
				int removed = await repository.DeleteTargets(db, ids);
				if (removed == 0)
				{
					continue;
				}
				audit.AddEntry(db, actor, ModerationActions.SanctionTargetRemove, AuditTargetKinds.User, ban.Key.Owner, reason, new
				{
					sanction_id = ban.Key.SanctionID,
					lifted_sanction_id = sanction.ID,
					unlocked_user_id = sanction.UserID,
					removed,
					kinds = ban.Select(u => u.Target.Kind).Distinct().Order(StringComparer.Ordinal).ToArray(),
					keys = ban.Select(u => Database.StaffInspection.KeyOf(u.Target.ValueHmac!)).ToArray()
				}, now);
			}
			await db.SaveChangesAsync();
			db.ChangeTracker.Clear();
		}
	}
}
