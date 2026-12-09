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

using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GenOnlineService.Realtime
{
	// Translates public chat to English with a self-hosted LibreTranslate after the line is delivered, so chat never waits on it
	public sealed class ChatTranslator
	{
		public sealed record Settings(Uri Url, string? ApiKey);

		public const string TargetLanguage = "en";

		// A failed call pauses translation for a while, so an outage does not queue a call and a warning per chat line
		public static readonly TimeSpan FailurePause = TimeSpan.FromMinutes(1);

		private static readonly ILogger s_log = AppLog.For(typeof(ChatTranslator));

		public static ChatTranslator? Current { get; private set; }

		private readonly Settings m_settings;
		private readonly HttpClient m_http;
		private readonly IDbContextFactory<AppDbContext>? m_dbFactory;
		private readonly Func<IReadOnlyList<long>, IRealtimeClient> m_usersOf;
		private readonly Func<IEnumerable<long>> m_staff;
		private readonly TimeProvider m_time;
		private DateTime m_pausedUntil = DateTime.MinValue;

		internal ChatTranslator(Settings settings, HttpClient http, IDbContextFactory<AppDbContext>? dbFactory, Func<IReadOnlyList<long>, IRealtimeClient> usersOf, Func<IEnumerable<long>> staff, TimeProvider time)
		{
			m_settings = settings;
			m_http = http;
			m_dbFactory = dbFactory;
			m_usersOf = usersOf;
			m_staff = staff;
			m_time = time;
		}

		public static void Initialize(IConfiguration config, IDbContextFactory<AppDbContext> dbFactory)
		{
			Settings? settings = Load(config);
			if (settings == null)
			{
				s_log.LogInformation("Chat translation is off because Translation:url is missing");
				return;
			}
			HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
			Current = new ChatTranslator(settings, http, dbFactory, RealtimeOut.Users, () => StaffRoles.HoldersOf(Permissions.ChatLogs), TimeProvider.System);
		}

		public static Settings? Load(IConfiguration? config)
		{
			string? url = config?.GetValue<string>("Translation:url");
			if (String.IsNullOrWhiteSpace(url))
			{
				return null;
			}
			if (!Uri.TryCreate(url.EndsWith('/') ? url : url + "/", UriKind.Absolute, out Uri? uri))
			{
				throw new InvalidOperationException("Translation:url must be an absolute URL, such as http://libretranslate:5000.");
			}
			string? key = config?.GetValue<string>("Translation:api_key");
			return new Settings(uri, String.IsNullOrWhiteSpace(key) ? null : key);
		}

		// Staff who may read the chat logs, limited to the audience of the line when it has one
		public static long[] Recipients(IEnumerable<long> staff, IEnumerable<long>? audience)
		{
			HashSet<long> holders = staff.ToHashSet();
			return (audience ?? holders).Where(holders.Contains).Distinct().ToArray();
		}

		// Fire and forget, every failure ends here as a log line
		public static void Fire(ChatMessage stored, IEnumerable<long>? audience)
		{
			ChatTranslator? translator = Current;
			if (translator != null)
			{
				_ = Task.Run(() => translator.ProcessAsync(stored, audience?.ToArray()));
			}
		}

		internal async Task ProcessAsync(ChatMessage stored, IReadOnlyList<long>? audience)
		{
			try
			{
				TranslatedText? translated = await TranslateAsync(stored.Content);
				if (translated == null)
				{
					return;
				}

				if (m_dbFactory != null)
				{
					await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
					await Database.Chat.SetTranslation(db, stored.ID, translated.Text);
				}

				long[] recipients = Recipients(m_staff(), audience);
				if (recipients.Length > 0)
				{
					await m_usersOf(recipients).MessageTranslation(new MessageTranslationEvent
					{
						ChannelId = RealtimeHub.ConversationIDOf(stored, stored.SenderID),
						MessageId = stored.ID.ToString(CultureInfo.InvariantCulture),
						AuthorId = stored.SenderID,
						Content = stored.Content,
						Language = translated.Language,
						Translation = translated.Text
					});
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Translating chat message {MessageId} failed", stored.ID);
			}
		}

		public sealed record TranslatedText(string Language, string Text);

		// Null for English, for text with no detected language, for a translation equal to the original and while paused
		internal async Task<TranslatedText?> TranslateAsync(string text, CancellationToken cancellationToken = default)
		{
			if (m_time.GetUtcNow().UtcDateTime < m_pausedUntil)
			{
				return null;
			}
			try
			{
				return await TranslateNowAsync(text, cancellationToken);
			}
			catch (Exception ex) when (IsFailure(ex))
			{
				m_pausedUntil = m_time.GetUtcNow().UtcDateTime + FailurePause;
				s_log.LogWarning(ex, "LibreTranslate did not answer, chat translation pauses for {Pause}", FailurePause);
				return null;
			}
		}

		public static bool IsFailure(Exception ex) => ex is HttpRequestException or TaskCanceledException or JsonException;

		// For staff asking for one line: ignores the pause and throws what IsFailure names, so the caller can say the call failed
		public async Task<TranslatedText?> TranslateNowAsync(string text, CancellationToken cancellationToken = default)
		{
			DetectedLanguage[]? detected = await PostAsync<DetectedLanguage[]>("detect", new { q = text, api_key = m_settings.ApiKey }, cancellationToken);
			string? language = detected?.OrderByDescending(d => d.Confidence).FirstOrDefault()?.Language;
			if (String.IsNullOrEmpty(language) || language == TargetLanguage)
			{
				return null;
			}

			TranslateResponse? response = await PostAsync<TranslateResponse>("translate", new { q = text, source = language, target = TargetLanguage, format = "text", api_key = m_settings.ApiKey }, cancellationToken);
			string? translation = response?.TranslatedText?.Trim();
			if (String.IsNullOrEmpty(translation) || String.Equals(translation, text.Trim(), StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			return new TranslatedText(language, translation.Length > Database.Chat.MaximumTranslationLength ? translation[..Database.Chat.MaximumTranslationLength] : translation);
		}

		private async Task<T?> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
		{
			using HttpResponseMessage response = await m_http.PostAsJsonAsync(new Uri(m_settings.Url, path), body, cancellationToken);
			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
		}

		private sealed record DetectedLanguage([property: JsonPropertyName("language")] string? Language, [property: JsonPropertyName("confidence")] double Confidence);

		private sealed record TranslateResponse([property: JsonPropertyName("translatedText")] string? TranslatedText);
	}
}
