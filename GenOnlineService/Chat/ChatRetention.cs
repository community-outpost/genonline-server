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

using Database;

namespace GenOnlineService
{
	// Removes what the chat keeps for a limited time, and the other records that expire with it. Open reports are never purged.
	public sealed class ChatRetention(ChatRepository messages, ReportRepository reports, GroupRepository groups, FeedbackRepository feedback, MatchEventRepository matchEvents, ConnectionReportRepository connections)
	{
		private const int FillBatchSize = 100;

		public async Task<ChatPurgeCounts> PurgeAsync(AppDbContext db, DateTime utcNow, CancellationToken cancellationToken = default)
		{
			DateTime messageCutoff = utcNow - Chat.MessageRetention;

			await FillReportsAfter(db, messageCutoff, utcNow, cancellationToken);

			return new ChatPurgeCounts(
				await messages.DeleteMessagesBefore(db, messageCutoff, cancellationToken),
				await messages.DeleteReadMarkersBefore(db, messageCutoff, cancellationToken),
				await reports.DeleteResolvedBefore(db, utcNow - Chat.ResolvedReportRetention, cancellationToken),
				await connections.PurgeExpired(db, utcNow, cancellationToken),
				await groups.PurgeExpiredInvites(db, utcNow, cancellationToken),
				await matchEvents.PurgeExpired(db, utcNow, cancellationToken),
				await feedback.PurgeExpired(db, utcNow, cancellationToken));
		}

		// Freezes the later messages of every open message report whose reported message is about to be purged, in batches by report id
		private async Task FillReportsAfter(AppDbContext db, DateTime messageCutoff, DateTime utcNow, CancellationToken cancellationToken)
		{
			long lastReportId = 0;
			while (true)
			{
				List<(PlayerReport Report, ChatMessage Message)> batch = await reports.OpenReportsOfMessagesBefore(db, messageCutoff, lastReportId, FillBatchSize, cancellationToken);
				if (batch.Count == 0)
				{
					return;
				}

				foreach ((PlayerReport report, ChatMessage message) in batch)
				{
					if (Chat.SnapshotAfterPending(report.Evidence))
					{
						List<ChatMessage> after = await messages.GetMessagesAfter(db, message, cancellationToken);
						await reports.SetEvidence(db, report.ID, Chat.EvidenceWithAfter(report.Evidence, after, utcNow), cancellationToken);
					}
				}

				lastReportId = batch[^1].Report.ID;
			}
		}
	}
}
