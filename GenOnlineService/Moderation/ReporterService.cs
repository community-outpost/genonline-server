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

using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// The outcome of a player's own reports, and for reviewers how often their reports held up
	public sealed class ReporterService(IDbContextFactory<AppDbContext> dbFactory, ReporterRepository repository, UserRepository users)
	{
		public async Task<List<Database.ReporterReport>> MineAsync(long userID, CancellationToken cancellationToken = default)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			return await repository.Mine(db, userID, cancellationToken: cancellationToken);
		}

		public async Task<Result<ReporterScoreResponse>> ScoreAsync(long userID, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			Database.ReporterScore score = (await repository.For(db, [userID], cancellationToken)).GetValueOrDefault(userID);
			return Result.Success(new ReporterScoreResponse { ReporterScore = ReporterScoreView.Of(score) });
		}
	}
}
