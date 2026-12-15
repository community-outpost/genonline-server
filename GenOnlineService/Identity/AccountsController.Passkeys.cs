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

using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;

namespace GenOnlineService.Identity
{
	// Passkeys are the one place the pages use script: the browser's credential calls cannot be made from a form.
	public sealed partial class AccountsController
	{
		private const string PasskeyScriptPath = "/portal/passkeys.js";
		private const string PasskeyNewPath = "/profile/passkeys/new";
		private const string CredentialField = "credential";
		private const string CredentialIdField = "credential_id";
		private const string PasskeyNameField = "passkey_name";
		private const string MethodField = "method";

		// kind is the ceremony the script runs: "get" to sign in, "create" to register
		private string PasskeyForm(string action, string target, string kind, string optionsPath)
		{
			string attributes = $"data-passkey=\"{kind}\" data-options=\"{optionsPath}\" data-error=\"{WebUtility.HtmlEncode(T("Passkey.Script.Error"))}\" data-unsupported=\"{WebUtility.HtmlEncode(T("Passkey.Script.Unsupported"))}\" ";
			return FormStart(action, target).Replace("<form ", "<form " + attributes, StringComparison.Ordinal) + Hidden(CredentialField, null);
		}

		private static string PasskeyFormEnd(string submit) => $"<p data-passkey-error class=\"gp-hint\" role=\"alert\" hidden></p>{submit}</form><script src=\"{PortalAssets.Url(PasskeyScriptPath)}\" defer></script>";

		private string PasskeySignInForm(string target, bool others)
			=> PasskeyForm("/users/passkey/sign_in", target, "get", "/users/passkey/options")
				+ PasskeyFormEnd(PortalLook.Submit(T("Passkey.SignIn.Button"), outline: others, icon: "key-round"));

		[HttpPost("~/users/passkey/options")]
		public async Task<IActionResult> PasskeySignInOptions()
		{
			if (!m_settings.On())
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return BadRequest();
			}
			return Content(await m_signIn.MakePasskeyRequestOptionsAsync(null), "application/json");
		}

		[HttpPost("~/users/passkey/sign_in")]
		public async Task<IActionResult> SignInWithPasskey([FromForm(Name = CredentialField)] string? credential, [FromForm(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.On())
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return Expired();
			}

			string target = SafeReturnUrl(returnUrl);
			PasskeyAssertionResult<User>? result = null;
			try
			{
				result = String.IsNullOrEmpty(credential) ? null : await m_signIn.PerformPasskeyAssertionAsync(credential);
			}
			catch (InvalidOperationException)
			{
				// no assertion is underway: the options were never fetched, or their short-lived cookie has expired
			}
			if (result?.Succeeded != true || result.User == null || result.Passkey == null)
			{
				AppMetrics.RecordAuthentication(Passkeys.Method, Passkeys.Method, "failed");
				return SignInForm(401, target, null, T("Passkey.SignIn.Failed"));
			}

			// the passkey proves who this is, so the account's state is told as it is after a right password
			User user = result.User;
			if (user.State != UserStates.Active)
			{
				AppMetrics.RecordAuthentication(Passkeys.Method, Passkeys.Method, user.State);
				return user.State == UserStates.Blocked ? DeadEnd(403, "Refused.Title", "Refused.Blocked", "gavel") : DeadEnd(403, "Refused.Title", "Refused.Deactivated", "user-x");
			}

			AppMetrics.RecordAuthentication(Passkeys.Method, Passkeys.Method, "success");
			await m_users.AddOrUpdatePasskeyAsync(user, result.Passkey);
			// the passkey button posts no field of ours: the sign-in page's loader left the id in its cookie
			await RecordBrowserFingerprint(user, null);
			await EvasionCheck.CheckAsync(user.ID);
			await m_passwords.RecordSignIn(user);
			RaiseSignIn(user.ID, Passkeys.Method);
			// the device check makes it two factors in one, so there is no code page
			await m_signIn.SignInAsync(user, isPersistent: false, authenticationMethod: Passkeys.Method);
			return LocalRedirect(target);
		}

		// With a password too the page offers both ways, and the second button says which one was pressed.
		private bool PasskeySignUpRequested()
			=> m_settings.PasskeySignUpOpen() && (!m_settings.PasswordSignUpOpen() || Request.Form[MethodField] == Passkeys.Method);

