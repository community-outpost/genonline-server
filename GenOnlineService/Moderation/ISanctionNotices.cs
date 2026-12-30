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

using GenOnlineService.Api;
using GenOnlineService.Contracts;
using GenOnlineService.Realtime;

namespace GenOnlineService
{
	// How a stored sanction reaches the connected players
	public interface ISanctionNotices
	{
		bool IsConnectedHere(long userID);

		// Whether other copies of the service may hold the player's connection
		bool MayBeConnectedElsewhere { get; }

		// Closes the player's connections, true when one was closed; confirmElsewhere waits for another copy to say so
		Task<bool> KickAsync(long userID, string? reason, bool confirmElsewhere);

		Task TellAsync(long userID, ModerationNoticeEvent notice);

		// The lobby the player is in shows the end of the mute, null when it ended
		Task MuteChangedAsync(long userID, DateTime? mutedUntil);

		// The public line where the staff member took the action; without lobbyLines a lobby or match gets none
		Task PostAsync(SanctionPlace place, long staff, long target, SanctionType type, long? durationS, bool lobbyLines);
	}
}
