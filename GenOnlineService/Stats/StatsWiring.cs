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

using GenOnlineService.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService
{
	public static class StatsWiring
	{
		// The matches write what the player pages read, so both add these
		public static IServiceCollection AddStats(this IServiceCollection services)
		{
			services.AddMemoryCache();
			services.TryAddSingleton<PublicPlayerRepository>();
			services.TryAddSingleton<LeaderboardRepository>();
			services.TryAddSingleton<RatingRepository>();
			services.TryAddSingleton<PlayerStatsRepository>();
			services.TryAddSingleton<PlayerRatingService>();
			services.TryAddSingleton<PlayerReadService>();
			services.TryAddSingleton<LeaderboardService>();
			services.TryAddSingleton<FactionStatsRepository>();
			services.TryAddSingleton<StatsHistoryRepository>();
			services.TryAddSingleton<ActivityRecorder>();
			services.TryAddSingleton<GlobalStatsService>();
			return services;
		}
	}
}