		private async Task<IActionResult> SignUpWithPasskey(string? displayName, string? honeypot, string target, string? agreeTerms, string? visitorId)
		{
			bool agreed = !String.IsNullOrEmpty(agreeTerms);
			if (AgreementSettings.Any && !agreed)
			{
				return SignUpForm(400, target, displayName, null, T("SignUp.Agree.Required"), false);
			}

			PasswordAccountResult result = await m_passwords.SignUpWithoutPassword(displayName, honeypot);
			AppMetrics.RecordAuthentication("passkey_sign_up", Passkeys.Method, result.Error ?? "success");
			if (result.Error != null)
			{
				string message = result.Error switch
				{
					PasswordAccounts.ErrorNameInvalid => T("Name.Invalid"),
					PasswordAccounts.ErrorNameLength => T("Name.Length", Realtime.RealtimeHub.NameMinLength, Realtime.RealtimeHub.NameMaxLength),
					PasswordAccounts.ErrorNameReserved => T("Name.Reserved"),
					_ => T("SignUp.Failed")
				};
				return SignUpForm(400, target, displayName, null, message, agreed);
			}

			await AcceptRequiredAgreements(result.User!.ID);
			await m_passwords.RecordSignIn(result.User!);
			await RecordBrowserFingerprint(result.User!, visitorId);
			await EvasionCheck.CheckAsync(result.User!.ID);
			RaiseSignIn(result.User!.ID, Passkeys.Method);
			await m_signIn.SignInAsync(result.User!, isPersistent: false, authenticationMethod: Passkeys.Method);
			return LocalRedirect($"{PasskeyNewPath}?{ReturnUrlField}={Uri.EscapeDataString(target)}");
		}

		// The password button stays first so Enter submits it. The passkey one skips the browser's checks of fields it does not use.
		private string SignUpSubmit(bool withPassword)
		{
			if (!m_settings.PasskeySignUpOpen())
			{
				return PortalLook.Submit(T("SignUp.Submit"));
			}
			string passkey = PortalLook.Submit(T("SignUp.Passkey.Submit"), MethodField, Passkeys.Method, outline: withPassword, icon: "key-round").Replace("<button ", "<button formnovalidate ", StringComparison.Ordinal);
			return withPassword ? PortalLook.Submit(T("SignUp.Submit")) + passkey : passkey;
		}

		private async Task<string> PasskeysCard(User user)
		{
			IList<UserPasskeyInfo> passkeys = await m_users.GetPasskeysAsync(user);
			var rows = new StringBuilder();
			if (passkeys.Count == 0)
			{
				rows.Append(PortalLook.Text(WebUtility.HtmlEncode(T("Passkey.None"))));
			}
			foreach (UserPasskeyInfo passkey in passkeys)
			{
				string remove = FormStart("/profile/passkeys/remove", AccountPath) + Hidden(CredentialIdField, Base64Url.EncodeToString(passkey.CredentialId))
					+ PortalLook.Submit(T("Passkey.Remove"), outline: true, narrow: true) + "</form>";
				rows.Append(PortalLook.Row(passkey.Name ?? String.Empty, $"<span class=\"gp-hint\">{WebUtility.HtmlEncode(T("Passkey.When", Day(passkey.CreatedAt.UtcDateTime)))}</span>{remove}"));
			}
			string? add = passkeys.Count >= Passkeys.MaxPerAccount ? null
				: PortalLook.LinkButton($"{PasskeyNewPath}?{ReturnUrlField}={Uri.EscapeDataString(AccountPath)}", T("Passkey.Add"), narrow: true);
			return PortalLook.Card(T("Passkey.Title"), T("Passkey.Description"), rows.ToString(), add);
		}

