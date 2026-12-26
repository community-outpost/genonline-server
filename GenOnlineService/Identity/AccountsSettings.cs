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

namespace GenOnlineService.Identity
{
	public sealed class OAuthClientSettings
	{
		public string ClientID { get; init; } = String.Empty;
		public string DisplayName { get; init; } = String.Empty;
		public string Kind { get; init; } = String.Empty;
		public string Game { get; init; } = ClientGames.None;
		public string? MinVersion { get; init; }
		public List<string> RedirectUris { get; init; } = new();
	}

	public enum ProviderKind
	{
		Oidc,
		Discord,
		Google,
		Steam,
		GameReplays
	}

	// The environment owns names, roles and bans; the provider only signs people in
	public sealed class UpstreamProviderSettings
	{
		public static string DefaultDisplayName(string provider) => provider switch
		{
			"discord" => "Discord",
			"steam" => "Steam",
			"google" => "Google",
			"gamereplays" => "GameReplays",
			_ => provider,
		};

		public string Name { get; init; } = String.Empty;
		public ProviderKind Kind { get; init; } = ProviderKind.Oidc;
		public string BaseUrl { get; init; } = String.Empty;
		public string? ApplicationKey { get; init; }
		public string DisplayName { get; init; } = String.Empty;
		public bool Enabled { get; init; }
		public string Issuer { get; init; } = String.Empty;
		public string ClientID { get; init; } = String.Empty;
		public string ClientSecret { get; init; } = String.Empty;
		public bool AllowSignUp { get; init; } = true;
		public bool OnlyProvider { get; init; }
		public bool AutoLinkVerifiedEmail { get; init; }
		// Return URL registered at the provider when it is not this service's callback; it must redirect the browser, query intact, to CallbackPath here
		public string? RedirectUri { get; init; }
		// Steam only: headers sent with every request to Steam, such as Client: GeneralsOnline for the higher rate limit
		public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

		public string Source => AuthoritySources.UpstreamPrefix + Name;
		public string CallbackPath => $"users/auth/{Name}/callback";
		public string ReturnUri => RedirectUri ?? CallbackPath;
		public string SteamHandlerPath => $"/users/auth/{Name}/openid";

		private static readonly Dictionary<string, ProviderKind> s_kinds = new(StringComparer.Ordinal)
		{
			["oidc"] = ProviderKind.Oidc,
			["discord"] = ProviderKind.Discord,
			["google"] = ProviderKind.Google,
			["steam"] = ProviderKind.Steam,
			["gamereplays"] = ProviderKind.GameReplays
		};

		internal static ProviderKind KindOf(string name, string? kind)
		{
			if (!String.IsNullOrEmpty(kind))
			{
				return s_kinds.TryGetValue(kind, out ProviderKind configured) ? configured
					: throw new InvalidOperationException($"Accounts:providers:{name}:kind \"{kind}\" is unknown. Use one of {String.Join(", ", s_kinds.Keys)}.");
			}
			return s_kinds.TryGetValue(name, out ProviderKind byName) ? byName : ProviderKind.Oidc;
		}

		internal void Validate()
		{
			string prefix = $"Accounts:providers:{Name}";
			switch (Kind)
			{
				case ProviderKind.Oidc:
					if (!Uri.TryCreate(Issuer, UriKind.Absolute, out _))
					{
						throw new InvalidOperationException($"{prefix}:issuer must be the provider's absolute issuer URL.");
					}
					break;
				case ProviderKind.Discord:
				case ProviderKind.Google:
				case ProviderKind.GameReplays:
					if (String.IsNullOrEmpty(ClientID) || String.IsNullOrEmpty(ClientSecret))
					{
						throw new InvalidOperationException($"{prefix} needs client_id and client_secret of the application registered at {Kind}.");
					}
					if (Kind == ProviderKind.GameReplays
						&& (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? url) || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp)))
					{
						throw new InvalidOperationException($"{prefix}:base_url must be the absolute http or https URL of the folder holding authorize.php, token.php and resource.php.");
					}
					break;
			}

