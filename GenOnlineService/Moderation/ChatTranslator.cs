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
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// Translates public chat to English with a self-hosted LibreTranslate or Azure Translator after the line is delivered, so chat never waits on it
	public sealed class ChatTranslator
	{
		public const string LibreTranslate = "libretranslate";
		public const string Azure = "azure";
		public const string AzureEndpoint = "https://api.cognitive.microsofttranslator.com/";

		public sealed record Settings(Uri Url, string? ApiKey, string Provider = LibreTranslate, string? Region = null, bool Private = false);

		// Off by default, so private messages and unsent drafts reach the provider only once an operator allows it
		public bool TranslatesPrivate => m_settings.Private;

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

		// Chat repeats itself, so an answer is kept for a while, also the answer that a line needs no translation
		public const int MaximumCached = 2000;
		public static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(1);
		private readonly Dictionary<string, (TranslatedText? Answer, DateTime Until)> m_cache = [];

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
				s_log.LogInformation("Chat translation is off because Translation:url, or Translation:api_key for Azure, is missing");
				return;
			}
			HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
			Current = new ChatTranslator(settings, http, dbFactory, RealtimeOut.Users, () => StaffRoles.HoldersOf(Permissions.ChatLogs), TimeProvider.System);
		}

		// Translation:provider picks LibreTranslate, the default, or Azure, which is off without a key
		public static Settings? Load(IConfiguration? config)
		{
			string provider = (config?.GetValue<string>("Translation:provider") ?? LibreTranslate).Trim().ToLowerInvariant();
			if (provider != LibreTranslate && provider != Azure)
			{
				throw new InvalidOperationException("Translation:provider must be libretranslate or azure.");
			}
			string? key = config?.GetValue<string>("Translation:api_key");
			key = String.IsNullOrWhiteSpace(key) ? null : key;
			string? url = config?.GetValue<string>("Translation:url");
			if (provider == Azure)
			{
				if (key == null)
				{
					return null;
				}
				url = String.IsNullOrWhiteSpace(url) ? AzureEndpoint : url;
			}
			else if (String.IsNullOrWhiteSpace(url))
			{
				return null;
			}
			if (!Uri.TryCreate(url.EndsWith('/') ? url : url + "/", UriKind.Absolute, out Uri? uri))
			{
				throw new InvalidOperationException("Translation:url must be an absolute URL, such as http://libretranslate:5000.");
			}
			string? region = config?.GetValue<string>("Translation:region");
			return new Settings(uri, key, provider, provider == Azure && !String.IsNullOrWhiteSpace(region) ? region : null, config?.GetValue("Translation:private", false) ?? false);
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

				string labelled = Labelled(translated);
				if (m_dbFactory != null)
				{
					await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
					await Database.Chat.SetTranslation(db, stored.ID, labelled);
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
						Translation = labelled
					});
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Translating chat message {MessageId} failed", stored.ID);
			}
		}

		public sealed record TranslatedText(string Language, string Text);

		// What staff read: the English text behind the language it came from, as "[FR] Good game everyone"
		public static string Labelled(TranslatedText translated)
		{
			string text = "[" + translated.Language.ToUpperInvariant() + "] " + translated.Text;
			return text.Length > Database.Chat.MaximumTranslationLength ? text[..Database.Chat.MaximumTranslationLength] : text;
		}

		private static string CacheKey(string text) => String.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

		private bool TryCached(string key, out TranslatedText? answer)
		{
			lock (m_cache)
			{
				if (m_cache.TryGetValue(key, out (TranslatedText? Answer, DateTime Until) entry) && m_time.GetUtcNow().UtcDateTime < entry.Until)
				{
					answer = entry.Answer;
					return true;
				}
			}
			answer = null;
			return false;
		}

		private void Cache(string key, TranslatedText? answer)
		{
			DateTime now = m_time.GetUtcNow().UtcDateTime;
			lock (m_cache)
			{
				if (m_cache.Count >= MaximumCached)
				{
					foreach (string old in m_cache.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList())
					{
						m_cache.Remove(old);
					}
					if (m_cache.Count >= MaximumCached)
					{
						m_cache.Clear();
					}
				}
				m_cache[key] = (answer, now + CacheLifetime);
			}
		}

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
				s_log.LogWarning(ex, "The translator did not answer, chat translation pauses for {Pause}", FailurePause);
				return null;
			}
		}

		public static bool IsFailure(Exception ex) => ex is HttpRequestException or TaskCanceledException or JsonException;

		// For staff asking for one line: ignores the pause and throws what IsFailure names, so the caller can say the call failed
		// A draft is sent as it comes back, so it is translated however short it is and cached by its exact text, as the case of a link matters
		public async Task<TranslatedText?> TranslateNowAsync(string text, CancellationToken cancellationToken = default, string target = TargetLanguage, bool draft = false)
		{
			// Slang, names, links and numbers alone give a translator nothing to work with, so such a line costs no call
			if (draft ? ChatGlossary.Core(text).Length == 0 : !ChatGlossary.WorthTranslating(text))
			{
				return null;
			}
			string key = draft ? "draft " + target + " " + text : target + " " + CacheKey(text);
			if (TryCached(key, out TranslatedText? cached))
			{
				return cached;
			}

			// Glossary terms, mentions and links travel in spans the translator leaves alone, which needs the HTML form of the call
			bool html = ChatGlossary.HasKeptTokens(text);
			string query = html ? ChatGlossary.Protect(text) : text;
			(string? language, string? translation) = m_settings.Provider == Azure ? await AzureAsync(query, html, target, cancellationToken) : await LibreTranslateAsync(text, query, html, target, cancellationToken);
			translation = (html && translation != null ? ChatGlossary.Unprotect(translation) : translation)?.Trim();

			TranslatedText? answer = null;
			if (!String.IsNullOrEmpty(language) && language != target && !String.IsNullOrEmpty(translation) && !String.Equals(translation, text.Trim(), StringComparison.OrdinalIgnoreCase))
			{
				answer = new TranslatedText(language, translation.Length > Database.Chat.MaximumTranslationLength ? translation[..Database.Chat.MaximumTranslationLength] : translation);
			}
			Cache(key, answer);
			return answer;
		}

		// The language is detected on the words outside the glossary, as English slang in a line misleads the detector
		private async Task<(string? Language, string? Translation)> LibreTranslateAsync(string text, string query, bool html, string target, CancellationToken cancellationToken)
		{
			DetectedLanguage[]? detected = await PostAsync<DetectedLanguage[]>("detect", new { q = ChatGlossary.Core(text), api_key = m_settings.ApiKey }, cancellationToken);
			string? language = detected?.OrderByDescending(d => d.Confidence).FirstOrDefault()?.Language;
			if (String.IsNullOrEmpty(language) || language == target)
			{
				return (language, null);
			}
			TranslateResponse? response = await PostAsync<TranslateResponse>("translate", new { q = query, source = language, target, format = html ? "html" : "text", api_key = m_settings.ApiKey }, cancellationToken);
			return (language, response?.TranslatedText);
		}

		// Azure detects and translates in one billed call, so English lines cost characters too
		private async Task<(string? Language, string? Translation)> AzureAsync(string text, bool html, string target, CancellationToken cancellationToken)
		{
			using HttpRequestMessage request = new(HttpMethod.Post, new Uri(m_settings.Url, "translate?api-version=3.0&to=" + (target == "zh" ? "zh-Hans" : target) + (html ? "&textType=html" : "")))
			{
				Content = JsonContent.Create(new[] { new { Text = text } }, options: JsonSerializerOptions.Default)
			};
			request.Headers.Add("Ocp-Apim-Subscription-Key", m_settings.ApiKey);
			if (m_settings.Region != null)
			{
				request.Headers.Add("Ocp-Apim-Subscription-Region", m_settings.Region);
			}
			using HttpResponseMessage response = await m_http.SendAsync(request, cancellationToken);
			response.EnsureSuccessStatusCode();
			AzureResult? result = (await response.Content.ReadFromJsonAsync<AzureResult[]>(cancellationToken))?.FirstOrDefault();
			return (result?.DetectedLanguage?.Language, result?.Translations?.FirstOrDefault()?.Text);
		}

		private async Task<T?> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
		{
			using HttpResponseMessage response = await m_http.PostAsJsonAsync(new Uri(m_settings.Url, path), body, cancellationToken);
			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
		}

		private sealed record AzureResult([property: JsonPropertyName("detectedLanguage")] AzureLanguage? DetectedLanguage, [property: JsonPropertyName("translations")] AzureTranslation[]? Translations);

		private sealed record AzureLanguage([property: JsonPropertyName("language")] string? Language);

		private sealed record AzureTranslation([property: JsonPropertyName("text")] string? Text);

		private sealed record DetectedLanguage([property: JsonPropertyName("language")] string? Language, [property: JsonPropertyName("confidence")] double Confidence);

		private sealed record TranslateResponse([property: JsonPropertyName("translatedText")] string? TranslatedText);
	}
}
