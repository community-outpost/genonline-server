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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GenOnlineService.Rest
{
	public sealed class ConfigController : ApiControllerBase
	{
		private readonly Settings.ApplicationSettingService m_settings;
		private readonly PlayerPresence m_presence;
		private readonly GenOnlineService.Flags.FlagCatalog m_flags;
		private readonly StaffRoleMap m_staffRoles;
		private readonly Identity.ClientRegistry m_clients;

		public ConfigController(StaffRoleMap staffRoles, Settings.ApplicationSettingService settings, IAuthorizationService authorization, PlayerPresence presence, GenOnlineService.Flags.FlagCatalog flags, Identity.ClientRegistry clients) : base(authorization)
		{
			m_staffRoles = staffRoles;
			m_clients = clients;
			m_flags = flags;
			m_presence = presence;
			m_settings = settings;
		}

		// service_config is the client.* flags of the live revision, evaluated for the caller and grouped by key
		[EndpointSummary("Reads the service configuration a game client needs.")]
		[ProducesResponseType<ConfigResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/config")]
		public async Task<IActionResult> Get()
		{
			GenOnlineService.Flags.FlagSnapshot flags = m_flags.Current;
			if (flags.Revision == 0)
			{
				return RestResults.Fail(RestCodes.ServiceUnavailable, new { What = "config" });
			}

			JsonObject grouped = flags.ServiceConfigFor(GenOnlineService.Flags.OfrepController.ContextOf(HttpContext, m_staffRoles, m_clients));
			return RestResults.Ok(new ConfigResponse
			{
				ServiceConfig = GenOnlineService.Flags.Flagd.Element(grouped),
				Motd = await m_settings.MotdAsync(m_presence.SessionCount)
			});
		}
	}
}
