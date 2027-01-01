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

using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// Builds the member players and staff see for a user: the name, the role badges and the clan
	public sealed class PlayerCards(ClanDirectory clans, UndercoverDirectory undercover, StaffRoleMap staffRoles)
	{
		public static ClientType ClientOf(EUserSessionType sessionType) => sessionType switch
		{
			EUserSessionType.GameLauncher => ClientType.Launcher,
			EUserSessionType.ChatClient => ClientType.Chat,
			_ => ClientType.Game,
		};

		// displayName and nameTag as the caller looked them up
		public Member Of(Int64 userID, string displayName, ClientType? client = null, int? nameTag = null, bool real = false)
		{
			(IReadOnlyList<string> badges, ClanRef? clan) = DisplayTagsOf(userID, real);
			return new Member
			{
				Id = userID,
				Name = displayName,
				Tag = nameTag > 0 ? Database.DisplayNames.FormatTag(nameTag.Value) : null,
				Badges = badges,
				Client = client,
				Clan = clan
			};
		}

		// A player online on this copy, under the name of the session
		public Member Of(SessionRegistry sessions, Int64 userID, ClientType? client = null)
		{
			SharedUserData? online = sessions.GetSharedDataForUser(userID);
			return Of(userID, online?.m_strDisplayName ?? String.Empty, client, online?.m_NameTag);
		}

		public Member Of(SessionRegistry sessions, UserSession session) =>
			Of(sessions, session.m_UserID, ClientOf(session.GetSessionType())) with { Status = VisibleStatusOf(sessions, session.m_UserID) };

		// The one place that decides the badges and the clan players see for a user: an undercover user shows neither, to everyone including themself.
		// Staff tools ask for the real ones so moderation is never blind.
		public (IReadOnlyList<string> Badges, ClanRef? Clan) DisplayTagsOf(Int64 userID, bool real = false) =>
			!real && undercover.Is(userID) ? ([], null) : (RealtimeBadges.ForRoles(staffRoles.RolesOf(userID), staffRoles.Catalog), clans.Of(userID));

		// The member of a staff tool, with the real clan and badges
		public Member StaffOf(Int64 userID, IReadOnlyDictionary<long, (string Name, int Tag)> names) => Named(userID, names, real: true);

		public Member Of(Int64 userID, IReadOnlyDictionary<long, (string Name, int Tag)> names) => Named(userID, names, real: false);

		// A user who no longer exists has no name
		private Member Named(Int64 userID, IReadOnlyDictionary<long, (string Name, int Tag)> names, bool real) =>
			names.TryGetValue(userID, out (string Name, int Tag) stored) ? Of(userID, stored.Name, null, stored.Tag, real) : Of(userID, String.Empty, real: real);

		public static PresenceStatus? VisibleStatusOf(SessionRegistry sessions, Int64 userID)
		{
			PresenceStatus? status = sessions.GetSharedDataForUser(userID)?.PresenceStatus;
			return status == PresenceStatus.Invisible ? null : status;
		}
	}
}
