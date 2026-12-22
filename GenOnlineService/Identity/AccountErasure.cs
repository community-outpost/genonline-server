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

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GenOnlineService.Identity
{
	public sealed record ErasureResult(bool Found, bool AlreadyErased, bool BanHeld, int MatchesRenamed);

	// Own table, not a users column, so the users table keeps its shape.
	public class ErasedAccount
	{
		public Int64 UserID { get; set; }
		public DateTime ErasedAt { get; set; } = DateTime.UnixEpoch;
	}

	public class ErasedAccountConfiguration : IEntityTypeConfiguration<ErasedAccount>
	{
		public void Configure(EntityTypeBuilder<ErasedAccount> builder)
		{
			builder.ToTable("erased_accounts");
			builder.HasKey(e => e.UserID);
			builder.Property(e => e.UserID).HasColumnName("user_id").ValueGeneratedNever();
			builder.Property(e => e.ErasedAt).HasColumnName("erased_at");
		}
	}

	// The users row stays as a tombstone under the same id so matches, stats and sanctions keep pointing at it.
	// During an active ban the email and provider ids stay as keyed hashes (IdentifierHashes) so they cannot sign up again.
	// Device rows keep value_hmac for evasion matching; PurgeEndedHolds drops the hashes once no ban is active, the device purge 90 days later.
	// Replay files and moderation records keep their own retention, except the case videos and screenshots about the player: their rows
	// go with the erasure and their files right after it.
	public static class AccountErasure
	{
		public const string Action = "account_erase";

		// "Deleted" plus six digits: never a chosen name, spread over many names so tags never run out
		public static string TombstoneName() => "Deleted" + Random.Shared.Next(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

		private static readonly string s_tombstoneKey = Names.NameKey.Of("Deleted");
		private static readonly HashSet<string> s_digitKeys = Enumerable.Range(0, 10).Select(d => Names.NameKey.Of(d.ToString(CultureInfo.InvariantCulture))).ToHashSet(StringComparer.Ordinal);

		// Look-alikes of TombstoneName (De1eted, OOOOOO) that no live player may take
		public static bool IsTombstoneShaped(string name)
		{
			return name.Length == 13
				&& String.Equals(Names.NameKey.Of(name.Substring(0, 7)), s_tombstoneKey, StringComparison.Ordinal)
				&& name.Substring(7).All(c => s_digitKeys.Contains(Names.NameKey.Of(c.ToString())));
		}
	}
}
