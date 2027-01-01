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
	public static class RoleWiring
	{
		// The integrations and the accounts both add these, and a host may have only one of the two
		public static IServiceCollection AddRoles(this IServiceCollection services)
		{
			UserWiring.AddUsers(services);
			services.TryAddSingleton<GroupRepository>();
			services.TryAddSingleton<RoleRepository>();
			services.TryAddSingleton<Realtime.StaffGroupLinks>();
			services.TryAddSingleton<IRoleNotices, Realtime.RealtimeRoleNotices>();
			services.TryAddSingleton(StaffRoles.Shared);
			services.TryAddSingleton<StaffRoleReload>();
			services.TryAddSingleton<Rest.RoleService>();
			return services;
		}
	}
}
