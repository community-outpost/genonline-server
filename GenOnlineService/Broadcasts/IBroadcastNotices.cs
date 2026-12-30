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

using GenOnlineService.Catalog;
using GenOnlineService.Rest;
using GenOnlineService.Rooms;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService
{
	// What every connected player hears at once. An announcement goes to every copy, the others only to the connections of this copy,
	// because each copy notices the change on its own reload
	public interface IBroadcastNotices
	{
		// The number of players connected to this copy when it was sent
		int Announce(string message);

		void MotdChanged(string? template);
		void ChatFilterChanged(string revision);

		// Also moves a player out of a room that is no longer listed
		Task RoomsChangedAsync(RoomCatalogData catalog);
	}

	public static class BroadcastWiring
	{
		public static IServiceCollection AddBroadcasts(this IServiceCollection services)
		{
			Realtime.PresenceWiring.AddPresence(services);
			services.TryAddSingleton<AuditRepository>();
			services.TryAddSingleton<IBroadcastNotices, Realtime.RealtimeBroadcastNotices>();
			services.TryAddSingleton<Settings.ApplicationSettingRepository>();
			services.TryAddSingleton<MotdUpdates>();
			services.TryAddSingleton<AnnouncementService>();
			return services;
		}
	}
}
