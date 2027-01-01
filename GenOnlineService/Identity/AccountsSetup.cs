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

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Client;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Core;
using OpenIddict.Server;
using OpenIddict.EntityFrameworkCore.Models;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OidcPermissions = OpenIddict.Abstractions.OpenIddictConstants.Permissions;

namespace GenOnlineService.Identity
{
	// RFC 8252 section 7.3: a native client's loopback redirect URI matches on any port
	public sealed class LoopbackApplicationManager : OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication>
	{
		public LoopbackApplicationManager(
			IOpenIddictApplicationCache<OpenIddictEntityFrameworkCoreApplication> cache,
			ILogger<OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication>> logger,
			IOptionsMonitor<OpenIddictCoreOptions> options,
			IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication> store)
			: base(cache, logger, options, store)
		{
		}

		public override async ValueTask<bool> ValidateRedirectUriAsync(OpenIddictEntityFrameworkCoreApplication application, string uri, CancellationToken cancellationToken = default)
		{
			if (await base.ValidateRedirectUriAsync(application, uri, cancellationToken))
			{
				return true;
			}

			if (!IsLoopback(uri, out Uri? given))
			{
				return false;
			}

			foreach (string registered in await GetRedirectUrisAsync(application, cancellationToken))
			{
				// only a registration without a port opts in, and host, path and query must match exactly
				if (IsLoopback(registered, out Uri? expected)
					&& expected!.IsDefaultPort
					&& !registered.Contains(":80/", StringComparison.Ordinal)
					&& String.Equals(expected.Host, given!.Host, StringComparison.OrdinalIgnoreCase)
					&& String.Equals(expected.AbsolutePath, given.AbsolutePath, StringComparison.Ordinal)
					&& String.Equals(expected.Query, given.Query, StringComparison.Ordinal)
					&& given.Fragment.Length == 0)
				{
					return true;
				}
			}

			return false;
		}

		private static bool IsLoopback(string uri, out Uri? parsed)
		{
			return Uri.TryCreate(uri, UriKind.Absolute, out parsed)
				&& parsed.Scheme == Uri.UriSchemeHttp
				&& String.IsNullOrEmpty(parsed.UserInfo)
				&& IPAddress.TryParse(parsed.Host.Trim('[', ']'), out IPAddress? address)
				&& IPAddress.IsLoopback(address);
		}
	}

	public static class AccountsSetup
	{
		private static readonly ILogger s_log = AppLog.For(typeof(AccountsSetup));

		public static readonly IReadOnlyList<string> RegisteredScopes = new[] { Scopes.OpenId, Scopes.Profile, Scopes.OfflineAccess, AccountsSettings.GameScope };

		public static OpenIddictBuilder AddOpenIddictCore(this IServiceCollection services)
		{
			// the token and authorization managers end the game sessions of what they revoke
			services.AddSessionAccess();

			// OpenIddict stores modify the entities they read, so their context tracks changes
			services.AddScoped<AppDbContext>(sp =>
			{
				AppDbContext db = sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
				db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
				return db;
			});

			return services.AddOpenIddict()
				.AddCore(options =>
				{
					options.UseEntityFrameworkCore().UseDbContext<AppDbContext>();
					options.ReplaceApplicationManager<OpenIddictEntityFrameworkCoreApplication, LoopbackApplicationManager>();
					options.ReplaceAuthorizationManager<OpenIddictEntityFrameworkCoreAuthorization, SignInAuthorizationManager>();
					options.ReplaceTokenManager<OpenIddictEntityFrameworkCoreToken, SignInTokenManager>();
				});
		}

