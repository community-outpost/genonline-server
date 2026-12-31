using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

namespace GenOnlineService
{
	public sealed class ExternalLeaderboardPublicationWorker : BackgroundService
	{
		private static readonly TimeSpan c_PollInterval = TimeSpan.FromSeconds(1);
		// Longer than one publication with its HTTP timeouts, so a running attempt keeps its claim.
		private static readonly TimeSpan c_ClaimLease = TimeSpan.FromMinutes(5);
		private static readonly TimeSpan[] c_RetryDelays = new[]
		{
			TimeSpan.FromSeconds(2),
			TimeSpan.FromSeconds(4),
			TimeSpan.FromSeconds(15),
			TimeSpan.FromSeconds(30),
			TimeSpan.FromMinutes(1),
			TimeSpan.FromMinutes(2),
			TimeSpan.FromMinutes(2)
		};
		private const int c_MaxBatchSize = 8;

		private readonly IDbContextFactory<AppDbContext> _dbFactory;
		private readonly ILogger<ExternalLeaderboardPublicationWorker> _logger;
		private readonly SessionRegistry _sessions;
		private readonly MatchRepository _matches;
		private readonly MatchPublicationRepository _publications;
		private readonly RatingRepository _ratings;
		private readonly PlayerRatingService _currentRatings;
		private readonly Names.DisplayNameRepository _names;

		public ExternalLeaderboardPublicationWorker(IDbContextFactory<AppDbContext> dbFactory, ILogger<ExternalLeaderboardPublicationWorker> logger, SessionRegistry sessions, MatchRepository matches, MatchPublicationRepository publications, RatingRepository ratings, PlayerRatingService currentRatings, Names.DisplayNameRepository names)
		{
			_dbFactory = dbFactory;
			_logger = logger;
			_sessions = sessions;
			_matches = matches;
			_publications = publications;
			_ratings = ratings;
			_currentRatings = currentRatings;
			_names = names;
		}

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			bool reportedOff = false;
			while (!stoppingToken.IsCancellationRequested)
			{
				try
				{
					if (!ExternalLeaderboardsClient.IsConfigured())
					{
						if (!reportedOff)
						{
							_logger.LogWarning("External leaderboard publication is off: the ExternalLeaderboards section is not configured");
							reportedOff = true;
						}
					}
					else
					{
						reportedOff = false;
						int processed = await PublishPendingMatches(stoppingToken);
						if (processed > 0)
							continue;
					}
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "External leaderboard publication poll failed");
				}

				try
				{
					await Task.Delay(c_PollInterval, stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					break;
				}
			}
		}

		internal async Task<int> PublishPendingMatches(CancellationToken stoppingToken)
		{
			// Every service instance runs this worker. Each match is claimed before it is sent, so only one instance sends it.
			List<Database.ExternalPublicationWorkItem> pending;
			await using (AppDbContext db = await _dbFactory.CreateDbContextAsync(stoppingToken))
			{
				pending = await _publications.GetPendingExternalPublications(
					db,
					DateTime.UtcNow,
					c_MaxBatchSize,
					stoppingToken);
			}

			foreach (Database.ExternalPublicationWorkItem item in pending)
			{
				stoppingToken.ThrowIfCancellationRequested();

				bool claimed;
				await using (AppDbContext claimDb = await _dbFactory.CreateDbContextAsync(stoppingToken))
				{
					claimed = await _publications.ClaimExternalPublication(claimDb, item, DateTime.UtcNow, c_ClaimLease, stoppingToken);
				}
				if (!claimed)
				{
					continue;
				}

				try
				{
					await PublishItem(item, stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "External publication bookkeeping failed for match {MatchId}", item.MatchId);
					throw;
				}
			}

			await RecordBacklogAge(stoppingToken);
			return pending.Count;
		}

		// separate from publishing so a telemetry query failure never blocks it
		private async Task RecordBacklogAge(CancellationToken stoppingToken)
		{
			try
			{
				await using AppDbContext db = await _dbFactory.CreateDbContextAsync(stoppingToken);
				DateTime? oldest = await _publications.GetOldestUnpublishedMatchTime(db, stoppingToken);
				AppMetrics.RecordExternalPublicationBacklogAge(oldest is { } finishedAt ? DateTime.UtcNow - finishedAt : TimeSpan.Zero);
			}
			catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
			{
				_logger.LogWarning(ex, "External publication backlog age could not be read");
			}
		}

