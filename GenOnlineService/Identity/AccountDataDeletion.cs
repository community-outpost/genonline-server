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

namespace GenOnlineService.Identity
{
	// The rows an erased account leaves in the chat, reports, matches, feedback and groups
	public sealed class AccountDataDeletion(ChatRepository messages, ReportRepository reports, FeedbackRepository feedback, GroupRepository groups, GroupChanges groupChanges, MatchEventRepository matchEvents, ConnectionReportRepository connections)
	{
		// Account deletion removes rows instead of anonymising: sent messages, read markers, resolved reports filed, group memberships and connection reports
		// Open reports keep their evidence until resolved, then the normal purge removes them
		// A group the user owned passes to its oldest officer or member, a group the user was alone in is deleted, and invites to and from the user go
		public async Task<int> DeleteAsync(AppDbContext db, long userId, CancellationToken cancellationToken = default)
		{
			// joins the caller's transaction (account erasure), else runs in its own
			await using var transaction = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;

			int removed = await messages.DeleteMessagesOf(db, userId, cancellationToken);
			removed += await messages.DeleteReadMarkersOf(db, userId, cancellationToken);
			removed += await reports.DeleteResolvedOf(db, userId, cancellationToken);
			removed += await connections.DeleteUserData(db, userId, cancellationToken);
			removed += await matchEvents.DeleteUserData(db, userId, cancellationToken);
			removed += await feedback.DeleteOf(db, userId, cancellationToken);
			removed += await groups.DeleteInvitesOf(db, userId, cancellationToken);

			foreach (long groupId in await groups.GroupIDsOf(db, userId, cancellationToken))
			{
				if ((await groupChanges.LeaveWithin(db, groupId, userId, cancellationToken)).WasMember)
				{
					removed++;
				}
			}

			if (transaction != null)
			{
				await transaction.CommitAsync(cancellationToken);
			}
			return removed;
		}
	}
}