		public static void AddGenOnlineIdentity(this IServiceCollection services, AccountsSettings settings, bool development)
		{
			OpenIddictBuilder openIddict = services.AddOpenIddictCore();

			if (settings.Enabled)
			{
				AddAccounts(services, openIddict, settings, development);
			}

			openIddict.AddValidation(options =>
			{
				if (settings.Enabled)
				{
					options.UseLocalServer();
					// every revocation (logout, resets, bans, revoke_sessions, a disabled client) also revokes the sign-in's stored tokens,
					// so checking the access token's own entry stops it at once
					options.EnableTokenEntryValidation();
				}
				else
				{
					if (String.IsNullOrWhiteSpace(settings.Issuer))
					{
						throw new InvalidOperationException("Accounts:issuer is required when Accounts:enabled is false.");
					}

					options.SetIssuer(settings.Issuer);
					options.UseSystemNetHttp();
				}

				options.AddAudiences(settings.Audience);
				options.UseAspNetCore();
			});
		}

		private static void AddAccounts(IServiceCollection services, OpenIddictBuilder openIddict, AccountsSettings settings, bool development)
		{
			OAuthKeys? keys = LoadKeys(settings, development);

			services.AddIdentityCore<User>(options =>
				{
					options.User.RequireUniqueEmail = false;
					options.User.AllowedUserNameCharacters = String.Empty;

					options.Lockout.AllowedForNewUsers = true;
					options.Lockout.MaxFailedAccessAttempts = 5;
					options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

					options.Password.RequiredLength = settings.Password.MinLength;
					options.Password.RequireDigit = false;
					options.Password.RequireLowercase = false;
					options.Password.RequireUppercase = false;
					options.Password.RequireNonAlphanumeric = false;
					options.Password.RequiredUniqueChars = 1;

					options.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProviderOptions.ProviderName;
					options.Tokens.PasswordResetTokenProvider = PasswordResetTokenProviderOptions.ProviderName;
				})
				.AddUserStore<GoUserStore>()
				.AddPasswordValidator<MaximumLengthPasswordValidator>()
				.AddTokenProvider<AuthenticatorTokenProvider<User>>(TokenOptions.DefaultAuthenticatorProvider)
				.AddTokenProvider<EmailConfirmationTokenProvider>(EmailConfirmationTokenProviderOptions.ProviderName)
				.AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProviderOptions.ProviderName)
				.AddSignInManager();

			// a passkey signs in without a name, and with the device check it counts as a second factor
			services.Configure<IdentityPasskeyOptions>(options =>
			{
				options.ServerDomain = Passkeys.ServerDomain(settings.Hosts);
				options.UserVerificationRequirement = "required";
				options.ResidentKeyRequirement = "required";
			});

			// Identity's own user validator would refuse a second "Player": display names are not unique (Name#tag)
			services.RemoveAll<IUserValidator<User>>();
			services.AddScoped<IUserValidator<User>, GoUserValidator>();

			services.AddAuthentication().AddIdentityCookies(cookies =>
			{
				cookies.ApplicationCookie?.Configure(options =>
				{
					options.LoginPath = "/users/sign_in";
					options.LogoutPath = "/users/sign_out";
					options.AccessDeniedPath = "/users/sign_in";
					options.Cookie.Name = "go_session";
					options.Cookie.SameSite = SameSiteMode.Lax;
					options.Cookie.SecurePolicy = settings.RequireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
					options.ExpireTimeSpan = TimeSpan.FromDays(14);

					// the portal host has no sign-in page: its pages start the OAuth flow to the login host instead
					var toSignIn = options.Events.OnRedirectToLogin;
					options.Events.OnRedirectToLogin = context =>
					{
						if (settings.Hosts.Split && settings.Hosts.IsPortal(context.Request))
						{
							context.RedirectUri = PortalSession.SignInPath + new Uri(context.RedirectUri).Query;
						}
						return toSignIn(context);
					};
				});

				cookies.TwoFactorUserIdCookie?.Configure(options =>
				{
					options.Cookie.Name = "go_two_factor";
					options.Cookie.SameSite = SameSiteMode.Lax;
					options.Cookie.SecurePolicy = settings.RequireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
					options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
				});
			});