		private async Task PublishItem(
			Database.ExternalPublicationWorkItem item,
			CancellationToken stoppingToken)
		{
			try
			{
				MatchHistory_Entry? matchEntry;
				IReadOnlyDictionary<long, int> tags = new Dictionary<long, int>();
				await using (AppDbContext loadDb = await _dbFactory.CreateDbContextAsync(stoppingToken))
				{
					matchEntry = await _matches.LoadMatchHistoryEntryAsync(
						loadDb,
						item.MatchId,
						stoppingToken);
					if (matchEntry != null)
					{
						tags = (await _names.GetBulk(loadDb, Rest.MatchResponse.UserIdsOf(matchEntry).ToHashSet()))
							.ToDictionary(pair => pair.Key, pair => pair.Value.Tag);
					}
				}

				if (matchEntry == null)
					throw new InvalidOperationException($"MatchHistory entry not found for match ID {item.MatchId}.");

				// A match of a game that the external leaderboard no longer rates is dropped
				if (!MatchOutcomes.PublishesExternally(matchEntry.game, hasAi: false))
				{
					_logger.LogInformation("Match {MatchId} of game {Game} is not published to the external leaderboard, which does not rate that game", item.MatchId, matchEntry.game);
					await using AppDbContext skipDb = await _dbFactory.CreateDbContextAsync(stoppingToken);
					await _publications.MarkExternalPublicationSucceeded(skipDb, (ulong)item.MatchId, item.Attempt, stoppingToken);
					return;
				}

				string responseBody = await ExternalLeaderboardsClient.PostMatchResultAsync(matchEntry, tags, stoppingToken);
				try
				{
					if (matchEntry.game == ClientGames.ZeroHour)
						await ApplyRatingsResponse(matchEntry, responseBody, stoppingToken);
					else
						await RefreshRatings(matchEntry, stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Match {MatchId} was ingested, but its optional ratings response could not be applied", item.MatchId);
				}

				await using AppDbContext completionDb = await _dbFactory.CreateDbContextAsync(stoppingToken);
				await _publications.MarkExternalPublicationSucceeded(
					completionDb,
					(ulong)item.MatchId,
					item.Attempt,
					stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				_logger.LogWarning(ex, "Failed to publish match {MatchId} to the external leaderboard on attempt {Attempt}", item.MatchId, item.Attempt);
				await RecordFailure(item, ex, stoppingToken);
			}
		}

		// The ingest answer does not name its league, so the rating of any game but Zero Hour is read from that game's own address
		private async Task RefreshRatings(MatchHistory_Entry matchEntry, CancellationToken stoppingToken)
		{
			await using AppDbContext db = await _dbFactory.CreateDbContextAsync(stoppingToken);
			foreach (long userId in matchEntry.members.Where(member => member?.user_id > 0).Select(member => member!.Value.user_id))
			{
				stoppingToken.ThrowIfCancellationRequested();
				await _currentRatings.GetELOData(db, userId, matchEntry.game!);
			}
		}

		internal async Task ApplyRatingsResponse(
			MatchHistory_Entry matchEntry,
			string responseBody,
			CancellationToken stoppingToken)
		{
			long matchId = matchEntry.match_id;
			if (string.IsNullOrWhiteSpace(responseBody))
			{
				if (matchEntry.lobby_type == ELobbyType.QuickMatch)
					_logger.LogWarning("External Match Ingest response for QuickMatch {MatchId} contained no ratings body", matchId);
				return;
			}

			Dictionary<long, EloRefreshEntry>? ratings;
			try
			{
				ratings = ExternalLeaderboardsClient.ReadRatings(responseBody);
			}
			catch (JsonException ex)
			{
				_logger.LogError(ex, "External Match Ingest response for match {MatchId} could not be deserialized: {Excerpt}", matchId, ExternalLeaderboardsClient.ExcerptOf(responseBody));
				return;
			}

			if (ratings == null)
			{
				_logger.LogWarning("External Match Ingest response for match {MatchId} contained no ratings data", matchId);
				return;
			}

			HashSet<long> expectedPlayerIds = matchEntry.members
				.Where(member => member.HasValue)
				.Select(member => member.GetValueOrDefault().user_id)
				.ToHashSet();
			List<(long UserId, EloData Data)> pendingUpdates = new();

			foreach ((long userId, EloRefreshEntry updatedPlayer) in ratings)
			{
				if (!expectedPlayerIds.Contains(userId))
				{
					_logger.LogWarning("External Match Ingest response for match {MatchId} contained unexpected player ID {UserId}; skipping", matchId, userId);
					continue;
				}

				if (updatedPlayer?.overall == null || updatedPlayer.season == null)
				{
					_logger.LogWarning("External Match Ingest response for match {MatchId} contained incomplete ratings for player ID {UserId}; skipping", matchId, userId);
					continue;
				}

				pendingUpdates.Add((
					userId,
					new EloData(
						updatedPlayer.overall.rating,
						updatedPlayer.season.rating,
						updatedPlayer.overall.matches)));
			}

			if (pendingUpdates.Count == 0)
				return;

			List<(long UserId, EloData Data)> savedUpdates = new(pendingUpdates.Count);
			Dictionary<long, EloData> before = new();
			await using (AppDbContext db = await _dbFactory.CreateDbContextAsync(stoppingToken))
			{
				// Outside the transaction, where a failed read would also undo the save
				try
				{
					before = await _ratings.GetBulkELOData(db, pendingUpdates.Select(update => update.UserId).ToList(), ClientGames.ZeroHour);
				}
				catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
				{
					_logger.LogWarning(ex, "The ratings before match {MatchId} could not be read, so its players are not sent their rating change", matchId);
				}

				await using var transaction = await db.Database.BeginTransactionAsync(stoppingToken);
				foreach ((long userId, EloData data) in pendingUpdates)
				{
					bool saved = await _ratings.SaveExternalELOData(
						db,
						userId,
						data,
						stoppingToken);

					if (saved)
						savedUpdates.Add((userId, data));
					else
						_logger.LogWarning("External Match Ingest response for match {MatchId} referenced missing user ID {UserId}; skipping", matchId, userId);
				}

				await transaction.CommitAsync(stoppingToken);
			}

			// The external leaderboard answers with ratings for any Zero Hour match, and only a quick match counts as rated for the player
			if (matchEntry.lobby_type == ELobbyType.QuickMatch)
			{
				List<(long UserId, int Before, int After)> changes = new(savedUpdates.Count);
				foreach ((long userId, EloData data) in savedUpdates)
				{
					// Only a rating exactly one match older is the one before this match. A sign-in or an earlier attempt can store the new rating first
					if (before.TryGetValue(userId, out EloData? old) && old.NumMatches + 1 == data.NumMatches)
						changes.Add((userId, old.Rating, data.Rating));
					else
						_logger.LogInformation("The rating of player {UserId} before match {MatchId} is not known, so no rating change is sent", userId, matchId);
				}
				Realtime.RatingChanges.Publish(matchId, ClientGames.ZeroHour, changes);
			}

			foreach ((long userId, EloData data) in savedUpdates)
			{
				var sharedData = _sessions.GetSharedDataForUser(userId);
				if (sharedData?.GameStats == null)
					continue;

				sharedData.GameStats.EloRating = data.Rating;
				sharedData.GameStats.EloMatches = data.NumMatches;
				sharedData.GameStats.MonthlyEloRating = data.MonthlyRating;
			}
		}

		private async Task RecordFailure(
			Database.ExternalPublicationWorkItem item,
			Exception publicationException,
			CancellationToken stoppingToken)
		{
			bool retry = IsRetryable(publicationException) && item.Attempt <= c_RetryDelays.Length;
			DateTime? nextAttemptAt = retry
				? DateTime.UtcNow.Add(c_RetryDelays[item.Attempt - 1])
				: null;
			await using AppDbContext db = await _dbFactory.CreateDbContextAsync(stoppingToken);

			await _publications.MarkExternalPublicationFailed(
				db,
				(ulong)item.MatchId,
				item.Attempt,
				nextAttemptAt,
				publicationException.Message,
				stoppingToken);

			AppMetrics.RecordExternalPublicationFailure(retry ? "retrying" : "exhausted");
			if (!retry)
			{
				_logger.LogError(publicationException, "External publication for match {MatchId} stopped after {Attempt} attempts", item.MatchId, item.Attempt);
			}
		}

		private static bool IsRetryable(Exception exception)
		{
			if (exception is HttpRequestException httpException)
			{
				if (httpException.StatusCode is not HttpStatusCode status)
					return true;

				if ((int)status >= 400 && (int)status < 500)
					return status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

				return true;
			}

			// Database, configuration and other infrastructure failures are retried. Only
			// explicit permanent HTTP client errors stop immediately.
			return true;
		}
	}
}