		[HttpGet("~" + PasskeyNewPath)]
		public async Task<IActionResult> PasskeyNewPage([FromQuery(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.On())
			{
				return NotFound();
			}
			string target = SafeReturnUrl(returnUrl);
			return await CookieUser() == null ? SignInFirst(target) : PasskeyCreateForm(200, target, null);
		}

		private ContentResult PasskeyCreateForm(int status, string target, string? message)
		{
			var body = new StringBuilder(Message(message));
			body.Append(PasskeyForm("/profile/passkeys", target, "create", "/profile/passkeys/options"));
			body.Append(PortalLook.Field("passkey_name", T("Passkey.Name.Label"), $"type=\"text\" name=\"{PasskeyNameField}\" maxlength=\"{UserPasskey.NameMaxLength}\" autocomplete=\"off\" required", T("Passkey.Name.Default"), hint: WebUtility.HtmlEncode(T("Passkey.Name.Hint"))));
			body.Append(PasskeyFormEnd(PortalLook.Submit(T("Passkey.Create.Submit"), icon: "key-round", large: true)));
			if (target == AccountPath)
			{
				body.Append(PortalLook.WayOn(AccountPath, T("Account.Back")));
			}
			return Page(status, T("Passkey.Create.Title"), body.ToString(), T("Passkey.Create.Description"), icon: "key-round");
		}

		[HttpPost("~/profile/passkeys/options")]
		public async Task<IActionResult> PasskeyCreationOptions()
		{
			if (!m_settings.On())
			{
				return NotFound();
			}
			if (!await ValidForm())
			{
				return BadRequest();
			}
			User? user = await CookieUser();
			if (user == null)
			{
				return Unauthorized();
			}
			if ((await m_users.GetPasskeysAsync(user)).Count >= Passkeys.MaxPerAccount)
			{
				return Conflict();
			}

			var entity = new PasskeyUserEntity { Id = await m_users.GetUserIdAsync(user), Name = Database.DisplayNames.Format(user.Username, user.NameTag), DisplayName = user.Username };
			return Content(await m_signIn.MakePasskeyCreationOptionsAsync(entity), "application/json");
		}

		[HttpPost("~/profile/passkeys")]
		public async Task<IActionResult> AddPasskey([FromForm(Name = CredentialField)] string? credential, [FromForm(Name = PasskeyNameField)] string? name, [FromForm(Name = ReturnUrlField)] string? returnUrl)
		{
			if (!m_settings.On())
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
			if ((await m_users.GetPasskeysAsync(user)).Count >= Passkeys.MaxPerAccount)
			{
				return PasskeyCreateForm(400, target, T("Passkey.Limit", Passkeys.MaxPerAccount));
			}

			PasskeyAttestationResult? result = null;
			try
			{
				result = String.IsNullOrEmpty(credential) ? null : await m_signIn.PerformPasskeyAttestationAsync(credential);
			}
			catch (InvalidOperationException)
			{
				// no attestation is underway: the options were never fetched, or their short-lived cookie has expired
			}
			// the creation options were issued for the account that is signed in now, not for one the cookie has since changed to
			if (result?.Succeeded != true || result.Passkey == null || result.UserEntity?.Id != await m_users.GetUserIdAsync(user))
			{
				return PasskeyCreateForm(400, target, T("Passkey.Create.Failed"));
			}

			string chosen = (name ?? String.Empty).Trim();
			result.Passkey.Name = chosen.Length == 0 ? T("Passkey.Name.Default") : chosen[..Math.Min(chosen.Length, UserPasskey.NameMaxLength)];
			IdentityResult added = await m_users.AddOrUpdatePasskeyAsync(user, result.Passkey);
			return added.Succeeded ? LocalRedirect(target) : PasskeyCreateForm(400, target, T("Passkey.Create.Failed"));
		}

		[HttpPost("~/profile/passkeys/remove")]
		public async Task<IActionResult> RemovePasskey([FromForm(Name = CredentialIdField)] string? credentialId)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			User? user = await CookieUser();
			if (user == null)
			{
				return SignInForAccount();
			}
			if (!Base64Url.IsValid(credentialId ?? String.Empty) || String.IsNullOrEmpty(credentialId))
			{
				return BadRequest();
			}

			byte[] id = Base64Url.DecodeFromChars(credentialId);
			if (!await Passkeys.CanRemove(m_settings, DbFactory, user, id))
			{
				return DeadEnd(400, "Passkey.Title", "Passkey.Last", "shield-alert", AccountPath, "Account.Back");
			}

			await m_users.RemovePasskeyAsync(user, id);
			return LocalRedirect(AccountPath);
		}
	}
}
