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
using GenOnlineService.Identity;
using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Rest
{
	// Lasting staff notes about a player; the caller has checked the permission
	public sealed class PlayerNoteService(IDbContextFactory<AppDbContext> dbFactory, PlayerCards cards, StaffRoleMap staffRoles, PlayerNoteRepository notes, UserRepository users, DisplayNameRepository names, RoleRepository roles)
	{
		public async Task<Result<PlayerNotesResponse>> ListAsync(long userID, long me, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			return Result.Success(await ListAsync(db, userID, me, cancellationToken));
		}

		// text is the checked text of PlayerNoteActions.Validate
		public async Task<Result<PlayerNotesResponse>> AddAsync(Database.ModerationActor actor, long userID, long me, string text, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			if (userID <= 0 || !await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			await notes.Add(db, actor, userID, me, text, DateTime.UtcNow);
			return Result.Success(await ListAsync(db, userID, me, cancellationToken));
		}

		public async Task<Failure?> RemoveAsync(Database.ModerationActor actor, long userID, long noteID, long me, CancellationToken cancellationToken)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			PlayerNote? note = await notes.Get(db, userID, noteID, cancellationToken);
			if (note == null)
			{
				return Result.NotFound("note");
			}
			if (!PlayerNoteActions.MayRemove(me, await RoleRules.RankAsync(staffRoles, roles, db, me), note.AuthorID, await RoleRules.RankAsync(staffRoles, roles, db, note.AuthorID)))
			{
				return Result.Fail(ErrorCodes.ModerationTargetOutranks);
			}
			return await notes.Remove(db, actor, userID, noteID, me, DateTime.UtcNow) ? null : Result.NotFound("note");
		}

		private async Task<PlayerNotesResponse> ListAsync(AppDbContext db, long userID, long me, CancellationToken cancellationToken)
		{
			List<PlayerNote> rows = await notes.List(db, userID, cancellationToken);
			HashSet<long> authors = rows.Select(n => n.AuthorID).ToHashSet();
			Dictionary<long, (string Name, int Tag)> authorNames = await names.GetBulk(db, authors);
			int myRank = await RoleRules.RankAsync(staffRoles, roles, db, me);
			Dictionary<long, int> ranks = new();
			foreach (long author in authors)
			{
				ranks[author] = await RoleRules.RankAsync(staffRoles, roles, db, author);
			}
			return new PlayerNotesResponse
			{
				Notes = rows.Select(n => new PlayerNoteView
				{
					Id = n.ID,
					Author = cards.StaffOf(n.AuthorID, authorNames),
					Text = n.Text,
					CreatedAt = DateTime.SpecifyKind(n.CreatedAt, DateTimeKind.Utc),
					CanRemove = PlayerNoteActions.MayRemove(me, myRank, n.AuthorID, ranks[n.AuthorID])
				}).ToArray()
			};
		}
	}
}
