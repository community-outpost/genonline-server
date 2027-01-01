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
	public static class MatchActions
	{
		// How long the answer to a result is kept for a repeat of it
		internal static readonly TimeSpan AnswerLifetime = TimeSpan.FromHours(1);

		// A client asks again shortly before its URLs expire, so a kept answer must outlast this margin to be reused
		private static readonly TimeSpan s_reuseMargin = TimeSpan.FromMinutes(2);

		internal static bool KeptAnswerUsable(MatchResultResponse answer, DateTime at, DateTime now)
		{
			return now - at < AnswerLifetime && (answer.ExpiresAt == null || answer.ExpiresAt > now + s_reuseMargin);
		}

		// A result is accepted until this long after the match finished, or after it started while it has no end
		public static readonly TimeSpan ResultWindow = TimeSpan.FromHours(24);

		public const string StatsUploadFlag = "client.telemetry.stats_upload";
		public const string ReplayUploadFlag = "client.telemetry.replay_upload";

		internal static bool WantsStatsURL(bool statsUploadEnabled, MatchResultRequest request) => statsUploadEnabled && request.StatsFile != false;

		internal static async Task<MatchResultResponse> BuildAnswerAsync(Func<EMetadataFileType, EScreenshotType, Task<GenOnlineService.Service.UploadTarget?>> presign, bool statsUploadEnabled, bool replayUploadEnabled, DateTime? expiresAt = null, bool wantsLoadScreen = false)
		{
			GenOnlineService.Service.UploadTarget? screenshot = await presign(EMetadataFileType.FILE_TYPE_SCREENSHOT, EScreenshotType.SCREENSHOT_TYPE_SCORESCREEN);
			GenOnlineService.Service.UploadTarget? loadScreen = wantsLoadScreen ? await presign(EMetadataFileType.FILE_TYPE_SCREENSHOT, EScreenshotType.SCREENSHOT_TYPE_LOADSCREEN) : null;
			GenOnlineService.Service.UploadTarget? replay = replayUploadEnabled ? await presign(EMetadataFileType.FILE_TYPE_REPLAY, EScreenshotType.NONE) : null;
			GenOnlineService.Service.UploadTarget? stats = statsUploadEnabled ? await presign(EMetadataFileType.FILE_TYPE_STATS, EScreenshotType.NONE) : null;

			return new MatchResultResponse
			{
				ScreenshotUrl = screenshot?.Url ?? String.Empty,
				ScreenshotFields = screenshot?.Fields,
				ReplayUrl = replay?.Url ?? String.Empty,
				ReplayFields = replay?.Fields,
				StatsUrl = stats?.Url,
				StatsFields = stats?.Fields,
				LoadscreenUrl = loadScreen?.Url,
				LoadscreenFields = loadScreen?.Fields,
				ExpiresAt = expiresAt
			};
		}

		public static PlaylistsResponse Playlists(GenOnlineService.Playlists.PlaylistSnapshot offered)
		{
			GenOnlineService.Contracts.Playlist[] playlists = offered.Playlists.Values.OrderBy(playlist => playlist.PlaylistID).Select(playlist => new GenOnlineService.Contracts.Playlist
			{
				Id = playlist.PlaylistID,
				Name = playlist.Name,
				MinPlayers = playlist.MinPlayers,
				DesiredPlayers = playlist.DesiredPlayers,
				MinSelectedMaps = MatchmakingQueue.MinSelectedMapsOf(playlist),
				AllowTeams = playlist.AllowTeams,
				TeamSize = playlist.TeamSize < 0 ? null : playlist.TeamSize,
				AllowArmySelection = playlist.AllowArmySelection,
				RequireEasyAnticheat = playlist.RequireEasyAnticheat,
				GracePeriodS = (playlist.GracePeriodAtMinPlayersMSec + 999) / 1000,
				Maps = playlist.Maps.Select((map, index) => new GenOnlineService.Contracts.PlaylistMap
				{
					Index = index,
					Name = map.Name,
					Path = map.Path,
					Custom = map.Custom,
					MaxPlayers = map.MaxPlayers
				}).ToArray()
			}).ToArray();

			return new PlaylistsResponse { Playlists = playlists };
		}
	}
}