			// a blocked user's stamp is rotated, so their website cookie stops within a minute
			services.Configure<SecurityStampValidatorOptions>(options =>
			{
				options.ValidationInterval = TimeSpan.FromMinutes(1);
				// the rebuilt cookie keeps how it signed in (the method and amr), which Identity's rebuild drops
				options.OnRefreshingPrincipal = context =>
				{
					if (context.NewPrincipal?.Identity is System.Security.Claims.ClaimsIdentity rebuilt && context.CurrentPrincipal != null)
					{
						foreach (System.Security.Claims.Claim claim in context.CurrentPrincipal.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.AuthenticationMethod || c.Type == "amr"))
						{
							if (!rebuilt.HasClaim(claim.Type, claim.Value))
							{
								rebuilt.AddClaim(new System.Security.Claims.Claim(claim.Type, claim.Value));
							}
						}
					}
					return Task.CompletedTask;
				};
			});

			services.AddScoped<UpstreamAccounts>();
			services.AddScoped<PasswordAccounts>();
			services.TryAddTransient<Mail.IEmailSender, Mail.DisabledEmailSender>();
			services.AddScoped<AccountMail>();
			services.TryAddSingleton<AccountMailLimiter>();
			services.TryAddSingleton<AccountSocialLimiter>();
			services.AddHttpClient(SignUpCaptcha.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(5));
			services.TryAddSingleton<SignUpCaptcha>();
			services.TryAddSingleton<SignUpLimiter>();
			Realtime.PresenceWiring.AddPresence(services);
			TextRules.TextRuleWiring.AddTextRules(services);
			services.TryAddSingleton<Names.PlayerNames>();

			// the device flow's slow_down check reads this clock and cache
			services.TryAddSingleton(TimeProvider.System);
			services.TryAddSingleton<DeviceFlow.Polls>();
			services.AddMemoryCache();

			services.AddAntiforgery(options =>
			{
				options.Cookie.Name = "go_antiforgery";
				options.Cookie.SecurePolicy = settings.RequireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
				options.FormFieldName = "__go_consent_token";
			});

