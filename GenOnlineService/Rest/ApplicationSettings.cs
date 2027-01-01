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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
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
		private static readonly ILogger s_log = AppLog.For(typeof(ApplicationSettingsController));

		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly GenOnlineService.Catalog.CatalogSignals m_signals;

		public ApplicationSettingsController(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, GenOnlineService.Catalog.CatalogSignals signals)
		{
			m_audit = audit;
			m_signals = signals;
			m_dbFactory = dbFactory;
		}

		[AllowSignInCookie]
		[EndpointSummary("Reads the settings staff tune at runtime, such as the message of the day.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpGet("~/api/v1/application/settings")]
		public async Task<IActionResult> Get()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return RestResults.Ok(await Answer(db));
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			if (changes!.Count > 0)
			{
				Database.ModerationActor actor = CallerActors.Of(User);

				await using (var tx = await db.Database.BeginTransactionAsync())
				{
					foreach ((string key, string? value) in changes)
					{
						await Database.Upstream.SetSetting(db, key, JsonSerializer.Serialize(value), actor.Name);
						await m_audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key, value });
					}
					if (changes.TryGetValue(SettingKeys.Motd, out string? motd))
					{
						await MotdImages.PruneAsync(db, motd, ReadString(SettingKeys.MotdDraft, await Database.Upstream.GetSetting(db, SettingKeys.MotdDraft)));
					}
					await tx.CommitAsync();
				}

				if (changes.ContainsKey(SettingKeys.Motd))
				{
					await m_signals.ChangedAsync(db, GenOnlineService.Catalog.CatalogResources.Motd, DateTime.UtcNow.Ticks);
				}
			}

			return RestResults.Ok(await Answer(db));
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

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Database.ModerationActor actor = CallerActors.Of(User);
			await using var tx = await db.Database.BeginTransactionAsync();
			await Database.Upstream.SetSetting(db, SettingKeys.MotdDraft, JsonSerializer.Serialize(request.Motd ?? String.Empty), actor.Name);
			await m_audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.MotdDraft, value = request.Motd });
			await MotdImages.PruneAsync(db, ReadString(SettingKeys.Motd, await Database.Upstream.GetSetting(db, SettingKeys.Motd)), request.Motd);
			await tx.CommitAsync();
			return RestResults.Ok(await Answer(db));
		}

		[AllowSignInCookie]
		[EndpointSummary("Discards the staged message of the day.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpDelete("~/api/v1/application/settings/motd_draft")]
		public async Task<IActionResult> DeleteMotdDraft()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Database.ModerationActor actor = CallerActors.Of(User);
			await using var tx = await db.Database.BeginTransactionAsync();
			if (await Database.Upstream.DeleteSetting(db, SettingKeys.MotdDraft))
			{
				await m_audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.MotdDraft, discarded = true });
			}
			await MotdImages.PruneAsync(db, ReadString(SettingKeys.Motd, await Database.Upstream.GetSetting(db, SettingKeys.Motd)));
			await tx.CommitAsync();
			return RestResults.Ok(await Answer(db));
		}

		[AllowSignInCookie]
		[EndpointSummary("Publishes the staged message of the day to every player online.")]
		[ProducesResponseType<ApplicationSettingsResponse>(StatusCodes.Status200OK)]
		[HttpPost("~/api/v1/application/settings/motd_draft/publish")]
		public async Task<IActionResult> PublishMotdDraft([FromBody] MotdPublishRequest? request)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			Database.ModerationActor actor = CallerActors.Of(User);
			string? motd;
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				// the row lock makes a draft saved at the same moment wait, so the text checked is the text published
				string? staged = (await db.ApplicationSettings.FromSqlRaw("SELECT * FROM application_settings WHERE key = {0} FOR UPDATE", SettingKeys.MotdDraft).AsNoTracking().ToListAsync()).FirstOrDefault()?.Value;
				if (staged == null)
				{
					return RestResults.Fail(Result.NotFound("motd_draft"));
				}
				motd = ReadString(SettingKeys.MotdDraft, staged);
				if (request?.MotdDraft != null && request.MotdDraft != (motd ?? String.Empty))
				{
					return RestResults.Fail(Result.Fail(GenOnlineService.Flags.FlagCodes.Stale, new { What = "motd_draft" }));
				}
				await Database.Upstream.SetSetting(db, SettingKeys.Motd, JsonSerializer.Serialize(motd ?? String.Empty), actor.Name);
				await Database.Upstream.DeleteSetting(db, SettingKeys.MotdDraft);
				await m_audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.Motd, value = motd, published_draft = true });
				await MotdImages.PruneAsync(db, motd);
				await tx.CommitAsync();
			}
			await m_signals.ChangedAsync(db, GenOnlineService.Catalog.CatalogResources.Motd, DateTime.UtcNow.Ticks);
			return RestResults.Ok(await Answer(db));
		}

		private static async Task<ApplicationSettingsResponse> Answer(AppDbContext db)
		{
			string? staged = await Database.Upstream.GetSetting(db, SettingKeys.MotdDraft);
			return new ApplicationSettingsResponse
			{
				Motd = ReadString(SettingKeys.Motd, await Database.Upstream.GetSetting(db, SettingKeys.Motd)),
				HasMotdDraft = staged != null,
				MotdDraft = ReadString(SettingKeys.MotdDraft, staged)
			};
		}

		// Values are stored as JSON; a row that is not a JSON string reads as unset
		internal static string? ReadString(string key, string? json)
		{
			if (json == null)
			{
				return null;
			}

			try
			{
				return JsonNode.Parse(json) is JsonValue value && value.TryGetValue(out string? text) ? text : null;
			}
			catch (JsonException ex)
			{
				s_log.LogWarning(ex, "Application setting {Key} is not valid JSON", key);
				return null;
			}
		}
	}
}
