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
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Identity
{
	public sealed class PasskeySettings
	{
		public bool Enabled { get; init; } = true;
		public bool AllowSignUp { get; init; } = true;

		internal static PasskeySettings Read(IConfigurationSection section) => new()
		{
			Enabled = section.GetValue<bool?>("enabled") ?? true,
			AllowSignUp = section.GetValue<bool?>("allow_sign_up") ?? true
		};
	}

	public static class Passkeys
	{
		public const string Method = "passkey";
		public const int MaxPerAccount = 10;

		// an only_provider environment sends everyone to that provider, so a passkey account there could never sign in
		public static bool On(this AccountsSettings settings)
			=> settings.Passkeys.Enabled && (settings.Password.Enabled || !settings.EnabledProviders.Any(p => p.OnlyProvider));

		public static bool PasswordSignUpOpen(this AccountsSettings settings) => settings.Password.Enabled && settings.Password.AllowSignUp;

		// Passkey sign-up only replaces password sign-up, so password.allow_sign_up still closes sign-up when passwords are on.
		public static bool PasskeySignUpOpen(this AccountsSettings settings) => !settings.Password.Enabled && settings.On() && settings.Passkeys.AllowSignUp;

		public static bool SignUpOpen(this AccountsSettings settings) => settings.PasswordSignUpOpen() || settings.PasskeySignUpOpen();

		// A passkey is bound to one domain, so a login host and a portal host both register and sign in on their shared parent domain; one host needs none.
		public static string? ServerDomain(HostSettings hosts)
		{
			if (!hosts.Split)
			{
				return null;
			}
			string[] login = hosts.Login.Split(':')[0].Split('.');
			string[] portal = hosts.Portal.Split(':')[0].Split('.');
			int shared = 0;
			while (shared < login.Length && shared < portal.Length && String.Equals(login[^(shared + 1)], portal[^(shared + 1)], StringComparison.OrdinalIgnoreCase))
			{
				shared++;
			}
			return shared < 2 ? null : String.Join('.', login[^shared..]).ToLowerInvariant();
		}

		public static bool OtherMethodRemains(bool passwordUsable, int enabledIdentities, int otherPasskeys)
			=> passwordUsable || enabledIdentities > 0 || otherPasskeys > 0;

		// A passkey sign-up exists before its first passkey, and such an account gets no tokens until it has a way back in.
		public static Task<bool> HasSignInMethod(AccountsSettings settings, IDbContextFactory<AppDbContext> dbFactory, User user)
			=> CanRemove(settings, dbFactory, user, Array.Empty<byte>());

		// Whether the account could still sign in with what it has left after losing one passkey.
		public static async Task<bool> CanRemove(AccountsSettings settings, IDbContextFactory<AppDbContext> dbFactory, User user, byte[] credentialId)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			List<string> providers = settings.EnabledProviders.Select(p => p.Name).ToList();
			int identities = await Database.Users.IdentityCount(db, user.ID, providers);
			int others = settings.On() ? await Database.Users.OtherPasskeyCount(db, user.ID, credentialId) : 0;
			return OtherMethodRemains(user.PasswordHash != null && settings.Password.Enabled, identities, others);
		}
	}
}
