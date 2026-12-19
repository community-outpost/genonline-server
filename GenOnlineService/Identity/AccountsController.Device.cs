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

using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace GenOnlineService.Identity
{
	// The device flow's verification page (RFC 8628 section 3.3): the player signs in here as usual, then approves or denies the code the game shows
	public sealed partial class AccountsController
	{
		private const string DeviceDecisionField = "decision";
		private const string DeviceAllow = "allow";
		public const string DeviceApprovedPath = DeviceFlow.VerificationPath + "/approved";
		public const string DeviceDeniedPath = DeviceFlow.VerificationPath + "/denied";

		[AcceptVerbs("GET", "POST", Route = "~" + DeviceFlow.VerificationPath)]
		[IgnoreAntiforgeryToken]
		public async Task<IActionResult> Device()
		{
			OpenIddictRequest request = HttpContext.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
			string again = DeviceFlow.VerificationPath + (String.IsNullOrEmpty(request.UserCode) ? String.Empty : "?user_code=" + Uri.EscapeDataString(request.UserCode));

			AuthenticateResult cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
			User? user = cookie.Succeeded ? await m_users.GetUserAsync(cookie.Principal!) : null;
			if (user == null)
			{
				return Challenge(new AuthenticationProperties { RedirectUri = again }, IdentityConstants.ApplicationScheme);
			}

			// the same steps as the browser sign-in, so a device gets nothing the browser would refuse
			if (user.State != UserStates.Active)
			{
				await m_signIn.SignOutAsync();
				return DeadEnd(403, "Refused.Title", user.State == UserStates.Blocked ? "Refused.Blocked" : "Refused.Deactivated", "gavel");
			}
			if (m_mail.MustConfirm(user))
			{
				return LocalRedirect(ConfirmationPendingUrl(again));
			}
			if (!await Passkeys.HasSignInMethod(m_settings, DbFactory, user))
			{
				return LocalRedirect($"{PasskeyNewPath}?{ReturnUrlField}={Uri.EscapeDataString(again)}");
			}
			if (await m_passwords.MustSetUpTwoFactor(user))
			{
				return LocalRedirect($"/profile/two_factor_auth?{ReturnUrlField}={Uri.EscapeDataString(again)}");
			}
			if (user.NameRequiredAt != null)
			{
				return LocalRedirect(WelcomeUrl(again));
			}
			if ((await OwedAgreements(user.ID)).Count > 0)
			{
				return LocalRedirect(AgreementsUrl(again));
			}

			// the antiforgery token is bound to the signed-in user, so a page fetched for one account cannot approve for another
			HttpContext.User = cookie.Principal!;

			AuthenticateResult code = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			string? clientID = code.Succeeded ? code.Principal!.GetClaim(Claims.ClientId) : null;
			RegisteredClient? client = ClientRegistry.FindEnabled(clientID);

			if (HttpMethods.IsPost(Request.Method) && Request.HasFormContentType && Request.Form.ContainsKey(DeviceDecisionField))
			{
				if (!await ValidForm())
				{
					return DeviceCodeForm(400, request.UserCode, T("Device.Expired"));
				}
				if (client == null)
				{
					return DeviceCodeForm(400, request.UserCode, T("Device.Unknown"));
				}
				if (Request.Form[DeviceDecisionField] != DeviceAllow)
				{
					return Forbid(new AuthenticationProperties { RedirectUri = DeviceDeniedPath }, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
				}

				ClaimsIdentity identity = BuildIdentity(user, code.Principal!.GetScopes());

				// the tokens of a device code belong to the authorization made with the code, so that one names the player
				// and revoking it ends exactly that device's refresh chain
				string? authorizationID = code.Principal!.GetAuthorizationId();
				object? authorization = authorizationID == null ? null : await m_authorizations.FindByIdAsync(authorizationID);
				if (authorization == null)
				{
					return DeviceCodeForm(400, request.UserCode, T("Device.Expired"));
				}
				var descriptor = new OpenIddictAuthorizationDescriptor();
				await m_authorizations.PopulateAsync(descriptor, authorization);
				descriptor.Subject = user.ID.ToString(CultureInfo.InvariantCulture);
				descriptor.Type = AuthorizationTypes.Permanent;
				descriptor.Scopes.Clear();
				descriptor.Scopes.UnionWith(identity.GetScopes());
				await m_authorizations.UpdateAsync(authorization, descriptor);
				identity.SetAuthorizationId(authorizationID);

				RaiseSignIn(user.ID, "device");
				return SignIn(new ClaimsPrincipal(identity), new AuthenticationProperties { RedirectUri = DeviceApprovedPath }, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
			}

			if (client == null)
			{
				return DeviceCodeForm(String.IsNullOrEmpty(request.UserCode) ? 200 : 400, request.UserCode, String.IsNullOrEmpty(request.UserCode) ? null : T("Device.Unknown"));
			}

			string name = await m_applications.GetDisplayNameAsync((await m_applications.FindByClientIdAsync(client.ClientID))!) ?? client.ClientID;
			var body = new System.Text.StringBuilder(PostForm(DeviceFlow.VerificationPath, "gp-form"));
			body.Append(Hidden(Parameters.UserCode, request.UserCode));
			body.Append(PortalLook.Text(String.Format(Culture, WebUtility.HtmlEncode(T("Device.Asks")), $"<strong><bdi>{WebUtility.HtmlEncode(name)}</bdi></strong>")));
			body.Append(CultureInfo.InvariantCulture, $"<p class=\"gp-centre\"><strong class=\"gp-code\"><bdi dir=\"ltr\">{WebUtility.HtmlEncode(request.UserCode)}</bdi></strong></p>");
			body.Append(PortalLook.Alert(T("Device.Warning")));
			body.Append(PortalLook.Muted(WebUtility.HtmlEncode(T("Consent.SignedInAs", PreferredUsername(user)))));
			body.Append(PortalLook.Submit(T("Device.Allow"), DeviceDecisionField, DeviceAllow, large: true))
				.Append(PortalLook.Submit(T("Consent.Deny"), DeviceDecisionField, "deny", outline: true, large: true)).Append("</form>");
			return Page(200, T("Device.Title"), body.ToString(), icon: "gamepad-2");
		}

		// A GET form, so the typed code lands on the same address a QR code opens
		private IActionResult DeviceCodeForm(int status, string? userCode, string? message)
		{
			Response.Headers["X-Frame-Options"] = "DENY";
			Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
			Response.Headers.CacheControl = "no-store";
			string body = Message(message)
				+ $"<form method=\"get\" action=\"{DeviceFlow.VerificationPath}\" class=\"gp-form\">"
				+ PortalLook.Field("user_code", T("Device.Code"), "type=\"text\" name=\"user_code\" autocomplete=\"one-time-code\" autocapitalize=\"characters\" spellcheck=\"false\" maxlength=\"16\" placeholder=\"BCDF-GHJK\" required autofocus",
					userCode, hint: WebUtility.HtmlEncode(T("Device.CodeHint")), large: true, code: true)
				+ PortalLook.Submit(T("Continue"), large: true) + "</form>";
			return Page(status, T("Device.Title"), body, T("Device.Description"), "gamepad-2");
		}

		[HttpGet("~" + DeviceApprovedPath)]
		public IActionResult DeviceApproved() => Page(200, T("Device.Approved.Title"), String.Empty, T("Device.Approved.Body"), "circle-check");

		[HttpGet("~" + DeviceDeniedPath)]
		public IActionResult DeviceDenied() => Page(200, T("Device.Denied.Title"), String.Empty, T("Device.Denied.Body"), "ban");
	}
}