			openIddict.AddServer(options =>
			{
				options.SetAuthorizationEndpointUris("oauth/authorize")
					.SetTokenEndpointUris("oauth/token")
					.SetRevocationEndpointUris("oauth/revoke")
					.SetIntrospectionEndpointUris("oauth/introspect")
					.SetUserInfoEndpointUris("oauth/userinfo")
					.SetJsonWebKeySetEndpointUris("oauth/discovery/keys");

				if (!String.IsNullOrWhiteSpace(settings.Issuer))
				{
					options.SetIssuer(settings.Issuer);
				}

				options.AllowAuthorizationCodeFlow()
					.AllowRefreshTokenFlow()
					.RequireProofKeyForCodeExchange();

				DeviceFlow.Configure(options);

				options.RegisterScopes(RegisteredScopes.ToArray());
				options.RegisterAudiences(settings.Audience);

				options.SetAccessTokenLifetime(TimeSpan.FromMinutes(settings.AccessTokenMinutes))
					.SetIdentityTokenLifetime(TimeSpan.FromMinutes(settings.AccessTokenMinutes))
					.SetRefreshTokenLifetime(TimeSpan.FromDays(settings.RefreshTokenDays))
					.SetRefreshTokenReuseLeeway(TimeSpan.FromSeconds(settings.RefreshReuseLeewaySeconds));

				options.UseReferenceRefreshTokens();

				options.DisableAccessTokenEncryption();

				// a native client names the service on the page its loopback callback shows, so it reads the name here before sign-in
				options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler => handler.UseInlineHandler(context =>
				{
					context.Metadata[ServiceNameMetadata] = settings.ServiceName;
					return default;
				}));

				AddKeys(keys, options.AddEphemeralSigningKey, options.AddEphemeralEncryptionKey, c => options.AddSigningCertificate(c), c => options.AddEncryptionCertificate(c));

				var aspNetCore = options.UseAspNetCore()
					.EnableAuthorizationEndpointPassthrough()
					.EnableTokenEndpointPassthrough()
					.EnableUserInfoEndpointPassthrough()
					.EnableEndUserVerificationEndpointPassthrough()
					.EnableStatusCodePagesIntegration();

				if (!settings.RequireHttps)
				{
					aspNetCore.DisableTransportSecurityRequirement();
				}
			});

			List<UpstreamProviderSettings> providers = settings.EnabledProviders.ToList();
			if (settings.Hosts.Split || providers.Any(p => p.Kind != ProviderKind.Steam))
			{
				openIddict.AddClient(options =>
				{
					options.AllowAuthorizationCodeFlow();
					AddKeys(keys, options.AddEphemeralSigningKey, options.AddEphemeralEncryptionKey, c => options.AddSigningCertificate(c), c => options.AddEncryptionCertificate(c));

					var aspNetCore = options.UseAspNetCore().EnableRedirectionEndpointPassthrough();
					if (!settings.RequireHttps)
					{
						aspNetCore.DisableTransportSecurityRequirement();
					}

					options.UseSystemNetHttp();
					AddUpstreamRegistrations(options, providers, settings.Hosts.Split ? PortalSession.CallbackPath.TrimStart('/') : null);
					if (settings.Hosts.Split)
					{
						// the portal is a client of this service's own login host, as any website would be
						options.AddRegistration(new OpenIddictClientRegistration
						{
							ProviderName = PortalSession.Provider,
							Issuer = new Uri(settings.Issuer!, UriKind.Absolute),
							ClientId = PortalSession.ClientID,
							RedirectUri = new Uri(PortalSession.RedirectUri(settings.Hosts), UriKind.Absolute),
							Scopes = { Scopes.OpenId }
						});
					}
				});
			}

			AddSteamProviders(services.AddAuthentication(), providers);

			if (keys != null)
			{
				// registered after AddServer and AddClient, so it runs after OpenIddict sorts the keys
				var first = new CurrentCertificateFirst(keys.Signing[0].Thumbprint, keys.Encryption[0].Thumbprint);
				services.AddSingleton<IPostConfigureOptions<OpenIddictServerOptions>>(first);
				services.AddSingleton<IPostConfigureOptions<OpenIddictClientOptions>>(first);
			}
		}

		public static void AddUpstreamRegistrations(OpenIddictClientBuilder options, IEnumerable<UpstreamProviderSettings> providers, string? portalCallbackPath = null)
		{
			List<UpstreamProviderSettings> registered = providers.Where(p => p.Kind != ProviderKind.Steam).ToList();
			options.SetRedirectionEndpointUris(registered.Select(p => p.CallbackPath).Concat(portalCallbackPath == null ? [] : [portalCallbackPath]).ToArray());

			// a provider whose return URL is another host's comes back here through that host's redirect, which the built-in endpoint check would take for a mix-up
			if (registered.Any(p => p.RedirectUri != null))
			{
				options.RemoveEventHandler(OpenIddictClientHandlers.ValidateEndpointUri.Descriptor);
				options.AddEventHandler(RelayedEndpointUri.CreateDescriptor(new RelayedEndpointUri(registered)));
			}

			foreach (UpstreamProviderSettings provider in registered)
			{
				string[] email = provider.AutoLinkVerifiedEmail ? new[] { Scopes.Email } : Array.Empty<string>();
				switch (provider.Kind)
				{
					case ProviderKind.Discord:
						options.UseWebProviders().AddDiscord(discord => discord
							.SetProviderName(provider.Name)
							.SetProviderDisplayName(provider.DisplayName)
							.SetClientId(provider.ClientID)
							.SetClientSecret(provider.ClientSecret)
							.SetRedirectUri(provider.ReturnUri)
							.AddScopes(email.Prepend("identify").ToArray()));
						break;

					case ProviderKind.Google:
						options.UseWebProviders().AddGoogle(google => google
							.SetProviderName(provider.Name)
							.SetProviderDisplayName(provider.DisplayName)
							.SetClientId(provider.ClientID)
							.SetClientSecret(provider.ClientSecret)
							.SetRedirectUri(provider.ReturnUri)
							// openid only: no profile, so no real name (user, 2026-11-17)
							.AddScopes(email));
						break;

					case ProviderKind.GameReplays:
						options.AddRegistration(GameReplaysRegistration(provider));
						break;

					default:
						var registration = new OpenIddictClientRegistration
						{
							ProviderName = provider.Name,
							ProviderDisplayName = provider.DisplayName,
							Issuer = new Uri(provider.Issuer, UriKind.Absolute),
							ClientId = provider.ClientID,
							ClientSecret = String.IsNullOrEmpty(provider.ClientSecret) ? null : provider.ClientSecret,
							RedirectUri = new Uri(provider.ReturnUri, UriKind.RelativeOrAbsolute)
						};
						registration.Scopes.UnionWith(new[] { Scopes.Email, Scopes.Profile });
						options.AddRegistration(registration);
						break;
				}
			}
		}

		// GameReplays is a plain OAuth 2.0 server (no discovery, no ID token): token.php takes the client secret in the form, then resource.php gives the member
		private const string GameReplaysScope = "user_profile";

		private static OpenIddictClientRegistration GameReplaysRegistration(UpstreamProviderSettings provider)
		{
			var issuer = new Uri(provider.BaseUrl + "/", UriKind.Absolute);
			var configuration = new OpenIddictConfiguration
			{
				Issuer = issuer,
				AuthorizationEndpoint = new Uri(issuer, "authorize.php"),
				TokenEndpoint = new Uri(issuer, "token.php"),
				UserInfoEndpoint = new Uri(issuer, "resource.php")
			};
			configuration.GrantTypesSupported.Add(GrantTypes.AuthorizationCode);
			configuration.ResponseTypesSupported.Add(ResponseTypes.Code);
			configuration.ScopesSupported.Add(GameReplaysScope);
			configuration.TokenEndpointAuthMethodsSupported.Add(ClientAuthenticationMethods.ClientSecretPost);

			var registration = new OpenIddictClientRegistration
			{
				ProviderName = provider.Name,
				ProviderDisplayName = provider.DisplayName,
				Issuer = issuer,
				ClientId = provider.ClientID,
				ClientSecret = provider.ClientSecret,
				RedirectUri = new Uri(provider.ReturnUri, UriKind.RelativeOrAbsolute),
				Configuration = configuration
			};
			registration.Scopes.Add(GameReplaysScope);
			return registration;
		}

		public const string ServiceNameMetadata = "service_name";

		public static void AddSteamProviders(AuthenticationBuilder authentication, IEnumerable<UpstreamProviderSettings> providers)
		{
			foreach (UpstreamProviderSettings provider in providers.Where(p => p.Kind == ProviderKind.Steam))
			{
				authentication.AddSteam(provider.Name, provider.DisplayName, options =>
				{
					options.CallbackPath = provider.SteamHandlerPath;
					options.SignInScheme = IdentityConstants.ExternalScheme;
					options.ApplicationKey = provider.ApplicationKey;
					// no attribute exchange: the SteamID64 is all we keep, and email or real names must not arrive
					options.Attributes.Clear();
					options.BackchannelHttpHandler = new SteamClientHeaderHandler(new HttpClientHandler(), provider.Headers);
					options.Events.OnRemoteFailure = context => SteamRemoteFailure(context, provider);
				});
			}
		}

		// A reply Steam sends without its correlation cookie (a stale tab, the back button) ends on the sign-in failed page, not a 500
		internal static Task SteamRemoteFailure(RemoteFailureContext context, UpstreamProviderSettings provider)
		{
			context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("GenOnlineService.Identity.Steam")
				.LogInformation("Steam reply for {Provider} refused: {Error}", provider.Name, context.Failure?.Message);
			context.Response.Redirect("/" + provider.CallbackPath);
			context.HandleResponse();
			return Task.CompletedTask;
		}

		// The OpenID check and the Web API persona call both go through the backchannel, so every Steam request carries the headers
		internal sealed class SteamClientHeaderHandler(HttpMessageHandler inner, IReadOnlyDictionary<string, string> headers) : DelegatingHandler(inner)
		{
			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				foreach ((string name, string value) in headers)
				{
					request.Headers.Remove(name);
					request.Headers.TryAddWithoutValidation(name, value);
				}
				return base.SendAsync(request, cancellationToken);
			}
		}

		private sealed record OAuthKeys(X509Certificate2[] Signing, X509Certificate2[] Encryption);

		private static OAuthKeys? LoadKeys(AccountsSettings settings, bool development)
		{
			if (settings.EphemeralKeys && !development)
			{
				throw new InvalidOperationException("Accounts:ephemeral_keys is for Development only: every restart would sign everyone out. Configure Accounts:signing_certificates and Accounts:encryption_certificates.");
			}

			if (settings.SigningCertificates.Count == 0 || settings.EncryptionCertificates.Count == 0)
			{
				if (!settings.EphemeralKeys)
				{
					throw new InvalidOperationException("Accounts needs signing_certificates and encryption_certificates (a .pfx/.p12 file, a PEM file with its private key, or PEM text), or ephemeral_keys in Development.");
				}

				return null;
			}

			return new OAuthKeys(
				KeyStorage.LoadAll(settings.SigningCertificates, settings.CertificatePassword, "Accounts:signing_certificates"),
				KeyStorage.LoadAll(settings.EncryptionCertificates, settings.CertificatePassword, "Accounts:encryption_certificates"));
		}

		private static void AddKeys(OAuthKeys? keys, Func<object> ephemeralSigning, Func<object> ephemeralEncryption, Action<X509Certificate2> signing, Action<X509Certificate2> encryption)
		{
			if (keys == null)
			{
				ephemeralSigning();
				ephemeralEncryption();
				return;
			}

			// every listed certificate verifies or decrypts (signing keys are published), so the next key is known everywhere before it is used
			foreach (X509Certificate2 certificate in keys.Signing)
			{
				signing(certificate);
			}

			foreach (X509Certificate2 certificate in keys.Encryption)
			{
				encryption(certificate);
			}
		}

		// OpenIddict signs with the certificate that expires last; here the first configured one signs and encrypts, so rotation is an explicit step
		private sealed class CurrentCertificateFirst : IPostConfigureOptions<OpenIddictServerOptions>, IPostConfigureOptions<OpenIddictClientOptions>
		{
			private readonly string m_signing;
			private readonly string m_encryption;

			public CurrentCertificateFirst(string signing, string encryption)
			{
				m_signing = signing;
				m_encryption = encryption;
			}

			public void PostConfigure(string? name, OpenIddictServerOptions options)
			{
				MoveFirst(options.SigningCredentials, c => c.Key, m_signing);
				MoveFirst(options.EncryptionCredentials, c => c.Key, m_encryption);
			}

			public void PostConfigure(string? name, OpenIddictClientOptions options)
			{
				MoveFirst(options.SigningCredentials, c => c.Key, m_signing);
				MoveFirst(options.EncryptionCredentials, c => c.Key, m_encryption);
			}

			private static void MoveFirst<T>(List<T> credentials, Func<T, SecurityKey> key, string thumbprint)
			{
				int index = credentials.FindIndex(c => key(c) is X509SecurityKey x509 && String.Equals(x509.Certificate.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));
				if (index > 0)
				{
					T current = credentials[index];
					credentials.RemoveAt(index);
					credentials.Insert(0, current);
				}
			}
		}

		// Returns the configured client ids it left unregistered because an integration's app holds them, each also logged as a warning
		public static async Task<IReadOnlyList<string>> SeedClients(IServiceProvider services, AccountsSettings settings)
		{
			var heldByIntegrations = new List<string>();
			using IServiceScope scope = services.CreateScope();
			var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
			AuditRepository audit = scope.ServiceProvider.GetRequiredService<AuditRepository>();
			AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

			IEnumerable<OAuthClientSettings> clients = settings.Hosts.Split ? settings.Clients.Append(PortalSession.Client(settings.Hosts)) : settings.Clients;
			foreach (OAuthClientSettings client in clients)
			{
				if (await ClientStore.Exists(db, client.ClientID) || await manager.FindByClientIdAsync(client.ClientID) != null)
				{
					// taken before the id was reserved: the configured client is not registered until the integration's app goes
					if (await ClientStore.HeldByIntegration(db, client.ClientID))
					{
						heldByIntegrations.Add(client.ClientID);
						s_log.LogWarning("The configured client {ClientId} is not registered: an integration's app holds that id. Remove or rename the app with the clients command", client.ClientID);
					}
					continue;
				}

				List<string> scopes = DefaultScopes(client.Kind);
				string? error = ClientRegistry.Validate(client.ClientID, client.Kind, client.Game, false, scopes, client.RedirectUris)
					?? ClientRegistry.ValidateDetails(client.DisplayName, client.MinVersion);
				if (error != null)
				{
					throw new InvalidOperationException($"Accounts:clients entry {client.ClientID}: {error}");
				}

				await using var transaction = await db.Database.BeginTransactionAsync();
				await manager.CreateAsync(ClientRegistry.Descriptor(client.ClientID, client.DisplayName, false, true, true, client.RedirectUris, scopes));

				DateTime now = DateTime.UtcNow;
				var row = new Client { ClientID = client.ClientID, Kind = client.Kind, Game = client.Game, FirstParty = true, Enabled = true, MinVersion = client.MinVersion, CreatedAt = now, UpdatedAt = now };
				ClientStore.Add(db, row);
				await db.SaveChangesAsync();

				audit.AddAuditRow(db, new AuditLogEntry
				{
					CreatedAt = now,
					ActorKind = AuditActorKinds.Cli,
					Actor = "startup",
					Action = "client_add",
					TargetKind = AuditTargetKinds.Client,
					TargetID = row.ID,
					Source = "config_seed",
					Details = System.Text.Json.JsonSerializer.Serialize(new { client_id = client.ClientID, kind = client.Kind, game = client.Game, first_party = true, type = ClientTypes.Public, scopes })
				});
				await db.SaveChangesAsync();
				await transaction.CommitAsync();

				s_log.LogInformation("Seeded first-party client {ClientId}", client.ClientID);
			}

			await GrantDeviceFlow(manager, db);

			// the portal's return address follows Hosts:portal, whatever an earlier start registered; never of an integration's app that holds the id
			if (settings.Hosts.Split && !await ClientStore.HeldByIntegration(db, PortalSession.ClientID)
				&& await manager.FindByClientIdAsync(PortalSession.ClientID) is { } portal
				&& !(await manager.GetRedirectUrisAsync(portal)).SequenceEqual([PortalSession.RedirectUri(settings.Hosts)]))
			{
				OAuthClientSettings client = PortalSession.Client(settings.Hosts);
				await manager.UpdateAsync(portal, ClientRegistry.Descriptor(client.ClientID, client.DisplayName, false, true, true, client.RedirectUris, DefaultScopes(client.Kind)));
				s_log.LogInformation("The portal's return address is now {RedirectUri}", client.RedirectUris[0]);
			}

			await services.GetRequiredService<ClientRegistry>().Reload(db);
			return heldByIntegrations;
		}

		// Game clients registered without the device flow get its permissions, a disabled client stays without them as Descriptor leaves it
		private static async Task GrantDeviceFlow(IOpenIddictApplicationManager manager, AppDbContext db)
		{
			foreach (string clientID in DeviceFlow.Clients)
			{
				object? application = await manager.FindByClientIdAsync(clientID);
				if (application == null || !await ClientStore.IsEnabled(db, clientID))
				{
					continue;
				}

				var descriptor = new OpenIddictApplicationDescriptor();
				await manager.PopulateAsync(descriptor, application);
				if (DeviceFlow.Permissions.All(descriptor.Permissions.Contains))
				{
					continue;
				}

				descriptor.Permissions.UnionWith(DeviceFlow.Permissions);
				await manager.UpdateAsync(application, descriptor);
				s_log.LogInformation("Client {ClientId} may now use the device flow", clientID);
			}
		}

		public static List<string> DefaultScopes(string kind) => kind == ClientKinds.App
			? new List<string> { Scopes.OpenId, Scopes.Profile, Scopes.OfflineAccess }
			: new List<string> { Scopes.OpenId, Scopes.Profile, Scopes.OfflineAccess, AccountsSettings.GameScope };
	}
}
