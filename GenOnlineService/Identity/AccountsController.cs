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

using GenOnlineService.Rest;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Client.AspNetCore;
using OpenIddict.Server.AspNetCore;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace GenOnlineService.Identity
{
	// Not an [ApiController]: cookie sign-in must redirect to the sign-in page instead of answering 401
	[ApiExplorerSettings(IgnoreApi = true)]
	public sealed partial class AccountsController : ControllerBase
	{
		private static readonly ILogger s_log = AppLog.For(typeof(AccountsController));

		private readonly AccountsSettings m_settings;
		private readonly SessionRegistry m_sessions;
		private readonly SignInManager<User> m_signIn;
		private readonly UserManager<User> m_users;
		private readonly UpstreamAccounts m_upstream;
		private readonly PasswordAccounts m_passwords;
		private readonly Names.PlayerNames m_names;
		private readonly AgreementService m_agreements;
		private readonly IOpenIddictApplicationManager m_applications;
		private readonly IOpenIddictAuthorizationManager m_authorizations;
		private readonly AccountMail m_mail;
		private readonly AccountMailLimiter m_mailLimiter;
		private readonly AccountSocialLimiter m_socialLimiter;
		private readonly SignUpCaptcha m_captcha;
		private readonly SignUpLimiter m_signUpLimiter;
		private readonly SessionRevocation m_revocation;
		private readonly AccessControl m_access;
		private readonly IAntiforgery m_antiforgery;
		private readonly IDataProtectionProvider m_protection;
		private readonly IConfiguration m_configuration;
		private readonly IntegrationSelfService m_integrations;
		private readonly IntegrationMemberService m_integrationMembers;
		private readonly IntegrationAdminService m_integrationClients;
		private readonly SocialService m_social;
		private readonly ClanService m_clans;
		private readonly GroupService m_groups;
		private readonly EvasionCheck m_evasion;
		private readonly Rest.ReporterService m_reporters;
		// shortcut: for the clan, integration, appeal and report pages, whose actions are still static and take the factory
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;

		public AccountsController(AccountsSettings settings, SignInManager<User> signIn, UserManager<User> users, UpstreamAccounts upstream,
			PasswordAccounts passwords, Names.PlayerNames names, AgreementService agreements, IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations,
			AccountMail mail, AccountMailLimiter mailLimiter, AccountSocialLimiter socialLimiter, SignUpCaptcha captcha, SignUpLimiter signUpLimiter, SessionRegistry sessions,
			SessionRevocation revocation, AccessControl access, IAntiforgery antiforgery, IDataProtectionProvider protection, IConfiguration configuration,
			IntegrationSelfService integrations, IntegrationMemberService integrationMembers, IntegrationAdminService integrationClients, SocialService social, ClanService clans, GroupService groups, EvasionCheck evasion, Rest.ReporterService reporters, IDbContextFactory<AppDbContext> dbFactory)
		{
			m_evasion = evasion;
			m_reporters = reporters;
			m_settings = settings;
			m_sessions = sessions;
			m_signIn = signIn;
			m_users = users;
			m_upstream = upstream;
			m_passwords = passwords;
			m_names = names;
			m_agreements = agreements;
			m_applications = applications;
			m_authorizations = authorizations;
			m_mail = mail;
			m_mailLimiter = mailLimiter;
			m_socialLimiter = socialLimiter;
			m_captcha = captcha;
			m_signUpLimiter = signUpLimiter;
			m_revocation = revocation;
			m_access = access;
			m_antiforgery = antiforgery;
			m_protection = protection;
			m_configuration = configuration;
			m_integrations = integrations;
			m_integrationMembers = integrationMembers;
			m_integrationClients = integrationClients;
			m_social = social;
			m_clans = clans;
			m_groups = groups;
			m_dbFactory = dbFactory;
		}

		// no return address, or a foreign one: nothing serves /
		private string SafeReturnUrl(string? returnUrl) => !String.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : AccountPath;

		private ContentResult Page(int status, string title, string body, string? description = null, string? icon = null, int? step = null, string? below = null, string? heading = null)
		{
			return new ContentResult
			{
				StatusCode = status,
				ContentType = "text/html; charset=utf-8",
				Content = PortalLook.Document(title, body, description, Language, Site, icon, step, below, heading)
			};
		}

		private PortalSite Site => new(m_settings.CoverImages, m_settings.Agreements.TermsDocument.Url, m_settings.Agreements.PrivacyUrl, m_settings.Agreements.RulesDocument.Url);

		// There is no help page yet, and a blocked account cannot sign in to the appeal page, so neither is linked.
		private ContentResult DeadEnd(int status, string titleKey, string reasonKey, string icon = "circle-alert", string back = "/users/sign_in", string backKey = "BackToSignIn")
			=> Page(status, T(titleKey), PortalLook.Way(back, T(backKey)), T(reasonKey), icon);

		private CultureInfo? m_culture;

		private CultureInfo Culture => m_culture ??= AccountsText.CultureOf(Request);

		private string T(string key) => AccountsText.Get(key, Culture);

		private string T(string key, params object[] values) => AccountsText.Format(key, Culture, values);

		private string P(string key) => $"<p>{WebUtility.HtmlEncode(T(key))}</p>";

		private PortalLanguage Language => new(Culture, LanguageReturnUrl());

		private string LanguageReturnUrl()
		{
			string path = Request.Path.Value ?? AccountPath;
			if (HttpMethods.IsGet(Request.Method))
			{
				return path + Request.QueryString;
			}
			if (path == "/oauth/authorize")
			{
				return AuthorizeAgain();
			}
			if (path.StartsWith(FriendsPath + "/", StringComparison.Ordinal))
			{
				return FriendsPath;
			}
			if (path.StartsWith(BlockedPath + "/", StringComparison.Ordinal))
			{
				return BlockedPath;
			}
			if (path.StartsWith(ClanPath + "/", StringComparison.Ordinal))
			{
				return ClanPath;
			}
			if (path.StartsWith("/users/auth/", StringComparison.Ordinal) || path == "/users/sign_out" || path == PortalSession.SignOutPath)
			{
				return "/users/sign_in";
			}
			if (path == ResetRequestAction)
			{
				return ResetRequestPath;
			}
			if (path == AccountMail.ResetPasswordEditPath)
			{
				string token = Request.HasFormContentType ? Request.Form[ResetTokenField].ToString() : String.Empty;
				return $"{path}?{ResetTokenField}={Uri.EscapeDataString(token)}";
			}
			string back = path switch
			{
				"/profile/two_factor_auth/disable" => "/profile/two_factor_auth",
				AccountMail.ConfirmationPath => ConfirmationPendingPath,
				_ => path
			};
			string? returnUrl = Request.HasFormContentType ? Request.Form[ReturnUrlField].ToString() : null;
			return String.IsNullOrEmpty(returnUrl) ? back : $"{back}?{ReturnUrlField}={Uri.EscapeDataString(returnUrl)}";
		}

		// A plain link may set it: the cookie is no secret and changes only words.
		[HttpGet("~" + PortalLook.LanguagePath)]
		public IActionResult SetLanguage([FromQuery] string? culture, [FromQuery(Name = ReturnUrlField)] string? returnUrl)
		{
			CultureInfo? chosen = AccountsText.Supported.FirstOrDefault(c => String.Equals(c.Name, culture, StringComparison.OrdinalIgnoreCase));
			if (chosen != null)
			{
				Response.Cookies.Append(AccountsText.CookieName, AccountsText.CookieValue(chosen), new CookieOptions
				{
					Expires = DateTimeOffset.UtcNow.AddYears(1),
					HttpOnly = true,
					IsEssential = true,
					SameSite = SameSiteMode.Lax,
					Secure = m_settings.RequireHttps || Request.IsHttps,
					Path = "/"
				});
			}
			return LocalRedirect(SafeReturnUrl(returnUrl));
		}

		private const string ReturnUrlField = "ReturnUrl";
		private const string HoneypotField = "website";

		private static string Hidden(string name, string? value) => $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(name)}\" value=\"{WebUtility.HtmlEncode(value)}\">";

		// Never inside another site's frame, never cached.
		private string FormStart(string action, string returnUrl) => PostForm(action, "gp-form") + Hidden(ReturnUrlField, returnUrl);

		private string PostForm(string action, string css)
		{
			AntiforgeryTokenSet tokens = m_antiforgery.GetAndStoreTokens(HttpContext);
			Response.Headers["X-Frame-Options"] = "DENY";
			Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
			Response.Headers.CacheControl = "no-store";
			return $"<form method=\"post\" action=\"{WebUtility.HtmlEncode(action)}\" class=\"{WebUtility.HtmlEncode(css)}\">{Hidden(tokens.FormFieldName!, tokens.RequestToken)}";
		}

		private Task<bool> ValidForm() => m_antiforgery.IsRequestValidAsync(HttpContext);

		private ContentResult Expired() => DeadEnd(400, "Expired.Title", "Expired.Body", "clock");

		private static string Message(string? message) => message == null ? String.Empty : PortalLook.Alert(message);

		[HttpGet("~/users/sign_in")]
		public IActionResult SignInPage([FromQuery(Name = ReturnUrlField)] string? returnUrl) => SignInForm(200, SafeReturnUrl(returnUrl), null, null);

		private IActionResult SignInForm(int status, string target, string? email, string? message)
		{
			List<UpstreamProviderSettings> providers = m_settings.EnabledProviders.ToList();
			bool passwords = m_settings.Password.Enabled;
			bool passkeys = m_settings.On();

			UpstreamProviderSettings? only = passwords ? null : providers.FirstOrDefault(p => p.OnlyProvider);
			if (only != null)
			{
				return Redirect($"/users/auth/{Uri.EscapeDataString(only.Name)}?returnUrl={Uri.EscapeDataString(target)}");
			}

			if (providers.Count == 0 && !passwords && !passkeys)
			{
				return DeadEnd(503, "SignIn.Unavailable.Title", "SignIn.Unavailable.Body", "construction");
			}

			var body = new System.Text.StringBuilder(Message(message));
			if (passkeys)
			{
				bool others = passwords || providers.Count > 0;
				body.Append(PasskeySignInForm(target, others));
				if (others)
				{
					body.Append(PortalLook.Separator(T("SignIn.Or")));
				}
			}
			body.Append(PortalLook.Providers(providers.Select(p =>
				($"/users/auth/{Uri.EscapeDataString(p.Name)}?returnUrl={Uri.EscapeDataString(target)}", p.Name, p.DisplayName)), Culture));
			if (passwords)
			{
				// stays open after a refused attempt so the typed address and message show
				bool collapsed = providers.Count > 0;
				if (collapsed)
				{
					body.Append(PortalLook.Separator(T("SignIn.Or")));
					body.Append(CultureInfo.InvariantCulture, $"<details class=\"gp-email\"{(email != null || message != null ? " open" : String.Empty)}><summary class=\"gp-email-toggle\">")
						.Append($"<span class=\"gp-email-show\">{PortalLook.Icon("mail")}{WebUtility.HtmlEncode(T("SignIn.WithEmail"))}</span>")
						.Append($"<span class=\"gp-email-hide\">{WebUtility.HtmlEncode(T("SignIn.OtherWay"))}</span></summary>");
				}
				body.Append(FormStart("/users/sign_in", target));
				body.Append(PortalLook.Field("email", T("Field.Email"), "type=\"email\" name=\"email\" autocomplete=\"username\" required", email ?? String.Empty));
				// self-service reset needs mail; without it an operator resets (users password-reset)
				string? forgot = m_mail.Enabled ? $"<a href=\"{ResetRequestPath}\">{WebUtility.HtmlEncode(T("SignIn.Forgot"))}</a>" : null;
				body.Append(PortalLook.Field("password", T("Field.Password"), "type=\"password\" name=\"password\" autocomplete=\"current-password\" required", aside: forgot));
				body.Append(BrowserFingerprints.FieldMarkup());
				body.Append(PortalLook.Submit(T("SignIn.Submit"))).Append("</form>");
				if (collapsed)
				{
					body.Append("</details>");
				}
			}
			string? register = m_settings.SignUpOpen()
				? PortalLook.Link($"/users/sign_up?{ReturnUrlField}={Uri.EscapeDataString(target)}", T("SignIn.SignUpLink"), T("SignIn.NoAccount")) : null;
			// once for the whole page: fills the password form's field and leaves the cookie a provider or passkey sign-in reads
			body.Append(BrowserFingerprints.Scripts());
			return Page(status, T("SignIn.Title"), body.ToString(), below: register, heading: T("SignIn.Heading"));
		}

		// The page's visitor id, from the form when it posted one, else the loader's cookie
		private Task RecordBrowserFingerprint(User user, string? field) => m_passwords.RecordBrowserFingerprint(user, BrowserFingerprints.FromRequest(Request, field));

		[HttpPost("~/users/sign_in")]
		public async Task<IActionResult> SignInWithPassword([FromForm] string? email, [FromForm] string? password, [FromForm(Name = ReturnUrlField)] string? returnUrl,
			[FromForm(Name = BrowserFingerprints.Field)] string? visitorId)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			PasswordAccountResult result = await m_passwords.SignIn(email, password);
			AppMetrics.RecordAuthentication("password", "password", result.Error ?? "success");

			if (result.Error == null)
			{
				await m_passwords.RecordSignIn(result.User!);
				await RecordBrowserFingerprint(result.User!, visitorId);
				await m_evasion.CheckAsync(result.User!.ID);
				RaiseSignIn(result.User!.ID, PasswordAccounts.PasswordMethod);
				await m_signIn.SignInAsync(result.User!, isPersistent: false, authenticationMethod: PasswordAccounts.PasswordMethod);
				return LocalRedirect(target);
			}

			if (result.Error == PasswordAccounts.ErrorTwoFactorRequired)
			{
				await RecordBrowserFingerprint(result.User!, visitorId);
				await m_evasion.CheckAsync(result.User!.ID);
				// the right password only earns the code page: the same short-lived cookie as Identity's own two-factor sign-in (Name claim is the user id)
				var pending = new ClaimsIdentity(IdentityConstants.TwoFactorUserIdScheme);
				pending.AddClaim(new Claim(ClaimTypes.Name, result.User!.ID.ToString(CultureInfo.InvariantCulture)));
				await HttpContext.SignInAsync(IdentityConstants.TwoFactorUserIdScheme, new ClaimsPrincipal(pending));
				return LocalRedirect($"/users/two_factor?{ReturnUrlField}={Uri.EscapeDataString(target)}");
			}

			return result.Error switch
			{
				PasswordAccounts.ErrorBlocked => DeadEnd(403, "Refused.Title", "Refused.Blocked", "gavel"),
				PasswordAccounts.ErrorDeactivated => DeadEnd(403, "Refused.Title", "Refused.Deactivated", "user-x"),
				_ => SignInForm(401, target, email, T("SignIn.WrongCredentials"))
			};
		}

		private const string CodeField = "code";
		private const string RecoveryCodeField = "recovery_code";

		[HttpGet("~/users/two_factor")]
		public async Task<IActionResult> TwoFactorPage([FromQuery(Name = ReturnUrlField)] string? returnUrl, [FromQuery] string? recovery)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			string target = SafeReturnUrl(returnUrl);
			if (await m_signIn.GetTwoFactorAuthenticationUserAsync() == null)
			{
				return LocalRedirect($"/users/sign_in?{ReturnUrlField}={Uri.EscapeDataString(target)}");
			}
			return TwoFactorForm(200, target, null, recovery == "1");
		}

		// both post to one address, which takes whichever field is filled
		private ContentResult TwoFactorForm(int status, string target, string? message, bool recoveryMode)
		{
			var body = new System.Text.StringBuilder(Message(message));
			body.Append(FormStart("/users/two_factor", target));
			if (recoveryMode)
			{
				body.Append(PortalLook.Field("recovery_code", T("TwoFactor.RecoveryLabel"), $"type=\"text\" name=\"{RecoveryCodeField}\" autocomplete=\"off\" autocapitalize=\"none\" spellcheck=\"false\" required", hint: WebUtility.HtmlEncode(T("TwoFactor.RecoveryHint")), large: true));
			}
			else
			{
				body.Append(PortalLook.Field("code", T("TwoFactor.CodeLabel"), $"type=\"text\" name=\"{CodeField}\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"7\" required", hint: WebUtility.HtmlEncode(T("TwoFactor.CodeHint")), code: true));
			}
			body.Append(PortalLook.Submit(T("SignIn.Submit"), large: true)).Append("</form>");
			string switchTo = recoveryMode
				? PortalLook.Muted($"<a href=\"/users/two_factor?{ReturnUrlField}={Uri.EscapeDataString(target)}\">{WebUtility.HtmlEncode(T("TwoFactor.UseApp"))}</a>")
				: PortalLook.Muted($"{WebUtility.HtmlEncode(T("TwoFactor.NoApp"))} <a href=\"/users/two_factor?{ReturnUrlField}={Uri.EscapeDataString(target)}&amp;recovery=1\">{WebUtility.HtmlEncode(T("TwoFactor.UseRecovery"))}</a>");
			body.Append(PortalLook.WayOn("/users/sign_in", T("BackToSignIn"), switchTo));
			return Page(status, T("TwoFactor.Title"), body.ToString(), T("TwoFactor.Description"), icon: "smartphone");
		}

		[HttpPost("~/users/two_factor")]
		public async Task<IActionResult> TwoFactor([FromForm(Name = CodeField)] string? code, [FromForm(Name = RecoveryCodeField)] string? recoveryCode,
			[FromForm(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			User? pending = await m_signIn.GetTwoFactorAuthenticationUserAsync();
			if (pending == null)
			{
				return LocalRedirect($"/users/sign_in?{ReturnUrlField}={Uri.EscapeDataString(target)}");
			}

			// Identity counts a wrong authenticator code toward the lockout and refuses while locked; its recovery code sign-in does neither, so that is done here.
			string authenticator = (code ?? String.Empty).Replace(" ", String.Empty);
			string recovery = (recoveryCode ?? String.Empty).Trim();
			Microsoft.AspNetCore.Identity.SignInResult result;
			if (authenticator.Length > 0)
			{
				result = await m_signIn.TwoFactorAuthenticatorSignInAsync(authenticator, isPersistent: false, rememberClient: false);
			}
			else if (await m_users.IsLockedOutAsync(pending))
			{
				result = Microsoft.AspNetCore.Identity.SignInResult.LockedOut;
			}
			else
			{
				result = recovery.Length > 0 ? await m_signIn.TwoFactorRecoveryCodeSignInAsync(recovery) : Microsoft.AspNetCore.Identity.SignInResult.Failed;
				if (result.Succeeded)
				{
					await m_users.ResetAccessFailedCountAsync(pending);
				}
				else
				{
					await m_users.AccessFailedAsync(pending);
				}
			}
			AppMetrics.RecordAuthentication("password_two_factor", "password", result.Succeeded ? "success" : result.IsLockedOut ? "locked_out" : "failed");
			if (result.Succeeded)
			{
				await m_passwords.RecordSignIn(pending);
				RaiseSignIn(pending.ID, PasswordAccounts.PasswordMethod);
			}

			return result.Succeeded ? LocalRedirect(target) : TwoFactorForm(401, target, T("TwoFactor.WrongCode"), recoveryCode != null);
		}

		private async Task<User?> CookieUser()
		{
			AuthenticateResult cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
			return cookie.Succeeded ? await m_users.GetUserAsync(cookie.Principal!) : null;
		}

		private IActionResult SignInFirst(string target)
			=> Challenge(new AuthenticationProperties { RedirectUri = $"{Request.PathBase}{Request.Path}?{ReturnUrlField}={Uri.EscapeDataString(target)}" }, IdentityConstants.ApplicationScheme);

		private const string TotpIssuer = "Generals Online";

		[HttpGet("~/profile/two_factor_auth")]
		public async Task<IActionResult> TwoFactorSetupPage([FromQuery(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			string target = SafeReturnUrl(returnUrl);
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInFirst(target);
			}
			if (!await m_users.HasPasswordAsync(user))
			{
				return DeadEnd(403, "TwoFactor.Title", "TwoFactor.PasswordOnly", "shield-alert", AccountPath, "Account.Back");
			}

			if (user.TwoFactorEnabled)
			{
				var manage = new System.Text.StringBuilder();
				manage.Append(FormStart("/profile/two_factor_auth/disable", target));
				manage.Append(PortalLook.Field("code", T("TwoFactor.CodeLabel"), $"type=\"text\" name=\"{CodeField}\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"7\" required", code: true));
				manage.Append(PortalLook.Submit(T("TwoFactor.TurnOff"), outline: true, large: true)).Append("</form>");
				manage.Append(PortalLook.WayOn(AccountPath, T("Account.Back")));
				return Page(200, T("TwoFactor.Title"), manage.ToString(), T("TwoFactor.IsOn"), icon: "shield-check");
			}

			return await TwoFactorSetupForm(200, user, target, null);
		}

		private async Task<ContentResult> TwoFactorSetupForm(int status, User user, string target, string? message)
		{
			string? key = await m_users.GetAuthenticatorKeyAsync(user);
			if (String.IsNullOrEmpty(key))
			{
				await m_users.ResetAuthenticatorKeyAsync(user);
				key = await m_users.GetAuthenticatorKeyAsync(user);
			}

			string label = Uri.EscapeDataString($"{TotpIssuer}:{Database.DisplayNames.Format(user.Username, user.NameTag)}");
			string uri = $"otpauth://totp/{label}?secret={key}&issuer={Uri.EscapeDataString(TotpIssuer)}&digits=6";
			string grouped = String.Join(' ', Enumerable.Range(0, (key!.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4))));

			var body = new System.Text.StringBuilder(Message(message));
			body.Append(PortalLook.Text(WebUtility.HtmlEncode(T("TwoFactor.Setup.Intro"))));
			// white on black even in the dark theme
			body.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-qr-card\" dir=\"ltr\">{QrCode.Svg(uri, T("TwoFactor.Setup.QrLabel"))}</div>");
			body.Append(PortalLook.Text(WebUtility.HtmlEncode(T("TwoFactor.Setup.Scan"))));
			body.Append(CultureInfo.InvariantCulture, $"<p class=\"gp-copy gp-break\" dir=\"ltr\"><a href=\"{WebUtility.HtmlEncode(uri)}\">{WebUtility.HtmlEncode(uri)}</a></p>");
			// the key stays left to right inside any language's sentence
			string keyCode = $"<code dir=\"ltr\" class=\"gp-key\">{WebUtility.HtmlEncode(grouped)}</code>";
			body.Append(PortalLook.Text(String.Format(Culture, WebUtility.HtmlEncode(T("TwoFactor.Setup.Key")), keyCode)));
			body.Append(FormStart("/profile/two_factor_auth", target));
			body.Append(PortalLook.Field("code", T("Field.Code"), $"type=\"text\" name=\"{CodeField}\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"7\" required", code: true));
			body.Append(PortalLook.Submit(T("TwoFactor.TurnOn"), large: true)).Append("</form>");
			body.Append(PortalLook.WayOn(AccountPath, T("Account.Back")));
			return Page(status, T("TwoFactor.Setup.Title"), body.ToString(), icon: "smartphone");
		}

		[HttpPost("~/profile/two_factor_auth")]
		public async Task<IActionResult> TwoFactorSetup([FromForm(Name = CodeField)] string? code, [FromForm(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInFirst(target);
			}
			if (user.TwoFactorEnabled || !await m_users.HasPasswordAsync(user))
			{
				return LocalRedirect($"/profile/two_factor_auth?{ReturnUrlField}={Uri.EscapeDataString(target)}");
			}

			string token = (code ?? String.Empty).Replace(" ", String.Empty);
			if (!await m_users.VerifyTwoFactorTokenAsync(user, m_users.Options.Tokens.AuthenticatorTokenProvider, token))
			{
				return await TwoFactorSetupForm(400, user, target, T("TwoFactor.WrongCode"));
			}

			await m_users.SetTwoFactorEnabledAsync(user, true);
			IEnumerable<string> codes = await m_users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) ?? Array.Empty<string>();
			// the security stamp changed; keep this browser signed in
			await m_signIn.RefreshSignInAsync(user);

			string list = String.Concat(codes.Select(c => $"<li><code>{WebUtility.HtmlEncode(c)}</code></li>"));
			Response.Headers.CacheControl = "no-store";
			return Page(200, T("TwoFactor.OnTitle"),
				PortalLook.Text(WebUtility.HtmlEncode(T("TwoFactor.RecoveryCodes")))
				+ $"<ul dir=\"ltr\" class=\"gp-codes\">{list}</ul>"
				+ PortalLook.LinkButton(target, T("Continue"), outline: false, icon: "arrow-right", large: true), icon: "key-round");
		}

		[HttpPost("~/profile/two_factor_auth/disable")]
		public async Task<IActionResult> TwoFactorDisable([FromForm(Name = CodeField)] string? code, [FromForm(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.Password.Enabled)
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInFirst(target);
			}
			if (!user.TwoFactorEnabled)
			{
				return LocalRedirect($"/profile/two_factor_auth?{ReturnUrlField}={Uri.EscapeDataString(target)}");
			}
			if (await m_passwords.NeedsTwoFactor(user.ID))
			{
				return DeadEnd(403, "TwoFactor.Title", "TwoFactor.StaffKeeps", "shield-alert", AccountPath, "Account.Back");
			}

			string token = (code ?? String.Empty).Replace(" ", String.Empty);
			if (!await m_users.VerifyTwoFactorTokenAsync(user, m_users.Options.Tokens.AuthenticatorTokenProvider, token))
			{
				return Page(400, T("TwoFactor.Title"), PortalLook.Alert(T("TwoFactor.WrongCode")) + PortalLook.WayOn("/profile/two_factor_auth", T("Account.Back")), icon: "shield-alert");
			}

			await m_users.SetTwoFactorEnabledAsync(user, false);
			await m_users.ResetAuthenticatorKeyAsync(user);
			await m_users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
			await m_signIn.RefreshSignInAsync(user);
			return Page(200, T("TwoFactor.OffTitle"), PortalLook.LinkButton(target, T("Continue"), outline: false, icon: "arrow-right", large: true), icon: "shield-off");
		}

		[HttpGet("~/users/sign_up")]
		public IActionResult SignUpPage([FromQuery(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.SignUpOpen())
			{
				return NotFound();
			}
			return SignUpForm(200, SafeReturnUrl(returnUrl), null, null, null, false);
		}

		private ContentResult SignUpForm(int status, string target, string? displayName, string? email, string? message, bool agreed)
		{
			var body = new System.Text.StringBuilder(Message(message));
			bool withPassword = m_settings.PasswordSignUpOpen();
			body.Append(FormStart("/users/sign_up", target));
			body.Append(PortalLook.Field("display_name", T("Field.PlayerName"), "type=\"text\" name=\"display_name\" autocomplete=\"nickname\" required", displayName ?? String.Empty));
			if (withPassword)
			{
				body.Append(PortalLook.Field("email", T("Field.Email"), "type=\"email\" name=\"email\" autocomplete=\"email\" required", email ?? String.Empty));
				body.Append(PortalLook.Field("password", T("Field.Password"), $"type=\"password\" name=\"password\" autocomplete=\"new-password\" minlength=\"{m_settings.Password.MinLength}\" maxlength=\"{PasswordSignInSettings.MaximumLength}\" required"));
			}
			if (m_settings.Password.Honeypot)
			{
				// honeypot, off the start edge so a right-to-left page gets no scroll width
				body.Append($"<p style=\"position:absolute;inset-inline-start:-10000px\" aria-hidden=\"true\"><label>Website <input type=\"text\" name=\"{HoneypotField}\" tabindex=\"-1\" autocomplete=\"off\"></label></p>");
			}
			body.Append(SignUpAgreement(agreed, message != null && !agreed && message == T("SignUp.Agree.Required")));
			if (m_captcha.Enabled)
			{
				body.Append(m_captcha.Widget());
				Response.Headers["Content-Security-Policy"] = SignUpCaptcha.ContentSecurityPolicy;
			}
			body.Append(BrowserFingerprints.Markup());
			body.Append(SignUpSubmit(withPassword)).Append("</form>");
			body.Append(PortalLook.Link($"/users/sign_in?{ReturnUrlField}={Uri.EscapeDataString(target)}", T("SignIn.Title"), T("SignUp.HaveAccount")));
			return Page(status, T("SignUp.Title"), body.ToString(), T(withPassword ? "SignUp.Description" : "SignUp.Passkey.Description"));
		}

		private string SignUpAgreement(bool ticked, bool invalid)
		{
			AgreementDocument? rules = AgreementSettings.RulesDocument.Required ? AgreementSettings.RulesDocument : null;
			AgreementDocument? terms = AgreementSettings.TermsDocument.Required ? AgreementSettings.TermsDocument : null;
			if (rules == null && terms == null)
			{
				return String.Empty;
			}

			const string RulesToken = "{rules}";
			const string TermsToken = "{terms}";
			string key = rules != null && terms != null ? "SignUp.Agree.Both" : rules != null ? "SignUp.Agree.Rules" : "SignUp.Agree.Terms";
			string sentence = WebUtility.HtmlEncode(T(key, RulesToken, TermsToken))
				.Replace(RulesToken, rules == null ? String.Empty : ExternalLink(rules.Url!, T("SignUp.Agree.RulesName")), StringComparison.Ordinal)
				.Replace(TermsToken, terms == null ? String.Empty : ExternalLink(terms.Url!, T("Agreements.TermsLink")), StringComparison.Ordinal);

			var body = new System.Text.StringBuilder();
			body.Append(PortalLook.Text(sentence));
			if (AgreementSettings.PrivacyUrl != null)
			{
				body.Append(PortalLook.Muted(ExternalLink(AgreementSettings.PrivacyUrl, T("Agreements.PrivacyLink"))));
			}
			string state = (ticked ? " checked" : String.Empty) + (invalid ? " aria-invalid=\"true\"" : String.Empty);
			body.Append(CultureInfo.InvariantCulture, $"<label class=\"gp-check\"><input type=\"checkbox\" name=\"{AgreementTermsField}\" value=\"1\" required{state}><span class=\"gp-check-text\"><strong>{WebUtility.HtmlEncode(T("SignUp.Agree.Tick"))}</strong></span></label>");
			return body.ToString();
		}

		[HttpPost("~/users/sign_up")]
		public async Task<IActionResult> SignUp([FromForm(Name = "display_name")] string? displayName, [FromForm] string? email, [FromForm] string? password,
			[FromForm(Name = HoneypotField)] string? honeypot, [FromForm(Name = ReturnUrlField)] string? returnUrl,
			[FromForm(Name = AgreementTermsField)] string? agreeTerms, [FromForm(Name = SignUpCaptcha.TokenField)] string? captchaToken,
			[FromForm(Name = BrowserFingerprints.Field)] string? visitorId)
		{
			if (!m_settings.SignUpOpen())
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}
			string? clientAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
			if (!m_signUpLimiter.TryAcquire(clientAddress))
			{
				Response.Headers.RetryAfter = "3600";
				return DeadEnd(429, "SignUp.RateLimited.Title", "SignUp.RateLimited.Body", "clock");
			}

			string target = SafeReturnUrl(returnUrl);
			bool agreed = !String.IsNullOrEmpty(agreeTerms);
			if (!await m_captcha.Verify(captchaToken, clientAddress))
			{
				return SignUpForm(400, target, displayName, email, T("SignUp.CaptchaFailed"), agreed);
			}
			if (PasskeySignUpRequested())
			{
				return await SignUpWithPasskey(displayName, honeypot, target, agreeTerms, visitorId);
			}
			if (AgreementSettings.Any && !agreed)
			{
				return SignUpForm(400, target, displayName, email, T("SignUp.Agree.Required"), false);
			}
			PasswordAccountResult result = await m_passwords.SignUp(displayName, email, password, honeypot);
			AppMetrics.RecordAuthentication("password_sign_up", "password", result.Error ?? "success");

			if (result.Error != null)
			{
				string message = result.Error switch
				{
					PasswordAccounts.ErrorInvalidEmail => T("SignUp.InvalidEmail"),
					PasswordAccounts.ErrorEmailDenied => T("SignUp.EmailDenied"),
					PasswordAccounts.ErrorEmailTaken => T("SignUp.EmailTaken"),
					PasswordAccounts.ErrorNameInvalid => T("Name.Invalid"),
					PasswordAccounts.ErrorNameLength => T("Name.Length", Realtime.RealtimeHub.NameMinLength, Realtime.RealtimeHub.NameMaxLength),
					PasswordAccounts.ErrorNameReserved => T("Name.Reserved"),
					PasswordAccounts.ErrorPasswordTooShort => T("SignUp.PasswordTooShort", m_settings.Password.MinLength),
					PasswordAccounts.ErrorPasswordTooLong => T("SignUp.PasswordTooLong", PasswordSignInSettings.MaximumLength),
					_ => T("SignUp.Failed")
				};
				return SignUpForm(400, target, displayName, email, message, agreed);
			}

			if (m_mail.Enabled)
			{
				await m_mail.SendConfirmation(result.User!, Culture);
			}

			await AcceptRequiredAgreements(result.User!.ID);
			await m_passwords.RecordSignIn(result.User!);
			await RecordBrowserFingerprint(result.User!, visitorId);
			await m_evasion.CheckAsync(result.User!.ID);
			RaiseSignIn(result.User!.ID, PasswordAccounts.PasswordMethod);
			await m_signIn.SignInAsync(result.User!, isPersistent: false, authenticationMethod: "password");
			return LocalRedirect(target);
		}

		private static string WelcomeUrl(string target) => $"{NameSuggestion.PagePath}?{ReturnUrlField}={Uri.EscapeDataString(target)}";

		[HttpGet("~/users/sign_up/welcome")]
		public async Task<IActionResult> WelcomePage([FromQuery(Name = ReturnUrlField)] string? returnUrl)
		{
			string target = SafeReturnUrl(returnUrl);
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInFirst(target);
			}
			if (user.NameRequiredAt == null)
			{
				return LocalRedirect(target);
			}
			return await WelcomeForm(200, target, NameSuggestion.Read(HttpContext, user.ID), null, user);
		}

		private async Task<ContentResult> WelcomeForm(int status, string target, string? displayName, string? message, User user)
		{
			int nameTag = user.NameTag;
			string? tag = nameTag > 0 ? "#" + Database.DisplayNames.FormatTag(nameTag) : null;
			var body = new System.Text.StringBuilder(Message(await NameResetNotice(user.ID))).Append(Message(message));
			if (Database.DisplayNames.CanKeepImportedName(user))
			{
				body.Append(FormStart(NameSuggestion.PagePath, target));
				string fullName = Database.DisplayNames.Format(user.Username, user.NameTag);
				body.Append("<p>").Append(WebUtility.HtmlEncode(T("Welcome.ImportedName", fullName))).Append("</p>");
				body.Append("<input type=\"hidden\" name=\"keep_imported_name\" value=\"true\">");
				body.Append(PortalLook.Actions(null, PortalLook.Submit(T("Welcome.KeepImportedName"), large: true))).Append("</form>");
			}
			body.Append(FormStart(NameSuggestion.PagePath, target));
			body.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-pane\">{PortalLook.Field("display_name", T("Field.PlayerName"), $"type=\"text\" name=\"display_name\" autocomplete=\"nickname\" minlength=\"{Realtime.RealtimeHub.NameMinLength}\" maxlength=\"{Realtime.RealtimeHub.NameMaxLength}\" required", displayName, suffix: tag, suffixLabel: tag == null ? null : T("Name.TagLabel", tag), hint: WebUtility.HtmlEncode((String.IsNullOrEmpty(displayName) || tag == null ? String.Empty : T("Name.Seen", displayName + tag) + " ") + T("Name.Range", Realtime.RealtimeHub.NameMinLength, Realtime.RealtimeHub.NameMaxLength)), large: true)}</div>");
			body.Append(PortalLook.Actions(null, PortalLook.Submit(T("Continue"), large: true))).Append("</form>");
			return Page(status, T("Welcome.Title"), body.ToString(), T("Welcome.Description"), step: 1);
		}

		// A player whose name staff reset learns why before choosing a new one, a new account has no reset to explain
		private async Task<string?> NameResetNotice(Int64 userID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			AuditLogEntry? reset = await Database.Moderation.NameResetEntry(db, userID);
			if (reset == null)
			{
				return null;
			}
			return String.IsNullOrEmpty(reset.Reason) ? T("Welcome.NameReset") : T("Welcome.NameResetReason", reset.Reason);
		}

		[HttpPost("~/users/sign_up/welcome")]
		public async Task<IActionResult> Welcome([FromForm(Name = "display_name")] string? displayName, [FromForm(Name = ReturnUrlField)] string? returnUrl, [FromForm(Name = "keep_imported_name")] bool keepImportedName = false)
		{
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInFirst(target);
			}
			if (user.NameRequiredAt == null)
			{
				return LocalRedirect(target);
			}

			Result<Empty> chosen = keepImportedName
				? await m_names.KeepImportedNameAsync(user.ID)
				: await m_names.ChooseAsync(user.ID, displayName);
			if (!chosen.Ok)
			{
				return await WelcomeForm(400, target, displayName, NameMessage(chosen.Code), user);
			}

			NameSuggestion.Clear(HttpContext);
			User? renamed = await m_users.FindByIdAsync(user.ID.ToString(CultureInfo.InvariantCulture));
			if (renamed != null)
			{
				await m_signIn.RefreshSignInAsync(renamed);
			}
			return LocalRedirect(await AfterName(user.ID, target));
		}

		[HttpGet("~/users/auth/{provider}")]
		public IActionResult Challenge(string provider, [FromQuery] string? returnUrl)
		{
			UpstreamProviderSettings? settings = m_settings.EnabledProviders.FirstOrDefault(p => p.Name == provider);
			if (settings == null)
			{
				return NotFound();
			}

			if (settings.Kind == ProviderKind.Steam)
			{
				var steam = new AuthenticationProperties(new Dictionary<string, string?>
				{
					[SteamProviderItem] = settings.Name,
					[SteamReturnUrlItem] = SafeReturnUrl(returnUrl)
				})
				{
					RedirectUri = "/" + settings.CallbackPath
				};
				CarryBrowserFingerprint(steam);
				return Challenge(steam, settings.Name);
			}

			var properties = new AuthenticationProperties(new Dictionary<string, string?>
			{
				[OpenIddictClientAspNetCoreConstants.Properties.ProviderName] = settings.Name
			})
			{
				RedirectUri = SafeReturnUrl(returnUrl)
			};
			CarryBrowserFingerprint(properties);

			return Challenge(properties, OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
		}

		// The sign-in page's id rides in the sign-in's own protected state: the provider's callback may be a cross-site post that brings no cookie of ours
		private void CarryBrowserFingerprint(AuthenticationProperties properties)
		{
			string? visitorId = BrowserFingerprints.FromRequest(Request, null);
			if (visitorId != null)
			{
				properties.Items[BrowserFingerprints.ChallengeItem] = visitorId;
			}
		}

		private const string SteamProviderItem = "go_provider";
		private const string SteamReturnUrlItem = "go_return_url";

		[AcceptVerbs("GET", "POST", Route = "~/users/auth/{provider}/callback")]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> Callback(string provider)
		{
			UpstreamProviderSettings? settings = m_settings.EnabledProviders.FirstOrDefault(p => p.Name == provider);
			if (settings == null)
			{
				return NotFound();
			}

			bool steam = settings.Kind == ProviderKind.Steam;
			AuthenticateResult result = await HttpContext.AuthenticateAsync(steam ? IdentityConstants.ExternalScheme : OpenIddictClientAspNetCoreDefaults.AuthenticationScheme);
			if (steam)
			{
				await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
			}

			if (!result.Succeeded || result.Principal == null)
			{
				s_log.LogWarning("Upstream sign-in with {Provider} failed: {Error}", provider, result.Failure?.Message);
				AppMetrics.RecordAuthentication("upstream", provider, "failed");
				return DeadEnd(401, "Upstream.Failed.Title", "Upstream.Failed.Body");
			}

			// the flow names the provider it started with; another callback path must not finish it
			string providerItem = steam ? SteamProviderItem : OpenIddictClientAspNetCoreConstants.Properties.ProviderName;
			if (result.Properties?.Items.TryGetValue(providerItem, out string? started) != true || started != provider)
			{
				return BadRequest();
			}

			string? visitorId = result.Properties?.Items.TryGetValue(BrowserFingerprints.ChallengeItem, out string? carried) == true ? carried : null;
			UpstreamSignInResult signIn = await m_upstream.SignIn(settings, result.Principal, visitorId);
			AppMetrics.RecordAuthentication("upstream", provider, signIn.User != null ? "success" : signIn.Error ?? "refused");

			if (signIn.User == null)
			{
				string message = signIn.Error switch
				{
					UpstreamAccounts.ErrorBlocked => "Refused.Blocked",
					UpstreamAccounts.ErrorDeactivated => "Refused.Deactivated",
					UpstreamAccounts.ErrorSignUpDisabled => "Upstream.NoSignUp",
					UpstreamAccounts.ErrorIdentityConflict => "Upstream.Conflict",
					_ => "Upstream.Other"
				};
				return DeadEnd(403, "Refused.Title", message, message == "Refused.Blocked" ? "gavel" : "circle-alert");
			}

			await m_signIn.SignInAsync(signIn.User, isPersistent: false, authenticationMethod: provider);
			RaiseSignIn(signIn.User.ID, provider);
			string? returnUrl = steam ? result.Properties!.GetString(SteamReturnUrlItem) : result.Properties?.RedirectUri;
			if (signIn.User.NameRequiredAt != null)
			{
				if (signIn.SuggestedName != null)
				{
					NameSuggestion.Write(HttpContext, signIn.User.ID, signIn.SuggestedName);
				}
				return LocalRedirect(WelcomeUrl(SafeReturnUrl(returnUrl)));
			}
			return LocalRedirect(await AfterName(signIn.User.ID, SafeReturnUrl(returnUrl)));
		}

		[HttpPost("~/users/sign_out")]
		public async Task<IActionResult> SignOutPage()
		{
			await m_signIn.SignOutAsync();
			return DeadEnd(200, "SignedOut.Title", "SignedOut.Body", "log-out");
		}

		private Task<IReadOnlyList<AgreementDocument>> OwedAgreements(Int64 userID)
			=> m_agreements.OwedAsync(userID, HttpContext.RequestAborted);

		private bool HasLiveGameConnection(Int64 userID) => m_sessions.GetSharedDataForUser(userID) != null;

		private string AuthorizeAgain()
		{
			string query = QueryString.Create((Request.HasFormContentType ? Request.Form.ToList() : Request.Query.ToList()).Where(p => p.Key != Parameters.Prompt).ToList()).ToString();
			return Request.PathBase + Request.Path + query;
		}

		[AcceptVerbs("GET", "POST", Route = "~/oauth/authorize")]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> Authorize()
		{
			OpenIddictRequest request = HttpContext.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

			AuthenticateResult cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
			User? user = cookie.Succeeded ? await m_users.GetUserAsync(cookie.Principal!) : null;

			if (user == null || request.HasPromptValue(PromptValues.Login))
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.LoginRequired, "The user is not signed in."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				string query = QueryString.Create((Request.HasFormContentType ? Request.Form.ToList() : Request.Query.ToList()).Where(p => p.Key != Parameters.Prompt).ToList()).ToString();
				return Challenge(new AuthenticationProperties { RedirectUri = Request.PathBase + Request.Path + query }, IdentityConstants.ApplicationScheme);
			}

			// a blocked or deactivated account gets no tokens; a ban does not stop signing in
			if (user.State != UserStates.Active)
			{
				await m_signIn.SignOutAsync();
				return Forbid(Error(Errors.AccessDenied, "This account cannot sign in."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			if (m_mail.MustConfirm(user))
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.InteractionRequired, "The email address must be confirmed first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				return LocalRedirect(ConfirmationPendingUrl(AuthorizeAgain()));
			}

			if (!await m_passwords.HasSignInMethod(user))
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.InteractionRequired, "The account needs a passkey first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				return LocalRedirect($"{PasskeyNewPath}?{ReturnUrlField}={Uri.EscapeDataString(AuthorizeAgain())}");
			}

			if (await m_passwords.MustSetUpTwoFactor(user))
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.InteractionRequired, "Two-factor sign-in must be set up first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				return LocalRedirect($"/profile/two_factor_auth?{ReturnUrlField}={Uri.EscapeDataString(AuthorizeAgain())}");
			}

			if (user.NameRequiredAt != null)
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.InteractionRequired, "The player must choose a name first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				return LocalRedirect(WelcomeUrl(AuthorizeAgain()));
			}

			if ((await OwedAgreements(user.ID)).Count > 0)
			{
				if (request.HasPromptValue(PromptValues.None))
				{
					return Forbid(Error(Errors.InteractionRequired, "The player must accept the current agreements first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				return LocalRedirect(AgreementsUrl(AuthorizeAgain()));
			}

			object application = await m_applications.FindByClientIdAsync(request.ClientId!) ?? throw new InvalidOperationException("Unknown client.");
			string? applicationID = await m_applications.GetIdAsync(application);

			// OpenIddict already refuses a disabled client; the registry check covers the reload window
			RegisteredClient? client = ClientRegistry.FindEnabled(request.ClientId);
			if (client == null)
			{
				return Forbid(Error(Errors.UnauthorizedClient, "This client is disabled."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			if (!client.FirstParty)
			{
				IActionResult? consent = await Consent(request, cookie.Principal!, await m_applications.GetDisplayNameAsync(application) ?? client.ClientID,
					await IntegrationNameOf(client.ClientID), ReturnHostOf(request.RedirectUri), GenOnlineService.Permissions.AnyNeedsTwoFactor(StaffRoles.PermissionsOf(user.ID)));
				if (consent != null)
				{
					return consent;
				}
			}

			ClaimsIdentity identity = BuildIdentity(user, request.GetScopes());

			// one authorization per sign-in, so revoking it ends exactly that device's refresh chain
			object authorization = await m_authorizations.CreateAsync(
				principal: new ClaimsPrincipal(identity),
				subject: user.ID.ToString(CultureInfo.InvariantCulture),
				client: applicationID!,
				type: AuthorizationTypes.Permanent,
				scopes: identity.GetScopes());
			identity.SetAuthorizationId(await m_authorizations.GetIdAsync(authorization));

			return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
		}

		[HttpPost("~/oauth/token")]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> Exchange()
		{
			OpenIddictRequest request = HttpContext.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
			if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType() && !request.IsDeviceCodeGrantType())
			{
				return Forbid(Error(Errors.UnsupportedGrantType, "The grant type is not supported."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			User? user = result.Principal == null ? null : await m_users.FindByIdAsync(result.Principal.GetClaim(Claims.Subject) ?? String.Empty);

			if (user == null || user.State != UserStates.Active)
			{
				return Forbid(Error(Errors.InvalidGrant, "The token is no longer valid."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			if (ClientRegistry.FindEnabled(request.ClientId) == null)
			{
				return Forbid(Error(Errors.InvalidGrant, "This client is disabled."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			// a play ban ends the game clients' sessions; the website keeps working so the player can appeal
			if (request.IsRefreshTokenGrantType() && SessionRevocation.IsGameClient(request.ClientId) && m_access.GetPlayBan(user.ID) != null)
			{
				return Forbid(Error(Errors.InvalidGrant, "The account is banned from playing."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			// a player whose name staff reset must choose one first, even when revoking their sign-ins failed
			if (request.IsRefreshTokenGrantType() && user.NameRequiredAt != null)
			{
				return Forbid(Error(Errors.InvalidGrant, "The player must choose a new name."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			// game client refresh is refused while an agreement is owed only when the player has no live game connection on this copy;
			// invalid_grant makes the client open the browser, where authorize sends it through the agreements. A refresh while connected passes.
			if (request.IsRefreshTokenGrantType() && SessionRevocation.IsGameClient(request.ClientId) && !HasLiveGameConnection(user.ID)
				&& (await OwedAgreements(user.ID)).Count > 0)
			{
				return Forbid(Error(Errors.InvalidGrant, "The player must accept the current agreements first."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			// the name is read again so a rename reaches the next access token
			ClaimsIdentity identity = BuildIdentity(user, result.Principal!.GetScopes());
			identity.SetAuthorizationId(result.Principal!.GetAuthorizationId());
			return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
		}

		[AcceptVerbs("GET", "POST", Route = "~/oauth/userinfo")]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> UserInfo()
		{
			AuthenticateResult result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			User? user = result.Principal == null ? null : await m_users.FindByIdAsync(result.Principal.GetClaim(Claims.Subject) ?? String.Empty);
			if (user == null || user.State != UserStates.Active)
			{
				return Challenge(Error(Errors.InvalidToken, "The token is no longer valid."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			return Ok(new Dictionary<string, object>
			{
				[Claims.Subject] = user.ID.ToString(CultureInfo.InvariantCulture),
				[Claims.Name] = user.Username,
				[Claims.PreferredUsername] = PreferredUsername(user)
			});
		}

		private const string ConsentField = "consent";
		private const string ConsentAllow = "allow";

		private static readonly Dictionary<string, string> s_scopeDescriptions = new(StringComparer.Ordinal)
		{
			[Scopes.OpenId] = "Scope.OpenId",
			[Scopes.Profile] = "Scope.Profile",
			[Scopes.OfflineAccess] = "Scope.OfflineAccess",
			[AccountsSettings.GameScope] = "Scope.Game"
		};

		// The integration whose app it is, for the consent page: the display name is the app's own choice, the integration name is staff's
		private async Task<string?> IntegrationNameOf(string clientID)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await ClientStore.IntegrationNameOf(db, clientID);
		}

		// The host the player is sent on to, OpenIddict having matched the address to the client's registered ones. The ASCII form,
		// so a lookalike name in another script shows as what it is
		private static string? ReturnHostOf(string? redirectUri) =>
			Uri.TryCreate(redirectUri, UriKind.Absolute, out Uri? uri) ? (uri.IsDefaultPort ? uri.IdnHost : uri.IdnHost + ":" + uri.Port.ToString(CultureInfo.InvariantCulture)) : null;

		private async Task<IActionResult?> Consent(OpenIddictRequest request, ClaimsPrincipal cookieUser, string displayName, string? integrationName, string? returnHost, bool bStaff)
		{
			if (request.HasPromptValue(PromptValues.None))
			{
				return Forbid(Error(Errors.ConsentRequired, "This application needs the user's consent."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			// the antiforgery token is bound to the signed-in user, so a page fetched for one account cannot approve for another
			HttpContext.User = cookieUser;

			if (HttpMethods.IsPost(Request.Method) && Request.HasFormContentType && Request.Form.ContainsKey(ConsentField))
			{
				if (!await m_antiforgery.IsRequestValidAsync(HttpContext))
				{
					return DeadEnd(400, "Expired.Title", "Consent.Expired", "clock");
				}

				return Request.Form[ConsentField] == ConsentAllow
					? null
					: Forbid(Error(Errors.AccessDenied, "The user declined."), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			AntiforgeryTokenSet tokens = m_antiforgery.GetAndStoreTokens(HttpContext);
			IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> parameters = Request.HasFormContentType ? Request.Form : Request.Query;

			var form = new System.Text.StringBuilder();
			form.Append(CultureInfo.InvariantCulture, $"<form method=\"post\" action=\"{WebUtility.HtmlEncode(Request.PathBase + Request.Path)}\" class=\"gp-form\">");
			foreach ((string key, Microsoft.Extensions.Primitives.StringValues values) in parameters.Where(p => p.Key != ConsentField && p.Key != Parameters.Prompt && p.Key != tokens.FormFieldName))
			{
				foreach (string? value in values)
				{
					form.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(key)}\" value=\"{WebUtility.HtmlEncode(value)}\">");
				}
			}
			form.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(tokens.FormFieldName)}\" value=\"{WebUtility.HtmlEncode(tokens.RequestToken)}\">");

			string scopes = String.Concat(request.GetScopes().Where(s_scopeDescriptions.ContainsKey).Select(s => $"<li>{WebUtility.HtmlEncode(T(s_scopeDescriptions[s]))}</li>"));
			form.Append(PortalLook.Text(String.Format(Culture, WebUtility.HtmlEncode(T("Consent.Asks")), $"<strong><bdi>{WebUtility.HtmlEncode(displayName)}</bdi></strong>")) + $"<ul class=\"gp-list\">{scopes}</ul>");
			if (integrationName != null)
			{
				form.Append(PortalLook.Text(String.Format(Culture, WebUtility.HtmlEncode(T("Consent.Integration")), $"<strong><bdi dir=\"ltr\">{WebUtility.HtmlEncode(integrationName)}</bdi></strong>")));
			}
			if (returnHost != null)
			{
				form.Append(PortalLook.Text(String.Format(Culture, WebUtility.HtmlEncode(T("Consent.ReturnTo")), $"<strong><bdi dir=\"ltr\">{WebUtility.HtmlEncode(returnHost)}</bdi></strong>")));
			}
			if (bStaff)
			{
				form.Append(PortalLook.Muted(WebUtility.HtmlEncode(T("Consent.NoStaff"))));
			}
			form.Append(PortalLook.Muted(WebUtility.HtmlEncode(T("Consent.SignedInAs", cookieUser.Identity?.Name ?? String.Empty))));
			form.Append(PortalLook.Submit(T("Consent.Allow"), ConsentField, ConsentAllow, large: true)).Append(PortalLook.Submit(T("Consent.Deny"), ConsentField, "deny", outline: true, large: true)).Append("</form>");

			// never inside another site's frame or a cache
			Response.Headers["X-Frame-Options"] = "DENY";
			Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
			Response.Headers.CacheControl = "no-store";
			return Page(200, T("Consent.Title", displayName), form.ToString(), icon: "shield-check");
		}

		private static AuthenticationProperties Error(string error, string description)
		{
			return new AuthenticationProperties(new Dictionary<string, string?>
			{
				[OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
				[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
			});
		}

		// name is the bare display name; preferred_username adds the tag (Name#1234), which is what tells two players
		// with one name apart. An account that still owes a name has no tag to show, so it gives the bare name
		private static string PreferredUsername(User user) =>
			user.NameRequiredAt == null && user.Username.Length > 0 ? Database.DisplayNames.Format(user.Username, user.NameTag) : user.Username;

		// Access tokens carry the user id, the name and the scopes; never roles, the API reads those itself
		private ClaimsIdentity BuildIdentity(User user, ImmutableArray<string> requestedScopes)
		{
			var identity = new ClaimsIdentity(TokenValidationParametersDefaults.AuthenticationType, Claims.Name, Claims.Role);
			identity.SetClaim(Claims.Subject, user.ID.ToString(CultureInfo.InvariantCulture))
				.SetClaim(Claims.Name, user.Username)
				.SetClaim(Claims.PreferredUsername, PreferredUsername(user));

			identity.SetScopes(requestedScopes.Where(AccountsSetup.RegisteredScopes.Contains));
			identity.SetAudiences(m_settings.Audience);
			identity.SetDestinations(claim => claim.Type switch
			{
				Claims.Name or Claims.PreferredUsername => new[] { Destinations.AccessToken, Destinations.IdentityToken },
				_ => new[] { Destinations.AccessToken }
			});

			return identity;
		}

		private static class TokenValidationParametersDefaults
		{
			public const string AuthenticationType = "accounts";
		}

		// The automated rules check a sign-in after it happened, it never waits for them
		private void RaiseSignIn(Int64 userID, string method)
		{
			GenOnlineService.Rules.RuleRunner.Raise(GenOnlineService.Rules.RuleEvent.Of(GenOnlineService.Rules.RuleTriggers.SignIn, userID,
				IPHelpers.NormalizeIP(HttpContext.Connection.RemoteIpAddress?.ToString()), (GenOnlineService.Rules.RuleEventFields.Provider, method)));
		}
	}
}
