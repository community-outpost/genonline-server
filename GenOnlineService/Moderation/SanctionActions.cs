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

namespace GenOnlineService
{
	// The rules of sanctions that need no database: names, permissions, lengths and actors
	public static class SanctionActions
	{
		public const long MinimumDurationS = Database.SanctionRules.MinimumDurationS;
		public const long MaximumDurationS = Database.SanctionRules.MaximumDurationS;

		public static string PermissionFor(SanctionType type) => type switch
		{
			SanctionType.Kick => Permissions.ModerationKick,
			SanctionType.Warn => Permissions.ModerationWarn,
			SanctionType.Mute or SanctionType.RoomMute => Permissions.ModerationMute,
			_ => Permissions.ModerationBan
		};

		// A staff action through the realtime hub
		public static Database.ModerationActor ActorOf(Int64 userID) => new Database.ModerationActor
		{
			Kind = AuditActorKinds.User,
			UserID = userID,
			Name = $"user:{userID}",
			Source = ModerationSources.Realtime
		};

		// A staff action through the REST API, such as these sanction endpoints and the staff rename
		public static Database.ModerationActor ApiActorOf(Int64 userID, string? context = null) => Database.ModerationActor.Api(userID, context);

		public static ModerationNoticeEvent WarningNotice(Sanction warning) => new ModerationNoticeEvent { Action = ModerationAction.Warn, Reason = warning.Reason, SanctionId = warning.ID };

		// Whole minutes from one minute up to ten years
		internal static Failure? CheckDuration(long? durationS, bool required)
		{
			if (durationS == null)
			{
				return required ? Result.Invalid("duration_s") : null;
			}
			if (durationS.Value < MinimumDurationS || durationS.Value > MaximumDurationS || durationS.Value % 60 != 0)
			{
				return Result.Invalid("duration_s");
			}
			return null;
		}

		public static Failure ReasonTooLong() => Result.Fail(ErrorCodes.ModerationReasonTooLong, new { Max = ModerationManager.MaximumReasonLength });

		internal static SanctionType TypeOf(string restriction) => restriction switch
		{
			SanctionTypes.Kick => SanctionType.Kick,
			SanctionTypes.Warn => SanctionType.Warn,
			SanctionTypes.Mute => SanctionType.Mute,
			SanctionTypes.RoomMute => SanctionType.RoomMute,
			_ => SanctionType.Ban
		};

		public static string TypeName(SanctionType type) => type switch
		{
			SanctionType.Kick => SanctionTypes.Kick,
			SanctionType.Warn => SanctionTypes.Warn,
			SanctionType.Mute => SanctionTypes.Mute,
			SanctionType.RoomMute => SanctionTypes.RoomMute,
			_ => SanctionTypes.Ban
		};
	}
}
