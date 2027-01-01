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
	public static class ClanWiring
	{
		// The text rules and the repositories of other modules may already be there, or come later in a host that has them
		public static IServiceCollection AddClans(this IServiceCollection services)
		{
			services.TryAddSingleton<GroupRepository>();
			services.TryAddSingleton<UserRepository>();
			services.TryAddSingleton<Names.DisplayNameRepository>();
			services.TryAddSingleton<SocialRepository>();
			services.TryAddSingleton<TextRules.TextRuleRepository>();
			services.TryAddSingleton<TextRules.TextRuleService>();
			services.AddBroadcasts();
			services.TryAddSingleton<Names.INameNotices, Realtime.RealtimeNameNotices>();
			services.TryAddSingleton<Realtime.StaffGroupLinks>();
			services.TryAddSingleton<IGroupNotices, Realtime.RealtimeGroupNotices>();
			return services
				.AddSingleton<GroupLocks>()
				.AddSingleton<MemberDirectories>()
				.AddSingleton<GroupChanges>()
				.AddSingleton<ClanService>()
				.AddSingleton<Rest.StaffClanReads>()
				.AddSingleton<StaffGroupService>()
				.AddSingleton<GroupService>();
		}
	}
}
