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
using System.Text.Json;

namespace GenOnlineService
{
	public sealed class LobbyGameplayFixes(FlagCatalog flags, StaffRoleMap staffRoles, ServiceEnvironment environment)
	{
		// null when the live flags have no such group, clients then use their built in defaults
		public JsonElement? For(UserSession creator)
		{
			var context = FlagContext.Create(creator.m_UserID, staffRoles.RolesOf(creator.m_UserID), creator.m_client_id, null, creator.m_strCountry, environment.Name);
			return flags.Current.ServiceConfigFor(context)["gameplay_fixes"] is { } fixes ? Flagd.Element(fixes) : null;
		}
	}
}
