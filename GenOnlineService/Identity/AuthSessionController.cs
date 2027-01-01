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

using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;
using System.Text.Json.Serialization;

namespace GenOnlineService.Identity
{
	public sealed class AuthSessionRequest
	{
		[JsonPropertyName("machine_guid")] public string? MachineGuid { get; set; }
		[JsonPropertyName("mac_addr")] public string? MacAddress { get; set; }
		[JsonPropertyName("vol_serial")] public string? VolumeSerial { get; set; }

		[JsonPropertyName("exe_crc")] public uint? ExeCrc { get; set; }
		[JsonPropertyName("ini_crc")] public uint? IniCrc { get; set; }
		[JsonPropertyName("anticheat_id")] public int? AnticheatID { get; set; }

		[JsonPropertyName("data_archives")] public List<string>? DataArchives { get; set; }
		[JsonPropertyName("content_hashes")] public Dictionary<string, uint>? ContentHashes { get; set; }
	}

	[ApiController]
	public sealed class AuthSessionController : ControllerBase
	{
		private const int MaximumDeviceValueLength = 256;

		private readonly GameSessionService m_gameSessions;
		private readonly IOpenIddictAuthorizationManager m_authorizations;
		private readonly IOpenIddictTokenManager m_tokens;
		private readonly GameSessions m_registrations;
		private readonly SignInRevocation m_signIns;
		private readonly ClientRegistry m_clients;

		public AuthSessionController(GameSessionService gameSessions, IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, GameSessions registrations, SignInRevocation signIns, ClientRegistry clients)
		{
			m_clients = clients;
			m_registrations = registrations;
			m_signIns = signIns;
			m_gameSessions = gameSessions;
			m_authorizations = authorizations;
			m_tokens = tokens;
		}

		private static object Problem(string error, object? parameters = null) => new { error, @params = parameters ?? new { } };

