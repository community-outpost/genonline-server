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

using GenOnlineService.Flags;
using GenOnlineService.Playlists;
using GenOnlineService.Rules;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GenOnlineService.Catalog
{
	public static class CatalogStartup
	{
		public static string DataDirectory { get; set; } = "data";
	}

	public static class CatalogWiring
	{
		// The flags and playlists in memory with the signals that keep every copy current; other modules read them, so they ask for this too
		public static IServiceCollection AddCatalogs(this IServiceCollection services)
		{
			services.TryAddSingleton<CatalogSignals>();
			services.TryAddSingleton<AuditRepository>();
			services.TryAddSingleton<FlagRepository>();
			services.TryAddSingleton<FlagCatalog>();
			services.TryAddSingleton<FlagService>();
			services.TryAddSingleton<PlaylistRepository>();
			services.TryAddSingleton<PlaylistCatalog>();
			services.TryAddSingleton<PlaylistService>();
			services.TryAddSingleton<RuleStore>();
			return services;
		}
	}
}
