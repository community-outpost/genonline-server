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

namespace GenOnlineService.Identity
{
	public sealed partial class PasswordAccounts
	{
		// the honeypot and name rules every sign-up shares
		private string? CheckName(string? displayName, string? honeypot, out string name)
		{
			name = (displayName ?? String.Empty).Trim();
			if (m_settings.Honeypot && !String.IsNullOrEmpty(honeypot))
			{
				s_log.LogInformation("Sign-up refused: the honeypot field was filled");
				return ErrorHoneypot;
			}
			if (ProfileActions.CheckNameRules(name) is Failure nameFailure)
			{
				return nameFailure.Code == ErrorCodes.NameLength ? ErrorNameLength : ErrorNameInvalid;
			}
			return ProfileActions.ReservedNameRefusal(m_textRules.Current, name) != null ? ErrorNameReserved : null;
		}

		// The account has no password and no address: its first passkey is registered right after, while it is signed in.
		public async Task<PasswordAccountResult> SignUpWithoutPassword(string? displayName, string? honeypot)
		{
			if (CheckName(displayName, honeypot, out string name) is string refused)
			{
				return PasswordAccountResult.Refused(refused);
			}

			var user = new User { Username = name, State = UserStates.Active };
			IdentityResult created = await m_users.CreateAsync(user);
			if (!created.Succeeded)
			{
				return PasswordAccountResult.Refused(ErrorSignUpFailed);
			}

			s_log.LogInformation("Created user {UserId} from a passkey sign-up", user.ID);
			return new PasswordAccountResult(user, null);
		}

		// A passkey sign-up exists before its first passkey, and such an account gets no tokens until it has a way back in.
		public Task<bool> HasSignInMethod(User user)
			=> CanRemovePasskey(user, Array.Empty<byte>());

		// Whether the account could still sign in with what it has left after losing one passkey.
		public async Task<bool> CanRemovePasskey(User user, byte[] credentialId)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			List<string> providers = m_accountsSettings.EnabledProviders.Select(p => p.Name).ToList();
			int identities = await m_accounts.IdentityCount(db, user.ID, providers);
			int others = m_accountsSettings.On() ? await m_accounts.OtherPasskeyCount(db, user.ID, credentialId) : 0;
			return Passkeys.OtherMethodRemains(user.PasswordHash != null && m_settings.Enabled, identities, others);
		}
	}
}
