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

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;

namespace GenOnlineService.Identity
{
	// Cloudflare Turnstile on sign-up, off until both keys are configured
	public sealed class SignUpCaptcha
	{
		public const string HttpClientName = "turnstile";
		public const string TokenField = "cf-turnstile-response";
		public const string ScriptUrl = "https://challenges.cloudflare.com/turnstile/v0/api.js";
		public const string VerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
		// The page sets no script policy otherwise, so the widget needs its host named once one exists
		public const string ContentSecurityPolicy = "frame-ancestors 'none'; script-src 'self' https://challenges.cloudflare.com; frame-src https://challenges.cloudflare.com";

		private static readonly ILogger s_log = AppLog.For(typeof(SignUpCaptcha));
		private readonly CaptchaSettings m_settings;
		private readonly IHttpClientFactory m_http;

		public SignUpCaptcha(AccountsSettings settings, IHttpClientFactory http)
		{
			m_settings = settings.Captcha;
			m_http = http;
		}

		public bool Enabled => m_settings.Enabled;

		public string Widget() => $"<div class=\"cf-turnstile\" data-sitekey=\"{System.Net.WebUtility.HtmlEncode(m_settings.TurnstileSiteKey)}\"></div><script src=\"{ScriptUrl}\" async defer></script>";

		// A failed or slow siteverify refuses the sign-up: with the check on, no answer is not a pass
		public async Task<bool> Verify(string? token, string? remoteIp, CancellationToken cancel = default)
		{
			if (!Enabled)
			{
				return true;
			}
			if (String.IsNullOrWhiteSpace(token))
			{
				return false;
			}

			try
			{
				var form = new List<KeyValuePair<string, string>> { new("secret", m_settings.TurnstileSecret!), new("response", token) };
				if (!String.IsNullOrEmpty(remoteIp))
				{
					form.Add(new("remoteip", remoteIp));
				}
				using HttpClient client = m_http.CreateClient(HttpClientName);
				using HttpResponseMessage response = await client.PostAsync(VerifyUrl, new FormUrlEncodedContent(form), cancel);
				if (!response.IsSuccessStatusCode)
				{
					s_log.LogWarning("Turnstile siteverify answered {Status}", (int)response.StatusCode);
					return false;
				}
				using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
				return body.RootElement.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.True;
			}
			catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
			{
				s_log.LogWarning(ex, "Turnstile siteverify failed");
				return false;
			}
		}
	}

	// Sign-up attempts per client address, counted whether or not the attempt succeeds
	public sealed class SignUpLimiter : IDisposable
	{
		private readonly PartitionedRateLimiter<string>? m_limiter;

		public SignUpLimiter(AccountsSettings settings)
		{
			int limit = settings.Password.SignUpsPerAddressPerHour;
			if (limit > 0)
			{
				m_limiter = PartitionedRateLimiter.Create<string, string>(address => RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
				{
					PermitLimit = limit,
					Window = TimeSpan.FromHours(1),
					QueueLimit = 0
				}));
			}
		}

		// No address, no partition: the proxy always supplies one, so a missing one must not share a bucket
		public bool TryAcquire(string? address) => m_limiter == null || String.IsNullOrEmpty(address) || m_limiter.AttemptAcquire(address).IsAcquired;

		public void Dispose() => m_limiter?.Dispose();
	}

	// FingerprintJS visitor ids are 32 hex characters, a weak signal that must never reach the database unchecked
	public static class BrowserFingerprints
	{
		public const string Field = "fp_visitor_id";
		public const string LibraryPath = "/portal/fp.umd.min.js";
		public const string LoaderPath = "/portal/browser-fingerprint.js";

		// The loader also keeps the id in this cookie for half an hour, so a sign-in that posts no form of ours carries it: a provider
		// button (a link) and the passkey button. Read only by this host; the value is checked like the field
		public const string Cookie = "go_fp";
		// where a provider sign-in keeps it through the provider's round trip
		public const string ChallengeItem = "go_fp";

		private static readonly Regex s_valid = new("^[0-9a-fA-F]{16,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

		public static string? Clean(string? visitorId)
			=> visitorId != null && s_valid.IsMatch(visitorId) ? visitorId.ToLowerInvariant() : null;

		// Both files are served by this host, so the page works without a CDN and without a script policy change
		public static string Markup() => FieldMarkup() + Scripts();

		public static string FieldMarkup() => $"<input type=\"hidden\" name=\"{Field}\" id=\"{Field}\">";

		public static string Scripts()
			=> $"<script src=\"{PortalAssets.Url(LibraryPath)}\" defer></script><script src=\"{PortalAssets.Url(LoaderPath)}\" defer></script>";

		// The form's field when it came, else the cookie the loader left; null when neither is a visitor id
		public static string? FromRequest(Microsoft.AspNetCore.Http.HttpRequest request, string? formValue)
			=> Clean(formValue) ?? Clean(request.Cookies[Cookie]);
	}
}
