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

using GenOnlineService.Catalog;
using GenOnlineService.Contracts;
using GenOnlineService.Rooms;

namespace GenOnlineService.Realtime
{
	public sealed class RealtimeBroadcastNotices : IBroadcastNotices
	{
		private static readonly ILogger s_log = AppLog.For(typeof(RealtimeBroadcastNotices));

		private readonly SessionRegistry m_sessions;
		private readonly RoomMembers m_members;

		public RealtimeBroadcastNotices(SessionRegistry sessions, RoomMembers members)
		{
			m_sessions = sessions;
			m_members = members;
		}

		// Staff text travels as a notice parameter; clients render it as an announcement
		public int Announce(string message)
		{
			int delivered = m_sessions.GetNumberOfUsersOnline();
			RealtimeOut.Fire(RealtimeOut.All.Notice(new NoticeEvent
			{
				Code = ErrorCodes.ServerAnnouncement,
				Params = new { Message = message }
			}));
			return delivered;
		}

		public void MotdChanged(string? template)
		{
			try
			{
				MotdUpdateEvent update = MotdUpdates.Build(template, m_sessions.GetNumberOfUsersOnline());
				foreach (UserSession session in m_sessions.AllSessions())
				{
					if (m_sessions.ConnectionOf(session) != null)
					{
						RealtimeOut.Fire(RealtimeOut.Session(m_sessions, session).MotdUpdate(update));
					}
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "MotdUpdate failed");
			}
		}

		public void ChatFilterChanged(string revision)
		{
			try
			{
				foreach (UserSession session in m_sessions.AllSessions())
				{
					RealtimeOut.Fire(RealtimeOut.Session(m_sessions, session).ChatFilterUpdate(new ChatFilterUpdateEvent { Revision = revision }));
				}
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "ChatFilterUpdate failed");
			}
		}

		public Task RoomsChangedAsync(RoomCatalogData catalog) => m_members.PublishRoomsAsync(catalog);
	}
}
