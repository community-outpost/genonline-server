/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
*/

using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Text.Json;

using GenOnlineService.Realtime;
using GenOnlineService.Contracts;

namespace GenOnlineService
{
	public enum EModerationAction
	{
		Ban,
		Kick
	}

	public static class ModerationManager
	{
		private static readonly ILogger s_log = AppLog.For(typeof(ModerationManager));
		public const int MaximumReasonLength = 512;

		public static async Task<bool> DisconnectUser(RealtimeControl control, Int64 userID, EModerationAction action, string? reason, DateTime? expiresAt = null, EUserSessionType? onlySessionType = null, bool confirmRemote = false)
		{
			AppMetrics.RecordSecurityAction(action.ToMetricLabel(), "applied");
			s_log.LogInformation("Applying moderation action {Action} to user {UserId}", action, userID);
			(ModerationAction noticeAction, string closeCode, bool allowReconnect) = action switch
			{
				EModerationAction.Ban => (ModerationAction.Ban, CloseCodes.ModerationBanned, false),
				EModerationAction.Kick => (ModerationAction.Kick, CloseCodes.ModerationKicked, true),
				_ => throw new ArgumentOutOfRangeException(nameof(action))
			};
			ModerationNoticeEvent notice = new ModerationNoticeEvent { Action = noticeAction, Reason = String.IsNullOrEmpty(reason) ? null : reason, ExpiresAt = expiresAt };

			return await control.RequestClose(CloseRequest.ForUser(userID, closeCode, allowReconnect, notice, onlySessionType), confirmRemote);
		}
	}
}