		[EndpointSummary("Registers the game session of the access token.")]
		[ProducesResponseType<GenOnlineService.OpenApi.AuthSessionResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/auth/session")]
		[Authorize(Roles = "GameClient,ChatClient,GameLauncher")]
		public async Task<IActionResult> Register([FromBody] AuthSessionRequest? body)
		{
			Int64 userID = TokenHelper.GetUserID(this);
			EUserSessionType sessionType = TokenHelper.GetSessionType(this);
			RegisteredClient? client = m_clients.FindEnabled(User.FindFirst(SessionTokenHandler.ClientIDClaim)?.Value);
			string authorizationID = User.FindFirst(SessionTokenHandler.AuthorizationIDClaim)?.Value ?? String.Empty;

			if (userID <= 0 || sessionType == EUserSessionType.None || client == null || client.SessionType != sessionType || authorizationID.Length == 0)
			{
				return StatusCode(StatusCodes.Status403Forbidden, Problem("session.forbidden"));
			}

			// a signed-out or revoked sign-in cannot register again while its access token is still unexpired
			object? authorization = await m_authorizations.FindByIdAsync(authorizationID);
			if (authorization == null || !await m_authorizations.HasStatusAsync(authorization, OpenIddictConstants.Statuses.Valid)
				|| await m_authorizations.GetSubjectAsync(authorization) != userID.ToString(CultureInfo.InvariantCulture))
			{
				return StatusCode(StatusCodes.Status401Unauthorized, UniformAuthResponses.UnauthorizedBody);
			}

			body ??= new AuthSessionRequest();
			string? tooLong = new[] { ("machine_guid", body.MachineGuid), ("mac_addr", body.MacAddress), ("vol_serial", body.VolumeSerial) }
				.FirstOrDefault(v => v.Item2 != null && v.Item2.Length > MaximumDeviceValueLength).Item1;
			if (tooLong != null)
			{
				return BadRequest(Problem("invalid_argument", new { field = tooLong }));
			}

			string? missing = sessionType != EUserSessionType.GameClient ? null
				: body.ExeCrc == null ? "exe_crc" : body.IniCrc == null ? "ini_crc" : body.AnticheatID == null ? "anticheat_id" : null;
			if (missing != null)
			{
				return BadRequest(Problem("invalid_argument", new { field = missing }));
			}

			// a client that lists its builds only plays with one of them; an unlisted build is left to anti-cheat
			if (sessionType == EUserSessionType.GameClient && !client.AcceptsBuild(body.ExeCrc!.Value, body.IniCrc!.Value))
			{
				AppMetrics.RecordAuthentication("session", client.ClientID, "build_not_accepted");
				return StatusCode(StatusCodes.Status403Forbidden, Problem("session.build_not_accepted"));
			}

			string ipAddress = IPHelpers.NormalizeIP(HttpContext.Connection.RemoteIpAddress?.ToString());
			(PlayBan? evasionBan, string name, int tag) = await m_gameSessions.RegisterAsync(userID, sessionType, client, authorizationID, body, ipAddress);
			if (evasionBan != null)
			{
				return EvasionCheck.Refusal(evasionBan);
			}

			return Ok(new
			{
				user_id = userID,
				display_name = name,
				name_tag = Database.DisplayNames.FormatTag(tag),
				session_type = sessionType.ToString(),
				ws_url = $"{(Request.IsHttps ? "wss" : "ws")}://{Request.Host}{Request.PathBase}{GenOnlineService.Realtime.RealtimeHub.Path}"
			});
		}

		[EndpointSummary("Lists the data tables a game client hashes for its session registration.")]
		[ProducesResponseType<GenOnlineService.OpenApi.AuthContentTablesResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/auth/session/content")]
		[Authorize(Roles = "GameClient")]
		public IActionResult ContentTables()
		{
			RegisteredClient? client = m_clients.FindEnabled(User.FindFirst(SessionTokenHandler.ClientIDClaim)?.Value);
			return Ok(new { tables = client == null ? Array.Empty<string>() : AntiCheatDataRules.Tables(client.Game) });
		}

		[EndpointSummary("Ends the game session of this sign-in and revokes its refresh tokens.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[HttpDelete("~/api/v1/auth/session")]
		[Authorize(Roles = "GameClient,ChatClient,GameLauncher")]
		public async Task<IActionResult> Unregister()
		{
			Int64 userID = TokenHelper.GetUserID(this);
			EUserSessionType sessionType = TokenHelper.GetSessionType(this);
			string? authorizationID = User.FindFirst(SessionTokenHandler.AuthorizationIDClaim)?.Value;

			// only this sign-in ends, another install of the same session type keeps its session
			if (String.IsNullOrEmpty(authorizationID))
			{
				await m_gameSessions.EndAsync(userID, sessionType);
				return NoContent();
			}

			// the registration goes first and the revocation before the close, so a connection still opening is refused when it checks again
			await m_registrations.RemoveSignInAsync(authorizationID);
			try
			{
				object? authorization = await m_authorizations.FindByIdAsync(authorizationID);
				if (authorization != null && await m_authorizations.GetSubjectAsync(authorization) == userID.ToString(CultureInfo.InvariantCulture))
				{
					await m_authorizations.TryRevokeAsync(authorization);
					await m_tokens.RevokeByAuthorizationIdAsync(authorizationID);
				}
			}
			finally
			{
				await m_signIns.EndAsync(authorizationID);
			}

			return NoContent();
		}

		// privileged, so only through a CLI-minted token
		[EndpointSummary("Signs a user out everywhere.")]
		[ProducesResponseType<GenOnlineService.OpenApi.RevokeSessionsResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/users/{id:long}/revoke_sessions")]
		[RequirePermission(Permissions.UsersRevoke)]
		public async Task<IActionResult> RevokeSessions(Int64 id)
		{
			if (await m_gameSessions.RevokeAllAsync(id, ApiTokenPrincipals.TokenID(User), User.Identity?.Name ?? "token") is not int revoked)
			{
				return NotFound(Problem("not_found", new { what = "user" }));
			}

			return Ok(new { revoked_authorizations = revoked });
		}
	}
}
