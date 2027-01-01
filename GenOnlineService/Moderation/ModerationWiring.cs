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
	public static class ModerationWiring
	{
		// The repositories of other modules may already be there, or come later in a host that has them
		public static IServiceCollection AddModeration(this IServiceCollection services)
		{
			services.TryAddSingleton<UserRepository>();
			services.TryAddSingleton<DiscordLinkRepository>();
			services.TryAddSingleton<Rooms.RoomRepository>();
			services.TryAddSingleton<Names.DisplayNameRepository>();
			services.TryAddSingleton<ChatLogRepository>();
			services.TryAddSingleton<ISanctionNotices, Realtime.RealtimeSanctionNotices>();
			services.TryAddSingleton<ICaseNotices, Realtime.RealtimeCaseNotices>();
			services.AddMatches();
			return services
				.AddSingleton<SanctionRepository>()
				.AddSingleton<SanctionEvidenceRepository>()
				.AddSingleton<AntiCheatRepository>()
				.AddSingleton<CaseMediaRepository>()
				.AddSingleton<CaseRepository>()
				.AddSingleton<ReporterRepository>()
				.AddSingleton<AppealRepository>()
				.AddSingleton<OffenceRepository>()
				.AddSingleton<PlayerNoteRepository>()
				.AddSingleton<PlayerWatchRepository>()
				.AddSingleton<StaffNoticeRepository>()
				.AddSingleton<StaffAlertRepository>()
				.AddSingleton<ModeratorStatsRepository>()
				.AddSingleton<StaffPlayerRepository>()
				.AddSingleton<InspectionRepository>()
				.AddSingleton<IdentifierRepository>()
				.AddSingleton<OffenceService>()
				.AddSingleton<SanctionService>()
				.AddSingleton<SanctionEvidenceService>()
				.AddSingleton<Rest.AppealService>()
				.AddSingleton<Rest.CaseService>()
				.AddSingleton<Rest.CaseMediaService>()
				.AddSingleton<Rest.ReporterService>()
				.AddSingleton<Rest.PlayerNoteService>()
				.AddSingleton<Rest.WatchlistService>()
				.AddSingleton<Rest.StaffNoticeService>()
				.AddSingleton<Rest.ModeratorStatsService>()
				.AddSingleton<Rest.StaffOverviewService>()
				.AddSingleton<Rest.StaffPlayerService>()
				.AddSingleton<Rest.StaffLookupService>()
				.AddSingleton<Rest.StaffInvestigationService>()
				.AddSingleton<StaffAlertService>()
				.AddSingleton<EvasionCheck>();
		}
	}
}
