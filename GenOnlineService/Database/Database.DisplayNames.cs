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

using GenOnlineService;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using System.Globalization;

public sealed record NameChange(Int64 UserID, string OldName, int OldTag, string NewName, int NewTag)
{
	public bool NameChanged => !String.Equals(OldName, NewName, StringComparison.Ordinal);
}

// A name#tag a user has held, kept for that user under the look-alike key: no other user is given it, and the user gets
// the tag back when they take the name again. AppDbContext writes NameKey from Name on every save.
public class NameReservation
{
	public Int64 ID { get; set; }
	public Int64 UserID { get; set; }
	public User? User { get; set; }

	public string Name { get; set; } = String.Empty;
	public string NameKey { get; set; } = String.Empty;
	public int NameTag { get; set; }

	// when the user last held the pair: taken, or left (changed_at of that user_username_history row); the newest tag per key comes first
	public DateTime HeldAt { get; set; } = DateTime.UnixEpoch;
}

public class NameReservationConfiguration : IEntityTypeConfiguration<NameReservation>
{
	public void Configure(EntityTypeBuilder<NameReservation> builder)
	{
		builder.ToTable("name_reservations");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => new { e.NameKey, e.NameTag }).IsUnique().HasDatabaseName("ux_name_reservations_name_key_name_tag");
		builder.HasIndex(e => e.UserID).HasDatabaseName("ix_name_reservations_user_id");
		builder.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserID).OnDelete(DeleteBehavior.Cascade);

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.UserID).HasColumnName("user_id");
		builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(User.UsernameMaxLength);
		builder.Property(e => e.NameKey).HasColumnName("name_key").HasMaxLength(NameKey.MaxLength);
		builder.Property(e => e.NameTag).HasColumnName("name_tag");
		builder.Property(e => e.HeldAt).HasColumnName("held_at");
	}
}

public enum LocalRenameOutcome
{
	Renamed,
	Unchanged,
	NotFound,
	Taken
}

// Another user holds the reservation of the pair a name change was about to take; the caller reads again and retries
public sealed class NameReservationConflictException : Exception
{
	public NameReservationConflictException(string name, int tag) : base($"The pair {name}#{tag:D4} is reserved for another user") { }
}

public sealed class NameTagsExhaustedException : Exception
{
	public NameTagsExhaustedException(string name) : base($"No free tag for the name {name}") { }
}

namespace Database
{
	// name is not unique, name#tag is. Tags follow the name (NameTags) and every pair a player held stays reserved (name_reservations).
	// Look-alikes count as one name: NameKey is
	// unique with the tag (ux_users_name_key_name_tag, ux_name_reservations_name_key_name_tag).
	public static class DisplayNames
	{
		// shortcut: the queries live on DisplayNameRepository; these forward to one shared instance for the callers
		// that do not take it by constructor yet, deleted per caller, gone by phase 11
		private static readonly GenOnlineService.Names.DisplayNameRepository s_rows = new();

		public const int MinTag = 1;
		public const int MaxTag = 9999;

		public const int NewUserAttempts = 8;

		public static string FormatTag(int tag) => tag.ToString("D4", CultureInfo.InvariantCulture);

		public static string Format(string name, int tag) => $"{name}#{FormatTag(tag)}";

		// A copied name must fit the column; the rules on what players may choose live where names are chosen
		public static bool IsStorable(string? name)
		{
			return !String.IsNullOrWhiteSpace(name)
				&& !name.Any(Char.IsControl)
				&& String.Equals(TextSanitizer.Clean(name, User.UsernameMaxLength), name, StringComparison.Ordinal)
				&& NameNormalizer.Normalize(name).Length <= User.UsernameMaxLength
				&& NameKey.Of(name).Length <= NameKey.MaxLength;
		}

		// neutral name of an account that still owes a chosen one, "Player" and six digits, so pending accounts spread over many names
		// The importer uses a reserved timestamp to distinguish a confirmation from an enforced rename.
		internal static readonly DateTime ImportedNameConfirmation = DateTime.UnixEpoch;

		internal static bool CanKeepImportedName(User user) => user.NameRequiredAt == ImportedNameConfirmation;

		public static string Placeholder() => "Player" + Random.Shared.Next(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

		public static bool IsPlaceholderShaped(string name)
			=> name.Length == 12 && name.StartsWith("Player", StringComparison.OrdinalIgnoreCase) && name.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;

		public static Task<int> FreeTag(AppDbContext db, string name, Int64? exceptUserID = null, int? alsoAvoid = null) => s_rows.FreeTag(db, name, exceptUserID, alsoAvoid);

		internal static Task Reserve(AppDbContext db, Int64 userID, string name, int tag, DateTime now, bool take) => s_rows.Reserve(db, userID, name, tag, now, take);

		public static Task AssignNewUser(AppDbContext db, User user, int attempt = 1) => s_rows.AssignNewUser(db, user, attempt);

		internal static Task<bool> KeepImportedName(AppDbContext db, long userId) => s_rows.KeepImportedName(db, userId);

		public static Task<(bool Found, NameChange? Change)> Choose(AppDbContext db, Int64 userID, string name, string changedBy) => s_rows.Choose(db, userID, name, changedBy);

		public static Task<NameChange?> ResetName(AppDbContext db, Int64 userID, string changedBy) => s_rows.ResetName(db, userID, changedBy);

		public static Task<(LocalRenameOutcome Outcome, NameChange? Change)> Rename(AppDbContext db, Int64 userID, string name, string changedBy) => s_rows.Rename(db, userID, name, changedBy);

		public static Task<(string Name, int Tag)?> Get(AppDbContext db, Int64 userID) => s_rows.Get(db, userID);

		public static Task<Dictionary<Int64, (string Name, int Tag)>> GetBulk(AppDbContext db, IReadOnlyCollection<Int64> userIDs) => s_rows.GetBulk(db, userIDs);
	}
}
