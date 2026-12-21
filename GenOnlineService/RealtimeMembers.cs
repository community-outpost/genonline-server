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
	public static class RealtimeMembers
	{
		public static ClientType ClientOf(EUserSessionType sessionType) => sessionType switch
		{
			EUserSessionType.GameLauncher => ClientType.Launcher,
			EUserSessionType.ChatClient => ClientType.Chat,
			_ => ClientType.Game,
		};

		public static string NameOf(Int64 userID) => RealtimeOut.Sessions.GetSharedDataForUser(userID)?.m_strDisplayName ?? String.Empty;

		// The tag of an online user; 0 when offline or not known
		public static int TagOf(Int64 userID) => RealtimeOut.Sessions.GetSharedDataForUser(userID)?.m_NameTag ?? 0;

		// displayName and nameTag come from the database for users who may be offline; otherwise the online data is used
		public static Member Of(Int64 userID, string? displayName = null, ClientType? client = null, int? nameTag = null, bool real = false)
		{
			int tag = nameTag ?? (displayName == null ? TagOf(userID) : 0);
			(IReadOnlyList<string> badges, ClanRef? clan) = DisplayTagsOf(userID, real);
			return new Member
			{
				Id = userID,
				Name = displayName ?? NameOf(userID),
				Tag = tag > 0 ? Database.DisplayNames.FormatTag(tag) : null,
				Badges = badges,
				Client = client,
				Clan = clan
			};
		}

		// The one place that decides the badges and the clan players see for a user: an undercover user shows neither, to everyone including themself.
		// Staff tools ask for the real ones so moderation is never blind.
		public static (IReadOnlyList<string> Badges, ClanRef? Clan) DisplayTagsOf(Int64 userID, bool real = false) =>
			!real && UndercoverDirectory.Is(userID) ? ([], null) : (RealtimeBadges.For(userID), ClanDirectory.Of(userID));

		// The member of a staff tool, with the real clan and badges
		public static Member StaffOf(Int64 userID, IReadOnlyDictionary<long, (string Name, int Tag)> names) =>
			names.TryGetValue(userID, out (string Name, int Tag) stored) ? Of(userID, stored.Name, null, stored.Tag, real: true) : Of(userID, real: true);

		// A name looked up with RealtimeHub.NamesAsync; users not in it fall back to the online data
		public static Member Of(Int64 userID, IReadOnlyDictionary<long, (string Name, int Tag)> names) =>
			names.TryGetValue(userID, out (string Name, int Tag) stored) ? Of(userID, stored.Name, null, stored.Tag) : Of(userID);

		public static Member Of(UserSession session) => Of(session.m_UserID, null, ClientOf(session.GetSessionType())) with { Status = VisibleStatusOf(session.m_UserID) };

		public static PresenceStatus? VisibleStatusOf(Int64 userID)
		{
			PresenceStatus? status = RealtimeOut.Sessions.GetSharedDataForUser(userID)?.PresenceStatus;
			return status == PresenceStatus.Invisible ? null : status;
		}
	}
}
