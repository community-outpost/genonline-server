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
using GenOnlineService.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GenOnlineService.Contracts;

namespace GenOnlineService.Rest
{
	// An omitted field keeps its value, null stores an empty message
	[ApiFixture("put-application-settings.request")]
	public sealed record ApplicationSettingsRequest
	{
		public Optional<string?> Motd { get; init; }
	}

	[ApiFixture("get-application-settings.response")]
	public sealed record ApplicationSettingsResponse
	{
		public string? Motd { get; init; }

		// A message staged for the next publish, players do not see it yet
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool HasMotdDraft { get; init; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string? MotdDraft { get; init; }
	}

	// null stores a draft with no message
	public sealed record MotdDraftRequest
	{
		public string? Motd { get; init; }
	}

	// The staged text the staff confirmed, so a draft saved meanwhile is never published unseen
	public sealed record MotdPublishRequest
	{
		[JsonPropertyName("motd_draft")]
		public string? MotdDraft { get; init; }
	}

	public static class ApplicationSettingsRules
	{
		public const int MaximumMotdLength = 2000;

		public static (IReadOnlyDictionary<string, string?>? Changes, Failure? Failure) Parse(JsonNode? body)
		{
			if (body is not JsonObject fields)
			{
				return (null, Result.Invalid("body"));
			}

			var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
			foreach ((string key, JsonNode? value) in fields)
			{
				if (!SettingKeys.Editable.Contains(key))
				{
					return (null, Result.Invalid(key));
				}

				if (value == null)
				{
					changes[key] = String.Empty;
					continue;
				}

				if (value is not JsonValue text || !text.TryGetValue(out string? motd) || motd.Length > MaximumMotdLength)
				{
					return (null, Result.Invalid(key));
				}
				changes[key] = motd;
			}

			return (changes, null);
		}
	}

	// Every other application_settings row stays internal
	[ApiController]
	[RequirePermission(Permissions.SettingsManage)]
	public sealed class ApplicationSettingsController : ControllerBase
	{
		private readonly Settings.ApplicationSettingService m_settings;

		public ApplicationSettingsController(Settings.ApplicationSettingService settings)
		{
			m_settings = settings;
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the settings staff tune at runtime, such as the message of the day.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/application/settings")]
		public async Task<IActionResult> Get()
		{
			return RestResults.Ok(await m_settings.GetAsync());
		}

		[AllowSignInCookie]
		[EndpointSummary("Changes runtime settings; null stores an empty message, which shows no message of the day.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[ApiRequestBody(typeof(ApplicationSettingsRequest))]
		[HttpPut("~/api/v1/application/settings")]
		public async Task<IActionResult> Put([FromBody] JsonNode? body)
		{
			(IReadOnlyDictionary<string, string?>? changes, Failure? failure) = ApplicationSettingsRules.Parse(body);
			if (failure != null)
			{
				return RestResults.Fail(failure.Value);
			}

			return RestResults.Ok(await m_settings.ChangeAsync(CallerActors.Of(User), changes!));
		}

		[AllowSignInCookie]
		[EndpointSummary("Stages a message of the day that players see only after it is published; null stages an empty message.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpPut("~/api/v1/application/settings/motd_draft")]
		public async Task<IActionResult> PutMotdDraft([FromBody] MotdDraftRequest? request)
		{
			if (request == null || request.Motd is { Length: > ApplicationSettingsRules.MaximumMotdLength })
			{
				return RestResults.Invalid("motd");
			}

			return RestResults.Ok(await m_settings.StageMotdAsync(CallerActors.Of(User), request.Motd));
		}

		[AllowSignInCookie]
		[EndpointSummary("Discards the staged message of the day.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpDelete("~/api/v1/application/settings/motd_draft")]
		public async Task<IActionResult> DeleteMotdDraft()
		{
			return RestResults.Ok(await m_settings.DiscardMotdDraftAsync(CallerActors.Of(User)));
		}

		[AllowSignInCookie]
		[EndpointSummary("Publishes the staged message of the day to every player online.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/application/settings/motd_draft/publish")]
		public async Task<IActionResult> PublishMotdDraft([FromBody] MotdPublishRequest? request)
		{
			Result<ApplicationSettingsResponse> published = await m_settings.PublishMotdDraftAsync(CallerActors.Of(User), request?.MotdDraft);
			return published.Ok ? RestResults.Ok(published.Data!) : RestResults.Fail(new Failure(published.Code!, published.Params!));
		}
	}
}
