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
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GenOnlineService.Settings
{
	// The settings staff tune at runtime, today the message of the day with its staged draft
	public sealed class ApplicationSettingService(IDbContextFactory<AppDbContext> dbFactory, ApplicationSettingRepository settings, MotdImageService images, AuditRepository audit, CatalogSignals signals)
	{
		private static readonly ILogger s_log = AppLog.For(typeof(ApplicationSettingsController));
		private static readonly ILogger s_configLog = AppLog.For(typeof(ConfigSources));

		public async Task<ApplicationSettingsResponse> GetAsync()
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await AnswerAsync(db);
		}

		// The message players get now, null when none is set; {0} in it is the number of players online
		public async Task<string?> MotdAsync(int playersOnline)
		{
			string? stored;
			await using (AppDbContext db = await dbFactory.CreateDbContextAsync())
			{
				stored = await settings.GetAsync(db, SettingKeys.Motd);
			}

			if (stored != null && !ConfigSources.TryReadMotdSetting(stored, out _))
			{
				s_configLog.LogWarning("The motd setting is not a JSON string, no message of the day is sent");
			}

			return ConfigSources.MotdFrom(stored, playersOnline);
		}

		public async Task<ApplicationSettingsResponse> ChangeAsync(Database.ModerationActor actor, IReadOnlyDictionary<string, string?> changes)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (changes.Count > 0)
			{
				await using (var tx = await db.Database.BeginTransactionAsync())
				{
					foreach ((string key, string? value) in changes)
					{
						await settings.SetAsync(db, key, JsonSerializer.Serialize(value), actor.Name);
						await audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key, value });
					}
					if (changes.TryGetValue(SettingKeys.Motd, out string? motd))
					{
						await images.PruneAsync(db, motd, ReadString(SettingKeys.MotdDraft, await settings.GetAsync(db, SettingKeys.MotdDraft)));
					}
					await tx.CommitAsync();
				}

				if (changes.ContainsKey(SettingKeys.Motd))
				{
					await signals.ChangedAsync(db, Catalog.CatalogResources.Motd, DateTime.UtcNow.Ticks);
				}
			}

			return await AnswerAsync(db);
		}

		public async Task<ApplicationSettingsResponse> StageMotdAsync(Database.ModerationActor actor, string? motd)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			await settings.SetAsync(db, SettingKeys.MotdDraft, JsonSerializer.Serialize(motd ?? String.Empty), actor.Name);
			await audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.MotdDraft, value = motd });
			await images.PruneAsync(db, ReadString(SettingKeys.Motd, await settings.GetAsync(db, SettingKeys.Motd)), motd);
			await tx.CommitAsync();
			return await AnswerAsync(db);
		}

		public async Task<ApplicationSettingsResponse> DiscardMotdDraftAsync(Database.ModerationActor actor)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			if (await settings.DeleteAsync(db, SettingKeys.MotdDraft))
			{
				await audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.MotdDraft, discarded = true });
			}
			await images.PruneAsync(db, ReadString(SettingKeys.Motd, await settings.GetAsync(db, SettingKeys.Motd)));
			await tx.CommitAsync();
			return await AnswerAsync(db);
		}

		// confirmed is the text the staff saw, null to publish whatever is staged
		public async Task<Result<ApplicationSettingsResponse>> PublishMotdDraftAsync(Database.ModerationActor actor, string? confirmed)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			string? motd;
			await using (var tx = await db.Database.BeginTransactionAsync())
			{
				// locked, so a draft saved at the same moment waits and the text checked is the text published
				string? staged = await settings.GetForUpdateAsync(db, SettingKeys.MotdDraft);
				if (staged == null)
				{
					return Result.NotFound("motd_draft");
				}
				motd = ReadString(SettingKeys.MotdDraft, staged);
				if (confirmed != null && confirmed != (motd ?? String.Empty))
				{
					return Result.Fail(Flags.FlagCodes.Stale, new { What = "motd_draft" });
				}
				await settings.SetAsync(db, SettingKeys.Motd, JsonSerializer.Serialize(motd ?? String.Empty), actor.Name);
				await settings.DeleteAsync(db, SettingKeys.MotdDraft);
				await audit.AddAuditEntry(db, actor, ModerationActions.SettingUpdate, AuditTargetKinds.Setting, null, null, new { key = SettingKeys.Motd, value = motd, published_draft = true });
				await images.PruneAsync(db, motd);
				await tx.CommitAsync();
			}
			await signals.ChangedAsync(db, Catalog.CatalogResources.Motd, DateTime.UtcNow.Ticks);
			return Result.Success(await AnswerAsync(db));
		}

		private async Task<ApplicationSettingsResponse> AnswerAsync(AppDbContext db)
		{
			string? staged = await settings.GetAsync(db, SettingKeys.MotdDraft);
			return new ApplicationSettingsResponse
			{
				Motd = ReadString(SettingKeys.Motd, await settings.GetAsync(db, SettingKeys.Motd)),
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
