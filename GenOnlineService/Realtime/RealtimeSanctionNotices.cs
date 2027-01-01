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
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Realtime
{
	// A test host has no lobbies to tell
	public sealed class RealtimeSanctionNotices(IDbContextFactory<AppDbContext> dbFactory, SessionRegistry sessions, RealtimeControl control, Names.LiveNames liveNames, LobbyManager? lobbies = null) : ISanctionNotices
	{
		public bool IsConnectedHere(long userID) => sessions.GetSharedDataForUser(userID) != null;

		public bool MayBeConnectedElsewhere => control.IsShared;

		public Task<bool> KickAsync(long userID, string? reason, bool confirmElsewhere) => ModerationManager.DisconnectUser(control, userID, EModerationAction.Kick, reason, confirmRemote: confirmElsewhere);

		public Task TellAsync(long userID, ModerationNoticeEvent notice) => RealtimeOut.User(userID).ModerationNotice(notice);

		// The lobby the player is in on this copy hears the change, other copies show it from their next lobby state
		public Task MuteChangedAsync(long userID, DateTime? mutedUntil)
		{
			Lobby? lobby = lobbies?.GetLobbies().FirstOrDefault(l => l.GetMemberFromUserID(userID) != null);
			return lobby == null ? Task.CompletedTask : RealtimeOut.Lobby(lobby.LobbyID).LobbyMemberMute(new LobbyMemberMuteEvent { LobbyId = lobby.LobbyID, UserId = userID, MutedUntil = mutedUntil });
		}

		public Task PostAsync(SanctionPlace place, long staff, long target, SanctionType type, long? durationS, bool lobbyLines) =>
			SanctionNotice.PostAsync(dbFactory, sessions, liveNames, lobbyLines ? lobbies : null, place, staff, target, type, durationS);
	}
}
