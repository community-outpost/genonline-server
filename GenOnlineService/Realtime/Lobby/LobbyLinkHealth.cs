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

namespace GenOnlineService
{
	using GenOnlineService.Realtime;

	public partial class Lobby
	{
		internal LinkHealthBoard LinkHealth { get; } = new LinkHealthBoard();

		// Health is a setup lobby feature: reports during a match are dropped
		internal Task ReportLinkHealthAsync(Int64 reporter, IEnumerable<LinkReport> links)
		{
			if (State != ELobbyState.GAME_SETUP && State != ELobbyState.COUNTDOWN)
			{
				return Task.CompletedTask;
			}

			HashSet<Int64> members = Members.Where(member => member.IsHuman()).Select(member => member.UserID).ToHashSet();
			DateTimeOffset now = Clock.GetUtcNow();
			if (LinkHealth.Report(reporter, LinkReports.Measures(links, reporter, members.Contains), now)
				&& LinkHealth.TakeBroadcast(members, now) is IReadOnlyList<PlayerHealth> players)
			{
				RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).LobbyHealth(new LobbyHealthEvent { LobbyId = LobbyID, Players = players }));
			}
			return Task.CompletedTask;
		}
	}
}