			using HttpRequestMessage probe = new();
			foreach ((string header, string value) in Headers)
			{
				if (Kind != ProviderKind.Steam || value.Any(Char.IsControl) || !probe.Headers.TryAddWithoutValidation(header, value))
				{
					throw new InvalidOperationException($"{prefix}:headers:{header} must be a valid request header, and only a steam provider sends headers.");
				}
			}

			if (RedirectUri != null)
			{
				if (Kind == ProviderKind.Steam)
				{
					throw new InvalidOperationException($"{prefix}:redirect_uri is not supported for Steam, whose return URL is always this service's.");
				}
				if (!Uri.TryCreate(RedirectUri, UriKind.Absolute, out Uri? relay) || (relay.Scheme != Uri.UriSchemeHttps && relay.Scheme != Uri.UriSchemeHttp))
				{
					throw new InvalidOperationException($"{prefix}:redirect_uri must be the absolute http or https return URL registered at the provider.");
				}
			}
		}
	}

	public sealed class PasswordSignInSettings
	{
		public const int MinimumLength = 8;
		public const int MaximumLength = 128;

		public bool Enabled { get; init; }
		public bool AllowSignUp { get; init; } = true;
		public int MinLength { get; init; } = MinimumLength;
		// Honeypot: people leave it empty, form-filling bots do not
		public bool Honeypot { get; init; } = true;
		// Sign-up attempts one client address may make per hour, 0 for no limit
		public int SignUpsPerAddressPerHour { get; init; } = 5;
		public List<string> EmailDomainDenyList { get; init; } = new();

		internal static PasswordSignInSettings Read(IConfigurationSection section)
		{
			int minLength = section.GetValue<int?>("min_length") ?? MinimumLength;
			if (minLength < MinimumLength || minLength > MaximumLength)
			{
				throw new InvalidOperationException($"Accounts:password:min_length must be between {MinimumLength} and {MaximumLength}.");
			}

			return new PasswordSignInSettings
			{
				Enabled = section.GetValue<bool>("enabled"),
				AllowSignUp = section.GetValue<bool?>("allow_sign_up") ?? true,
				MinLength = minLength,
				Honeypot = section.GetValue<bool?>("honeypot") ?? true,
				SignUpsPerAddressPerHour = Math.Max(0, section.GetValue<int?>("sign_up_per_address_per_hour") ?? 5),
				EmailDomainDenyList = (section.GetSection("email_domain_deny_list").Get<List<string>>() ?? new())
					.Select(d => d.Trim().ToLowerInvariant()).Where(d => d.Length > 0).Distinct().ToList()
			};
		}
	}

	public sealed class CaptchaSettings
	{
		public string? TurnstileSiteKey { get; init; }
		public string? TurnstileSecret { get; init; }

		// Off until both keys are set
		public bool Enabled => !String.IsNullOrWhiteSpace(TurnstileSiteKey) && !String.IsNullOrWhiteSpace(TurnstileSecret);

		internal static CaptchaSettings Read(IConfigurationSection section) => new()
		{
			TurnstileSiteKey = section.GetValue<string>("turnstile_site_key"),
			TurnstileSecret = section.GetValue<string>("turnstile_secret")
		};
	}

	public sealed class AccountsSettings
	{
		public const string GameScope = "game";
		// Without the game scope next to it, it opens only the game session of a mobile client
		public const string PlayScope = "play";
		public const string DefaultAudience = "genonline-api";

		public bool Enabled { get; init; } = true;

		// The issuer the application profile trusts when accounts runs elsewhere
		public string? Issuer { get; init; }
		public string Audience { get; init; } = DefaultAudience;
		public int AccessTokenMinutes { get; init; } = 15;
		public int RefreshTokenDays { get; init; } = 30;
		public int RefreshReuseLeewaySeconds { get; init; } = 30;
		public List<string> SigningCertificates { get; init; } = new();
		public List<string> EncryptionCertificates { get; init; } = new();
		public string? CertificatePassword { get; init; }

		// Development only: keys live in memory and every restart invalidates every token
		public bool EphemeralKeys { get; init; }
		public bool RequireHttps { get; init; } = true;
		public List<OAuthClientSettings> Clients { get; init; } = new();
		public List<UpstreamProviderSettings> Providers { get; init; } = new();
		public PasswordSignInSettings Password { get; init; } = new();
		public CaptchaSettings Captcha { get; init; } = new();
		public PasskeySettings Passkeys { get; init; } = new();
		public AgreementsSettings Agreements { get; init; } = new();
		public HostSettings Hosts { get; init; } = HostSettings.Single;

		// What this environment calls itself to native clients, such as on the page the game shows after sign-in
		public string ServiceName { get; init; } = DefaultServiceName;

		public const string DefaultServiceName = "Generals Online";
		// the game drops a longer name, so a longer one is refused here
		public const int ServiceNameMaxBytes = 64;

		internal static string ReadServiceName(string? configured)
		{
			string name = (configured ?? String.Empty).Trim();
			if (name.Length == 0)
			{
				return DefaultServiceName;
			}
			if (name.Any(Char.IsControl) || System.Text.Encoding.UTF8.GetByteCount(name) > ServiceNameMaxBytes)
			{
				throw new InvalidOperationException($"Accounts:service_name must be at most {ServiceNameMaxBytes} bytes of UTF-8 without control characters.");
			}
			return name;
		}

		public static readonly IReadOnlyList<string> DefaultCoverImages = ["/portal/faction-usa.webp", "/portal/faction-china.webp", "/portal/faction-gla.webp"];

		// Missing means the faction art; a configured list replaces it, an empty one leaves the plain dark ground.
		public List<string> CoverImages { get; init; } = new(DefaultCoverImages);

		// Every entry must be a path on this service: a page naming another host would hand every visitor's address to it
		internal static List<string> ReadCoverImages(IConfigurationSection section)
		{
			if (!section.Exists())
			{
				return new(DefaultCoverImages);
			}
			var paths = new List<string>();
			foreach (string? entry in section.GetChildren().Select(c => c.Value).Append(section.Value))
			{
				string path = (entry ?? String.Empty).Trim();
				if (path.Length == 0)
				{
					continue;
				}
				if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("/\\", StringComparison.Ordinal) || path.Any(Char.IsWhiteSpace) || path.Contains('"') || path.Contains('\''))
				{
					throw new InvalidOperationException($"Accounts:cover_images entries must be paths on this service, such as /portal/faction-usa.webp. \"{path}\" is not.");
				}
				paths.Add(path);
			}
			return paths;
		}

		public IEnumerable<UpstreamProviderSettings> EnabledProviders => Providers.Where(p => p.Enabled);

		// true when missing: https-only cookies and OpenIddict transport security; a local plain http run sets false.
		public static bool EnforceHttps(IConfiguration config) => config.GetSection("Core").GetValue<bool?>("enforce_https") ?? true;

		public static AccountsSettings Read(IConfiguration config)
		{
			IConfigurationSection section = config.GetSection("Accounts");

			var clients = section.GetSection("clients").GetChildren().Select(c => new OAuthClientSettings
			{
				ClientID = c.GetValue<string>("client_id") ?? String.Empty,
				DisplayName = c.GetValue<string>("display_name") ?? c.GetValue<string>("client_id") ?? String.Empty,
				Kind = c.GetValue<string>("kind") ?? String.Empty,
				Game = c.GetValue<string>("game") ?? ClientGames.None,
				MinVersion = c.GetValue<string>("min_version"),
				RedirectUris = c.GetSection("redirect_uris").Get<List<string>>() ?? new()
			}).Where(c => c.ClientID.Length > 0).ToList();

			var providers = section.GetSection("providers").GetChildren().Select(p => new UpstreamProviderSettings
			{
				Name = p.Key,
				Kind = UpstreamProviderSettings.KindOf(p.Key, p.GetValue<string>("kind")),
				BaseUrl = (p.GetValue<string>("base_url") ?? String.Empty).TrimEnd('/'),
				ApplicationKey = String.IsNullOrEmpty(p.GetValue<string>("application_key")) ? null : p.GetValue<string>("application_key"),
				DisplayName = p.GetValue<string>("display_name") ?? UpstreamProviderSettings.DefaultDisplayName(p.Key),
				Enabled = p.GetValue<bool>("enabled"),
				Issuer = p.GetValue<string>("issuer") ?? String.Empty,
				ClientID = p.GetValue<string>("client_id") ?? String.Empty,
				ClientSecret = p.GetValue<string>("client_secret") ?? String.Empty,
				AllowSignUp = p.GetValue<bool?>("allow_sign_up") ?? true,
				OnlyProvider = p.GetValue<bool>("only_provider"),
				AutoLinkVerifiedEmail = p.GetValue<bool>("auto_link_verified_email"),
				Headers = p.GetSection("headers").GetChildren().ToDictionary(h => h.Key, h => h.Value ?? String.Empty),
				RedirectUri = String.IsNullOrEmpty(p.GetValue<string>("redirect_uri")) ? null : p.GetValue<string>("redirect_uri")
			}).ToList();

			foreach (UpstreamProviderSettings provider in providers.Where(p => p.Enabled))
			{
				provider.Validate();
			}

			HostSettings hosts = HostSettings.Read(config, section.GetValue<string>("issuer"));
			if (hosts.Split && section.GetValue<bool?>("enabled") == false)
			{
				throw new InvalidOperationException("Hosts names a login and a portal host, which need Accounts:enabled.");
			}
			if (hosts.Split && (clients.Any(c => c.ClientID == PortalSession.ClientID) || providers.Any(p => p.Name == PortalSession.Provider)))
			{
				throw new InvalidOperationException($"The client id {PortalSession.ClientID} and the provider name {PortalSession.Provider} belong to the portal's own sign-in when Hosts names separate hosts.");
			}

			return new AccountsSettings
			{
				Hosts = hosts,
				Enabled = section.GetValue<bool?>("enabled") ?? true,
				Issuer = section.GetValue<string>("issuer"),
				Audience = section.GetValue<string>("audience") ?? DefaultAudience,
				AccessTokenMinutes = section.GetValue<int?>("access_token_minutes") ?? 15,
				RefreshTokenDays = section.GetValue<int?>("refresh_token_days") ?? 30,
				RefreshReuseLeewaySeconds = section.GetValue<int?>("refresh_reuse_leeway_seconds") ?? 30,
				SigningCertificates = section.GetSection("signing_certificates").Get<List<string>>() ?? new(),
				EncryptionCertificates = section.GetSection("encryption_certificates").Get<List<string>>() ?? new(),
				CertificatePassword = section.GetValue<string>("certificate_password"),
				EphemeralKeys = section.GetValue<bool>("ephemeral_keys"),
				RequireHttps = EnforceHttps(config),
				Clients = clients,
				Providers = providers,
				Password = PasswordSignInSettings.Read(section.GetSection("password")),
				Captcha = CaptchaSettings.Read(section.GetSection("captcha")),
				Passkeys = PasskeySettings.Read(section.GetSection("passkeys")),
				Agreements = AgreementsSettings.Read(config.GetSection("Agreements")),
				CoverImages = ReadCoverImages(section.GetSection("cover_images")),
				ServiceName = ReadServiceName(section.GetValue<string>("service_name"))
			};
		}
	}
}
