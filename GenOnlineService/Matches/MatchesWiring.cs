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

using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService
{
	public static class MatchesWiring
	{
		// The chat, the accounts and the moderation read matches too, so each adds these and a host may have any of them
		public static IServiceCollection AddMatches(this IServiceCollection services)
		{
			services.AddStats();
			services.TryAddSingleton<MatchRepository>();
			services.TryAddSingleton<ConnectionReportRepository>();
			services.TryAddSingleton<MatchFileRepository>();
			services.TryAddSingleton<MatchPublicationRepository>();
			services.TryAddSingleton<MatchEventRepository>();
			services.TryAddSingleton<MatchResultService>();
			services.TryAddSingleton<Identity.UserRepository>();
			services.TryAddSingleton<Names.DisplayNameRepository>();
			services.TryAddSingleton<AntiCheatRepository>();
			services.TryAddSingleton<InspectionRepository>();
			services.TryAddSingleton<StaffMatchRepository>();
			services.TryAddSingleton<Service.MatchFileService>();
			services.TryAddSingleton<MatchReportService>();
			services.TryAddSingleton<MatchReadService>();
			return services;
		}
	}
}
