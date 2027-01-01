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

using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace GenOnlineService.Rules
{
	public sealed record RulePreviewHit(Int64 UserID, IReadOnlyList<string> Actions, string Facts);

	public sealed record RulePreviewResult(int Scanned, int Matched, bool Complete, bool TimedOut, IReadOnlyList<RulePreviewHit> Players);

	// Reads players in id order up to a row and a time limit, writes nothing and takes no action
	public sealed class RulePreview(IDbContextFactory<AppDbContext> dbFactory, RuleRepository repository, RuleFactSources sources)
	{
		public const int BatchSize = 200;

		public const int MaximumPlayers = 5000;
		public const int PageSize = 25;
		public static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(10);

		public async Task<RulePreviewResult> RunAsync(RuleDocument document, CancellationToken cancellationToken = default)
		{
			CompiledRule rule = CompiledRule.Compile(0, 0, RuleModes.Watch, document);
			string trigger = rule.Trigger;
			var watch = Stopwatch.StartNew();
			var hits = new List<RulePreviewHit>();
			int scanned = 0;
			int matched = 0;
			long after = 0;
			await using AppDbContext db = await dbFactory.CreateDbContextAsync(cancellationToken);
			DateTime now = DateTime.UtcNow;
			while (true)
			{
				List<long> ids = await repository.PlayersAfter(db, after, BatchSize, cancellationToken);
				if (ids.Count == 0)
				{
					return new RulePreviewResult(scanned, matched, Complete: true, TimedOut: false, hits);
				}
				foreach (long id in ids)
				{
					if (watch.Elapsed >= MaximumDuration)
					{
						return new RulePreviewResult(scanned, matched, Complete: false, TimedOut: true, hits);
					}
					if (scanned >= MaximumPlayers)
					{
						return new RulePreviewResult(scanned, matched, Complete: false, TimedOut: false, hits);
					}
					var facts = new RuleFacts(db, sources, RuleEvent.Of(trigger, id), now);
					RuleResult result = await rule.RunAsync(facts);
					scanned++;
					if (result.Actions.Count > 0)
					{
						matched++;
						if (hits.Count < PageSize)
						{
							hits.Add(new RulePreviewHit(id, result.Actions.Select(a => a.Action!).Distinct().ToList(), RuleRunner.FactsJson(facts, result)));
						}
					}
				}
				after = ids[^1];
			}
		}
	}

	public static class RuleSweepStates
	{
		public const string Running = "running";
		public const string Completed = "completed";
		public const string Cancelled = "cancelled";

		// This copy lost the realtime lease during the sweep, which stopped there
		public const string Interrupted = "interrupted";
		public const string Failed = "failed";
	}

	public sealed class RuleSweepProgress
	{
		public Int64 RuleID { get; init; }
		public int RuleVersion { get; init; }
		public string State { get; set; } = RuleSweepStates.Running;
		public int Total { get; init; }
		public int Scanned { get; set; }
		public int Matched { get; set; }
		public string StartedBy { get; init; } = String.Empty;
		public DateTime StartedAt { get; init; }
		public DateTime? FinishedAt { get; set; }
		internal CancellationTokenSource Cancel { get; } = new();
	}

	// The sweeps this copy runs, apart from the code that runs them so deleting a rule can ask too
	public sealed class RuleSweepBoard
	{
		private readonly ConcurrentDictionary<Int64, RuleSweepProgress> m_sweeps = new();

		// The rules whose sweep is starting, claimed before any await so two starts never both pass
		private readonly ConcurrentDictionary<Int64, byte> m_starting = new();

		// True while this copy runs or starts a sweep of the rule
		public bool IsActive(Int64 ruleID) => m_starting.ContainsKey(ruleID) || Get(ruleID)?.State == RuleSweepStates.Running;

		public RuleSweepProgress? Get(Int64 ruleID) => m_sweeps.TryGetValue(ruleID, out RuleSweepProgress? progress) ? progress : null;

		internal bool TryClaim(Int64 ruleID) => m_starting.TryAdd(ruleID, 0);

		internal void Release(Int64 ruleID) => m_starting.TryRemove(ruleID, out _);

		internal void Put(RuleSweepProgress progress) => m_sweeps[progress.RuleID] = progress;
	}

	// Runs only on the copy that holds the realtime lease, in batches, and can be cancelled; its progress lives on that copy
	public sealed class RuleSweeps(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, RuleRepository repository, RuleSweepBoard board, RuleRunner runner)
	{
		public const int BatchSize = 100;

		private static readonly ILogger s_log = AppLog.For(typeof(RuleSweeps));

		internal Func<bool> Serving { get; set; } = () => RealtimeFailover.Serving;

		internal Func<int, Task>? BeforeBatch { get; set; }

		public RuleSweepProgress? Get(Int64 ruleID) => board.Get(ruleID);

		public async Task<Result<RuleSweepProgress>> StartAsync(Database.ModerationActor actor, Int64 ruleID)
		{
			if (!Serving())
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.ServiceUnavailable);
			}
			if (!board.TryClaim(ruleID))
			{
				return Result.Fail(GenOnlineService.Rest.RestCodes.Conflict, new { What = "sweep" });
			}
			try
			{
				if (Get(ruleID) is RuleSweepProgress running && running.State == RuleSweepStates.Running)
				{
					return Result.Fail(GenOnlineService.Rest.RestCodes.Conflict, new { What = "sweep" });
				}
				return await StartClaimedAsync(actor, ruleID);
			}
			finally
			{
				board.Release(ruleID);
			}
		}

		private async Task<Result<RuleSweepProgress>> StartClaimedAsync(Database.ModerationActor actor, Int64 ruleID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			AutomatedRule? rule = await repository.GetAsync(db, ruleID);
			if (rule == null || rule.ArchivedAt != null)
			{
				return Result.NotFound("rule");
			}
			AutomatedRuleVersion version = (await repository.GetVersionAsync(db, ruleID, rule.CurrentVersion))!;
			CompiledRule compiled = CompiledRule.Compile(rule.ID, rule.CurrentVersion, rule.Mode, RuleDocuments.Deserialize(version.Document));
			var progress = new RuleSweepProgress
			{
				RuleID = ruleID,
				RuleVersion = rule.CurrentVersion,
				Total = await repository.PlayerCount(db),
				StartedBy = actor.Name,
				StartedAt = DateTime.UtcNow
			};
			await audit.AddAuditEntry(db, actor, RuleAudit.SweepStart, RuleAudit.TargetKind, ruleID, null, new { version = rule.CurrentVersion, mode = rule.Mode, players = progress.Total });
			board.Put(progress);
			_ = Task.Run(() => RunAsync(compiled, progress));
			return Result.Success(progress);
		}

		public async Task<Result<RuleSweepProgress>> CancelAsync(Database.ModerationActor actor, Int64 ruleID)
		{
			if (Get(ruleID) is not RuleSweepProgress progress)
			{
				return Result.NotFound("sweep");
			}
			if (progress.State == RuleSweepStates.Running)
			{
				await using AppDbContext db = await dbFactory.CreateDbContextAsync();
				progress.Cancel.Cancel();
				await audit.AddAuditEntry(db, actor, RuleAudit.SweepCancel, RuleAudit.TargetKind, ruleID, null, new { scanned = progress.Scanned, matched = progress.Matched });
			}
			return Result.Success(progress);
		}

		internal async Task WaitAsync(Int64 ruleID, TimeSpan timeout)
		{
			DateTime until = DateTime.UtcNow + timeout;
			while (Get(ruleID)?.State == RuleSweepStates.Running && DateTime.UtcNow < until)
			{
				await Task.Delay(10);
			}
		}

		private async Task RunAsync(CompiledRule rule, RuleSweepProgress progress)
		{
			CancellationToken cancel = progress.Cancel.Token;
			string final = RuleSweepStates.Completed;
			try
			{
				long after = 0;
				for (int batch = 0; ; batch++)
				{
					if (BeforeBatch != null)
					{
						await BeforeBatch(batch);
					}
					cancel.ThrowIfCancellationRequested();
					if (!Serving())
					{
						final = RuleSweepStates.Interrupted;
						return;
					}
					List<long> ids;
					await using (AppDbContext db = await dbFactory.CreateDbContextAsync(cancel))
					{
						ids = await repository.PlayersAfter(db, after, BatchSize, cancel);
					}
					if (ids.Count == 0)
					{
						return;
					}
					foreach (long id in ids)
					{
						cancel.ThrowIfCancellationRequested();
						progress.Matched += (await runner.ProcessAsync(RuleEvent.Of(RuleTriggers.Sweep, id), [rule], cancel)).Count;
						progress.Scanned++;
					}
					after = ids[^1];
				}
			}
			catch (OperationCanceledException)
			{
				final = RuleSweepStates.Cancelled;
			}
			catch (Exception ex)
			{
				final = RuleSweepStates.Failed;
				s_log.LogError(ex, "The sweep of automated rule {RuleId} failed", rule.RuleID);
			}
			finally
			{
				progress.FinishedAt = DateTime.UtcNow;
				progress.State = final;
			}
		}
	}
}
