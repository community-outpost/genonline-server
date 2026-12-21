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
using System.Security.Claims;

namespace GenOnlineService
{
	public static class RealtimeClaims
	{
		public static Int64 UserID(ClaimsPrincipal user)
		{
			return Int64.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out Int64 id) ? id : -1;
		}

		public static EUserSessionType SessionType(ClaimsPrincipal user)
		{
			return int.TryParse(user.FindFirst("session_type")?.Value, out int value) && Enum.IsDefined(typeof(EUserSessionType), value)
				? (EUserSessionType)value
				: EUserSessionType.None;
		}

		// Empty unless the token's client is registered and enabled
		public static string ClientID(ClaimsPrincipal user)
		{
			return Identity.ClientRegistry.FindEnabled(user.FindFirst(SessionTokenHandler.ClientIDClaim)?.Value)?.ClientID ?? String.Empty;
		}

		public static string? AuthorizationID(ClaimsPrincipal user) => user.FindFirst(SessionTokenHandler.AuthorizationIDClaim)?.Value;
	}
}
