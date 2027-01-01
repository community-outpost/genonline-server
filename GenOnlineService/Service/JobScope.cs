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

namespace GenOnlineService.Service
{
	// Which copies of the service run a scheduled job. The timer checks only LeaseHolder.
	public enum JobScope
	{
		// Keeps this copy's own memory or readings up to date, so every copy runs it
		EveryCopy,
		// Works on the lobbies, queues and connections this copy holds, so a copy without any finds nothing to do
		OwnedState,
		// Runs on the copy that is connected to Discord, which the job checks itself
		BotConnection,
		// Runs on the copy that serves, checked before every run but not during it. A handover has two for a while: the old holder and the target.
		LeaseHolder
	}
}
