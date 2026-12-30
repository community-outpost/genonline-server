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
using GenOnlineService.Service;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService
{
	// Keeps a match's screenshots of the sanctioned player for as long as the sanction may be questioned
	public sealed class SanctionEvidenceService(IDbContextFactory<AppDbContext> dbFactory, SanctionRepository sanctions, SanctionEvidenceRepository evidence)
	{
		// Needs the permission of the sanction's type
		public async Task<Result<HoldEvidenceResponse>> HoldAsync(Database.ModerationActor actor, long sanctionID, long matchID, IMatchDataStore? store, Func<string, Task<Failure?>> requirePermission)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			string permission = await sanctions.TypeOf(db, sanctionID) switch
			{
				SanctionTypes.Ban => Permissions.ModerationBan,
				SanctionTypes.Mute or SanctionTypes.RoomMute => Permissions.ModerationMute,
				SanctionTypes.Warn => Permissions.ModerationWarn,
				_ => Permissions.ModerationKick,
			};
			// staff who may kick get the same not_found for a sanction they may not give, so a caller without the permission learns nothing
			if (await requirePermission(permission) is Failure denied)
			{
				return await requirePermission(Permissions.ModerationKick) == null ? Result.NotFound("sanction") : denied;
			}

			EvidenceResult result = await evidence.HoldMatchScreenshots(db, store, sanctionID, matchID, actor, DateTime.UtcNow);
			return result.Outcome switch
			{
				EvidenceOutcome.Held => Result.Success(new HoldEvidenceResponse { Held = result.Held, Missing = result.Missing }),
				EvidenceOutcome.SanctionNotFound => Result.NotFound("sanction"),
				EvidenceOutcome.MatchNotFound => Result.NotFound("match"),
				EvidenceOutcome.NotInMatch => Result.Invalid("match_id"),
				EvidenceOutcome.HoldOver => Result.Invalid("sanction_id"),
				_ => Result.Fail(Rest.RestCodes.ServiceUnavailable, new { What = "match_data" }),
			};
		}
	}
}
