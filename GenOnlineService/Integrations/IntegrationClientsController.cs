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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GenOnlineService.Rest
{
	// The OAuth clients, the audit trail and the delete of an integration, where every route also takes the staff pages sign-in cookie
	[RequirePermission(Permissions.TokensManage)]
	public sealed class IntegrationClientsController : ApiTokenAdminControllerBase
	{
		private readonly IntegrationAdminService m_admin;

		public IntegrationClientsController(StaffRoleMap staffRoles, TokenService tokens, IConfiguration configuration, IntegrationAdminService admin, ClientRegistry clients) : base(staffRoles, tokens, configuration, clients)
		{
			m_admin = admin;
		}

		private Task<bool> Exists(long accountID) => m_admin.Exists(accountID);

		private Task ReloadClients() => m_admin.ReloadClients();

		[AllowSignInCookie]
		[EndpointSummary("Lists the OAuth clients of a service account.")]
		[ProducesResponseType<IntegrationClientsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/{accountID:long}/clients")]
		public async Task<IActionResult> ListClients(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			return await Exists(accountID)
				? RestResults.Ok(new IntegrationClientsResponse { Clients = await m_admin.ListClients(accountID) })
				: RestResults.NotFound("service_account");
		}

		[AllowSignInCookie]
		[EndpointSummary("Registers an app client for a service account; the answer is the only time a confidential client's secret is shown.")]
		[ProducesResponseType<SavedIntegrationClient>(StatusCodes.Status201Created)]
		[ApiRequestBody(typeof(CreateIntegrationClientRequest))]
		[HttpPost("~/api/v1/service_accounts/{accountID:long}/clients")]
		public async Task<IActionResult> CreateClient(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(CreateIntegrationClientRequest? body, Failure? malformed) = await ReadBodyAsync<CreateIntegrationClientRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			if (!await Exists(accountID))
			{
				return RestResults.NotFound("service_account");
			}

			return await Answer(async () =>
			{
				(IntegrationClientInfo client, string? secret) = await m_admin.CreateClient(Actor, accountID, body ?? new CreateIntegrationClientRequest());
				await ReloadClients();
				return RestResults.Created(new SavedIntegrationClient { Client = client, ClientSecret = secret });
			});
		}

		[AllowSignInCookie]
		[EndpointSummary("Changes or disables a client of a service account, or rotates its secret; the answer shows a rotated secret once.")]
		[ProducesResponseType<SavedIntegrationClient>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(UpdateIntegrationClientRequest))]
		[HttpPatch("~/api/v1/service_accounts/{accountID:long}/clients/{clientID}")]
		public async Task<IActionResult> UpdateClient(long accountID, string clientID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(UpdateIntegrationClientRequest? body, Failure? malformed) = await ReadBodyAsync<UpdateIntegrationClientRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			return await Answer(async () =>
			{
				(IntegrationClientInfo client, string? secret) = await m_admin.UpdateClient(Actor, accountID, clientID, body ?? new UpdateIntegrationClientRequest());
				await ReloadClients();
				return RestResults.Ok(new SavedIntegrationClient { Client = client, ClientSecret = secret });
			});
		}

		[AllowSignInCookie]
		[EndpointSummary("Lists the audit entries about a service account, its clients and its tokens, newest first.")]
		[ProducesResponseType<AuditEventsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/service_accounts/{accountID:long}/audit_events")]
		public async Task<IActionResult> ListAudit(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}
			(OffsetPage page, Failure? badPage) = Paging.ReadOffset(Request);
			if (badPage != null)
			{
				return RestResults.Fail(badPage.Value);
			}

			if (await m_admin.AuditPage(accountID, page.Skip, page.PerPage) is not (var rows, var total, var names))
			{
				return RestResults.NotFound("service_account");
			}

			Paging.WriteOffsetHeaders(HttpContext, page, total);

			return RestResults.Ok(new AuditEventsResponse
			{
				AuditEvents = rows.Select(r => new AuditEvent
				{
					Id = r.ID,
					Action = r.Action,
					ActorKind = r.ActorKind,
					ActorName = r.Actor,
					Actor = r.ActorID != null && r.ActorKind == AuditActorKinds.User ? new AuditActor { Id = r.ActorID.Value, DisplayName = names.GetValueOrDefault(r.ActorID.Value) } : null,
					TargetKind = r.TargetKind,
					TargetId = r.TargetID,
					Reason = r.Reason,
					Source = r.Source,
					Details = DetailsOf(r),
					CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc)
				}).ToList()
			});
		}

		private static JsonElement? DetailsOf(AuditLogEntry row)
		{
			if (row.Details == null)
			{
				return null;
			}

			try
			{
				using JsonDocument document = JsonDocument.Parse(row.Details);
				return document.RootElement.Clone();
			}
			catch (JsonException)
			{
				return null;
			}
		}

		// Needs integrations.delete as well as tokens.manage, which owner and admin hold
		[AllowSignInCookie]
		[RequirePermission(Permissions.IntegrationsDelete)]
		[EndpointSummary("Deletes a service account with its tokens and clients, and signs its clients out.")]
		[ProducesResponseType(StatusCodes.Status204NoContent)]
		[ApiRequestBody(typeof(ReasonRequest))]
		[HttpDelete("~/api/v1/service_accounts/{accountID:long}")]
		public async Task<IActionResult> Delete(long accountID)
		{
			if (RequireWebSession() is IActionResult denied)
			{
				return denied;
			}

			(ReasonRequest? body, Failure? malformed) = await ReadBodyAsync<ReasonRequest>();
			if (malformed != null)
			{
				return RestResults.Fail(malformed.Value);
			}

			return await Answer(async () =>
			{
				await m_admin.Delete(Actor, accountID, body?.Reason);
				await m_admin.ReloadTokensAndClients();
				return NoContent();
			});
		}
	}
}
