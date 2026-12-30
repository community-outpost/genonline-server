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
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	[ApiController]
	[Authorize(AuthenticationSchemes = SessionTokenHandler.SchemeName)]
	public sealed class MeProfileController : ControllerBase
	{
		private readonly StaffRoleMap m_staffRoles;
		private static readonly (EUserSessionType SessionType, SessionKind Kind)[] s_sessionKinds =
		{
			(EUserSessionType.GameClient, SessionKind.Game),
			(EUserSessionType.GameLauncher, SessionKind.Launcher),
			(EUserSessionType.ChatClient, SessionKind.Chat)
		};

		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly PermissionTickets m_tickets;
		private readonly GameSessions m_gameSessions;
		private readonly Names.DisplayNameRepository m_names;
		private readonly SanctionRepository m_sanctions;

		public MeProfileController(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, PermissionTickets tickets, GameSessions gameSessions, Names.DisplayNameRepository names, SanctionRepository sanctions)
		{
			m_staffRoles = staffRoles;
			m_sanctions = sanctions;
			m_names = names;
			m_dbFactory = dbFactory;
			m_tickets = tickets;
			m_gameSessions = gameSessions;
		}

		private Int64 Me => RealtimeClaims.UserID(User);

		// Roles and permissions come from the roles the service holds, never from the token
		[EndpointSummary("Reads the account of the caller.")]
		[ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me")]
		public async Task<IActionResult> GetMe()
		{
			(string Name, int Tag)? name;
			Sanction? mute;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				name = await m_names.Get(db, Me);
				mute = await m_sanctions.GetActiveMute(db, Me);
			}

			return RestResults.Ok(new MeResponse
			{
				UserId = Me,
				DisplayName = name?.Name ?? String.Empty,
				Tag = PlayerTags.Of(name?.Tag ?? 0),
				Roles = m_staffRoles.RolesOf(Me).Order(StringComparer.Ordinal).ToList(),
				Permissions = m_staffRoles.PermissionsOf(Me).Order(StringComparer.Ordinal).ToList(),
				MutedUntil = mute == null ? null : AccessControl.MutedUntilOf(mute)
			});
		}

		// The ready event's permissions and features, signed so the game client can use them while it is not signed in.
		// A caller the realtime hub would refuse is refused the same way (a ban already stops at the session token).
		[EndpointSummary("Issues a signed ticket of the caller's permissions and client features.")]
		[ProducesResponseType<PermissionTicketResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me/permission-ticket")]
		public async Task<IActionResult> GetPermissionTicket()
		{
			RealtimeAdmission.Refusal? refusal = await RealtimeAdmission.CheckAsync(GenOnlineService.Failover.RealtimeFailover.Serving, User, null, async () =>
			{
				await using AppDbContext db = await m_dbFactory.CreateDbContextAsync(HttpContext.RequestAborted);
				return await m_gameSessions.LoadAsync(db, Me, RealtimeClaims.SessionType(User), HttpContext.RequestAborted);
			});
			if (refusal != null)
			{
				return RestResults.Fail(refusal.Code);
			}

			PermissionTicket? ticket = m_tickets.Issue(Me, DateTimeOffset.UtcNow, RealtimeHub.ReadyPermissions(m_staffRoles, Me), RealtimeHub.ReadyFeatures(m_staffRoles, Me));
			if (ticket == null)
			{
				return RestResults.Fail(RestCodes.PermissionTicketUnavailable);
			}
			return RestResults.Ok(new PermissionTicketResponse { Ticket = ticket.Ticket, ExpiresAt = ticket.ExpiresAt });
		}

		[EndpointSummary("Lists the game sessions of the caller.")]
		[ProducesResponseType<MeSessionsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/me/sessions")]
		public IActionResult GetSessions()
		{
			List<MeSession> sessions = new List<MeSession>();
			foreach ((EUserSessionType sessionType, SessionKind kind) in s_sessionKinds)
			{
				GameSessionRegistration? registration = m_gameSessions.Get(Me, sessionType);
				if (registration != null)
				{
					sessions.Add(new MeSession { Type = kind, ClientId = registration.ClientID, RegisteredAt = registration.RegisteredAt });
				}
			}
			return RestResults.Ok(new MeSessionsResponse { Sessions = sessions });
		}
	}

	public sealed class MeController : ApiControllerBase
	{
		private readonly IEnumerable<ILinkedAccountProvider> m_providers;

		public MeController(IEnumerable<ILinkedAccountProvider> providers, IAuthorizationService authorization) : base(authorization)
		{
			m_providers = providers;
		}

		// provider names are opaque and case-sensitive
		private ILinkedAccountProvider? Find(string provider) => m_providers.FirstOrDefault(p => p.Name == provider);

		[EndpointSummary("Issues a short-lived token to sign in to a linked account provider.")]
		[ProducesResponseType<SignInTokenResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/me/linked_accounts/{provider}/sign_in_token")]
		public IActionResult IssueSignInToken(string provider)
		{
			ILinkedAccountProvider? linked = Find(provider);
			if (linked == null)
			{
				return RestResults.NotFound("provider");
			}

			if (!IsGameSession())
			{
				return RestResults.Fail(RestCodes.SessionGameRequired);
			}

			Result<SignInToken> issued = linked.IssueSignInToken(Me, TokenHelper.GetDisplayName(this));
			if (!issued.Ok)
			{
				return RestResults.Fail(new Failure(issued.Code!, issued.Params!));
			}
			return RestResults.Ok(new SignInTokenResponse { Token = issued.Data!.Token, ExpiresIn = issued.Data.ExpiresIn });
		}

		[EndpointSummary("Links an account of another provider to the caller.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(LinkAccountRequest))]
		[HttpPut("~/api/v1/me/linked_accounts/{provider}")]
		public async Task<IActionResult> LinkAccount(string provider)
		{
			ILinkedAccountProvider? linked = Find(provider);
			if (linked == null)
			{
				return RestResults.NotFound("provider");
			}

			(LinkAccountRequest? body, Failure? malformed) = await ReadBodyAsync<LinkAccountRequest>();
			if ((malformed ?? LinkedAccounts.ValidateRequest(body)) is Failure invalid)
			{
				return RestResults.Fail(invalid);
			}

			if (!IsGameSession())
			{
				return RestResults.Fail(RestCodes.SessionGameRequired);
			}

			Failure? failure = await linked.LinkAsync(Me, RealtimeClaims.SessionType(User), body!.Proof!);
			return failure is Failure failed ? RestResults.Fail(failed) : NoContent();
		}

		private bool IsGameSession() => Me != -1 && SessionHelpers.SessionTypeHasAccessTo(RealtimeClaims.SessionType(User), ESessionAccessType.Gameplay);
	}
}
