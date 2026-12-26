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

namespace GenOnlineService.Realtime
{
	public static class RatingChanges
	{
		public static void Publish(long matchId, string game, IEnumerable<(long UserId, int Before, int After)> changes)
		{
			foreach ((long userId, int before, int after) in changes)
			{
				RealtimeOut.Fire(RealtimeOut.UserGame(userId).RatingChange(new RatingChangeEvent { MatchId = matchId, Game = game, Before = before, After = after }));
			}
		}
	}
}
