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

namespace GenOnlineService.Realtime
{
	public static class CloseCodes
	{
		public const string SessionSuperseded = "session.superseded";
		public const string AuthRevoked = "auth.revoked";
		public const string ModerationKicked = "moderation.kicked";
		public const string ModerationBanned = "moderation.banned";
		public const string ServerRestarting = "server.restarting";
		public const string ServerSwitching = "server.switching";
		public const string ProtocolError = "protocol.error";

		public const string Unauthorized = "unauthorized";
		public const string SessionNotRegistered = "session.not_registered";
		public const string ServiceUnavailable = "service.unavailable";
	}
}
