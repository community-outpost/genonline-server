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

using GenOnlineService.Names;

namespace GenOnlineService
{
	// The rules of groups as pure functions, so they are tested without a database
	public static class GroupRules
	{
		public const int DefaultClanMaxMembers = 25;
		public const int DefaultClanMaxOpenInvites = 25;
		public const int DefaultClanMinAccountAgeDays = 7;

		public const int DefaultGroupMaxMembers = 10;

		// Realtime:group_max_members, the most members of one group chat with the owner included
		public static int GroupMaxMembers => Math.Clamp(Program.g_Config?.GetSection("Realtime").GetValue("group_max_members", DefaultGroupMaxMembers) ?? DefaultGroupMaxMembers, 2, 50);

		// A staff group has no player limit worth a setting, its audience is the role holders
		public const int StaffGroupMaxMembers = 100;

		// Groups:clan_max_members, the default size limit of a new clan
		public static int ClanMaxMembers => Math.Clamp(Setting("clan_max_members", DefaultClanMaxMembers), 2, 1000);

		// Groups:clan_max_open_invites, the open invites one clan may hold
		public static int ClanMaxOpenInvites => Math.Clamp(Setting("clan_max_open_invites", DefaultClanMaxOpenInvites), 1, 1000);

		// Groups:clan_min_account_age_days, the age of an account that may create a clan
		public static int ClanMinAccountAgeDays => Math.Clamp(Setting("clan_min_account_age_days", DefaultClanMinAccountAgeDays), 0, 3650);

		private static int Setting(string key, int fallback) => Program.g_Config?.GetSection("Groups").GetValue(key, fallback) ?? fallback;

		// Words only staff and official teams may use as a clan tag, compared by look-alike key
		public static readonly IReadOnlyList<string> ReservedTagWords = new[] { "STAFF", "MOD", "MODS", "ADMIN", "GM", "DEV", "DEVS", "GO", "OWNER", "SYSTEM" };

		public static bool IsTagFormat(string? tag) =>
			tag != null && tag.Length >= Database.GroupStore.TagMinLength && tag.Length <= Database.GroupStore.TagMaxLength && NameProfile.IsValidTag(tag);

		// The keys a clan tag may not equal: the reserved words, every role name and every role tag
		public static IReadOnlySet<string> ReservedTagKeys(IEnumerable<(string Name, string? Tag)> roles)
		{
			HashSet<string> keys = new(StringComparer.Ordinal);
			foreach (string word in ReservedTagWords)
			{
				keys.Add(NameKey.Of(word));
			}
			foreach ((string name, string? tag) in roles)
			{
				keys.Add(NameKey.Of(name));
				if (!String.IsNullOrEmpty(tag))
				{
					keys.Add(NameKey.Of(tag));
				}
			}
			return keys;
		}

		// clan.tag_invalid for a tag of the wrong shape, clan.tag_reserved for a reserved one. The tag key is unique in the database, that check is clan.tag_taken.
		public static Failure? CheckTag(string? tag, IReadOnlySet<string> reservedKeys, bool unrestricted, Func<string, Failure?> textRefusal)
		{
			if (!IsTagFormat(tag))
			{
				return Result.Fail(ErrorCodes.ClanTagInvalid, new { Min = Database.GroupStore.TagMinLength, Max = Database.GroupStore.TagMaxLength });
			}
			// Punctuation around a reserved word does not make it a new tag
			string bare = new(tag!.Where(Char.IsLetterOrDigit).ToArray());
			if (!unrestricted && (reservedKeys.Contains(NameKey.Of(tag!)) || (bare.Length > 0 && reservedKeys.Contains(NameKey.Of(bare))) || textRefusal(tag!) != null))
			{
				return Result.Fail(ErrorCodes.ClanTagReserved);
			}
			return null;
		}

		public static string TagKeyOf(string tag) => NameKey.Of(tag);

		// An account whose created_at is the Unix epoch was carried over without a date and counts as old
		public static Failure? CheckAccountAge(DateTime createdAt, DateTime utcNow, int minDays)
		{
			return utcNow - createdAt >= TimeSpan.FromDays(minDays) ? null : Result.Fail(ErrorCodes.ClanAccountTooNew, new { Days = minDays });
		}

		public static bool IsValidDescription(string? description) =>
			description == null || (description.Length >= 1 && description.Length <= Database.GroupStore.DescriptionMaxLength && !description.Any(Char.IsControl)
				&& String.Equals(TextSanitizer.Clean(description, Database.GroupStore.DescriptionMaxLength), description, StringComparison.Ordinal));

		public static bool CanInvite(GroupRank rank) => rank >= GroupRank.Officer;

		// The owner kicks officers and members, an officer kicks members only, nobody kicks the owner
		public static bool CanKick(GroupRank actor, GroupRank target) => actor switch
		{
			GroupRank.Owner => target != GroupRank.Owner,
			GroupRank.Officer => target == GroupRank.Member,
			_ => false
		};

		// Which refusal an actor who may not kick gets: an officer or member needs the owner to act on an officer, a plain member is not an officer at all
		public static Failure KickRefusal(GroupRank actor) => Result.Fail(actor == GroupRank.Member ? ErrorCodes.GroupNotOfficer : ErrorCodes.GroupNotOwner);

		// Promoting and demoting only moves a member between member and officer, the owner changes through a transfer
		public static bool CanSetRank(GroupRank actor, GroupRank target) => actor == GroupRank.Owner && target != GroupRank.Owner;

		// The oldest officer, else the oldest member; rows are in join order by their id
		public static long? NextOwner(IEnumerable<(long UserID, GroupRank Rank, long RowID)> remaining)
		{
			var rows = remaining.Where(r => r.Rank != GroupRank.Owner).OrderByDescending(r => r.Rank).ThenBy(r => r.RowID).ToList();
			return rows.Count == 0 ? null : rows[0].UserID;
		}

		// A block is reported before a player already in a clan, and the open invite limit last. Players already invited or already members are skipped by the caller.
		public static Failure? CheckInvites(IReadOnlySet<long> blocked, IReadOnlySet<long> friends, IReadOnlySet<long> inAClan, IReadOnlySet<long> alreadyInvited, int openInvites, int maxOpen, IReadOnlyCollection<long> invitees)
		{
			if (invitees.Any(blocked.Contains))
			{
				return Result.Fail(ErrorCodes.SocialBlocked);
			}
			// a clan invite goes to friends of the inviter only, invites made before this rule stay valid
			if (!invitees.All(friends.Contains))
			{
				return Result.Fail(ErrorCodes.ClanInviteNotFriends);
			}
			if (invitees.Any(inAClan.Contains))
			{
				return Result.Fail(ErrorCodes.ClanAlreadyMember);
			}
			int added = invitees.Count(id => !alreadyInvited.Contains(id));
			return openInvites + added > maxOpen ? Result.Fail(ErrorCodes.GroupInviteLimit, new { Max = maxOpen }) : null;
		}

		public static int DefaultMemberLimit(GroupKind kind) => kind switch
		{
			GroupKind.Clan => ClanMaxMembers,
			GroupKind.Staff => StaffGroupMaxMembers,
			_ => GroupMaxMembers
		};

		public static int MemberLimitOf(ChatGroup group) => group.MemberLimit ?? DefaultMemberLimit(group.Kind);

		public static bool IsValidMemberLimit(int limit) => limit >= 2 && limit <= 1000;
	}
}
