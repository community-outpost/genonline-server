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

using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace GenOnlineService.Rest
{
	// The suggestions of the staff top bar
	public sealed class StaffLookupService(IDbContextFactory<AppDbContext> dbFactory, StaffPlayerRepository lists, StaffMatchRepository matches, SessionRegistry sessions)
	{
		public async Task<StaffLookupResponse> LookupAsync(string term, bool antiCheat, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			Database.StaffPlayerLookup players = await lists.LookupAsync(db, term, antiCheat, utcNow, StaffLookupActions.MaxPlayers, cancellationToken);
			Database.StaffMatchRow? match = long.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out long matchID) && matchID > 0
				? await matches.OneAsync(db, matchID, antiCheat, cancellationToken)
				: null;

			StaffLookupPlayer PlayerOf(Database.StaffPlayerRow row)
			{
				Database.StaffPlayerFacts facts = players.Facts[row.ID];
				return new StaffLookupPlayer
				{
					Id = row.ID,
					Name = row.Name,
					Tag = PlayerTags.Of(row.NameTag),
					State = row.State,
					LastSignInAt = row.LastSignInAt,
					Online = sessions.GetSharedDataForUser(row.ID) != null,
					Banned = facts.Banned,
					Muted = facts.Muted,
					Flagged = facts.Flagged,
					Watched = players.Watched.Contains(row.ID),
					Matches = facts.Matches,
					Rating = facts.Rating
				};
			}

			return new StaffLookupResponse
			{
				IdPlayer = players.ByID is Database.StaffPlayerRow byID ? PlayerOf(byID) : null,
				Match = match == null ? null : StaffMatchActions.SummaryOf(match),
				Players = players.Named.Select(PlayerOf).ToArray(),
				MorePlayers = players.MoreNamed
			};
		}
	}
}
