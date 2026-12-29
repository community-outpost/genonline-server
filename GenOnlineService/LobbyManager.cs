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

using Amazon.S3.Model;
using Discord;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using GenOnlineService.Contracts;

namespace GenOnlineService
{
	internal static class FullMeshCheckProtocol
	{
		internal static bool MatchesCurrentAttempt(Int64 checkID, int attempt, Int64 currentCheckID, int currentAttempt)
		{
			return checkID == currentCheckID && attempt == currentAttempt;
		}

		internal static bool ShouldRetry(bool meshComplete, int currentAttempt, int maxAttempts)
		{
			return !meshComplete && currentAttempt < maxAttempts;
		}
	}

	internal static class FullMeshCheckSettings
	{
		internal static int AttemptWindowMs => Get("full_mesh_check_attempt_window_ms", 8000);

		internal static int SnapshotIntervalMs => Get("full_mesh_check_snapshot_interval_ms", 1000);

		internal static int RetryDelayMs => Get("full_mesh_check_retry_delay_ms", 3000);

		internal static int MaxAttempts => Get("full_mesh_check_max_attempts", 2);

		internal static int MaxDurationMs => (AttemptWindowMs * MaxAttempts) + (RetryDelayMs * (MaxAttempts - 1));

		private static int Get(string key, int defaultValue)
		{
			int value = Program.g_Config?.GetSection("Core").GetValue(key, defaultValue) ?? defaultValue;
			return value > 0 ? value : defaultValue;
		}
	}

	internal static class HandoverSignallingSettings
	{
		private const int DefaultGraceMs = 2000;

		internal static int GraceMs
		{
			get
			{
				int value = Program.g_Config?.GetSection("Realtime:failover").GetValue("handover_signalling_grace_ms", DefaultGraceMs) ?? DefaultGraceMs;
				return value > 0 ? value : DefaultGraceMs;
			}
		}
	}

	public partial class Lobby
	{
		private static readonly ILogger s_log = AppLog.For(typeof(Lobby));

		// The clock of the handover signalling grace and the game connection StartSignalling goes to, replaced by tests
		internal TimeProvider Clock { get; set; } = TimeProvider.System;
		internal Func<LobbyMember, IRealtimeClient> GameClientOf { get; set; } = RealtimeLobbies.GameOf;

		public Int64 LobbyID { get; private set; } = -1;
		public Int64 Owner { get; private set; } = -1;
		public string Name { get; private set; } = "";
		public ELobbyState State
		{
			get;
			private set
			{
				if (value == ELobbyState.INGAME && field != ELobbyState.INGAME)
				{
					TimeStarted = DateTime.UtcNow;
				}
				field = value;
			}
		} = ELobbyState.UNKNOWN;

		// When the newest match of this lobby started, null before the first
		public DateTime? TimeStarted { get; private set; }
		public string MapName { get; private set; } = "";
		public string MapPath { get; private set; } = "";

		// the map path exactly as the host sent it, the service never rewrites what clients see
		public string MapPathWire { get; private set; } = "";
		public bool IsMapOfficial { get; private set; } = false;
		public UInt64 MatchID { get; private set; } = 0;

		public DateTime TimeCreated { get; private set; } = DateTime.UtcNow;

		// Only written while holding m_LobbyGate; read lock-free by the per-tick early-out in
		// ProcessPendingFullMeshConnectivityChecks, hence the backing field + Volatile access.
		private bool m_PendingFullMeshConnectivityChecks = false;

		[JsonIgnore]
		public bool PendingFullMeshConnectivityChecks
		{
			get => Volatile.Read(ref m_PendingFullMeshConnectivityChecks);
			private set => Volatile.Write(ref m_PendingFullMeshConnectivityChecks, value);
		}

		[JsonIgnore]
		public Int64 TimeStartFullMeshChecks { get; private set; } = -1;

		// Single per-lobby exclusive gate for every mutation of this lobby's Members/Owner, slot
		// state/fields, ready state, and mesh-check state. Everything that used to be split across
		// g_SlotLock (slots) and m_FullMeshCheckLock (mesh-check fields) now goes through this one
		// SemaphoreSlim, so there is exactly one lock to reason about and no lock-ordering hazard
		// between the two. It is NOT reentrant: a callback passed to RunExclusiveAsync must never
		// call back into RunExclusiveAsync on this same lobby, or it will deadlock - callers that are
		// already inside a callback (e.g. DoHostMigration, called from RemoveMemberAsync's callback) must
		// mutate state directly instead. Sending a websocket message from inside a callback is safe:
		// RealtimeOut.Fire only starts the send without awaiting it (a non-blocking
		// TryWrite) - it never performs real network I/O itself, so it cannot block while the gate is
		// held.
		private readonly SemaphoreSlim m_LobbyGate = new SemaphoreSlim(1, 1);

		private long m_JoinCounter;

#if DEBUG
		// Debug-only reentrancy guard. AsyncLocal flows through the awaited async chain (and into
		// fire-and-forget children too, since ExecutionContext is captured when they're created), so
		// a callback that calls back into RunExclusiveAsync on this same lobby - the exact bug class
		// HOST_ACTION_KICK_USER hit - throws immediately here instead of deadlocking (if awaited) or
		// silently racing (if not). Cheap enough to leave on for tests; compiled out of Release.
		private readonly AsyncLocal<bool> m_bGateHeldInThisFlow = new();
#endif

		public async Task RunExclusiveAsync(Func<Task> action)
		{
#if DEBUG
			if (m_bGateHeldInThisFlow.Value)
			{
				throw new InvalidOperationException(
					$"Lobby {LobbyID}: RunExclusiveAsync was re-entered on the same lobby within the same async flow. " +
					"This gate is not reentrant and a nested call would deadlock (or race, if not awaited) in Release.");
			}
#endif
			await m_LobbyGate.WaitAsync();
#if DEBUG
			m_bGateHeldInThisFlow.Value = true;
#endif
			try
			{
				await action();
			}
			finally
			{
#if DEBUG
				m_bGateHeldInThisFlow.Value = false;
#endif
				m_LobbyGate.Release();
			}
		}

		public async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action)
		{
#if DEBUG
			if (m_bGateHeldInThisFlow.Value)
			{
				throw new InvalidOperationException(
					$"Lobby {LobbyID}: RunExclusiveAsync was re-entered on the same lobby within the same async flow. " +
					"This gate is not reentrant and a nested call would deadlock (or race, if not awaited) in Release.");
			}
#endif
			await m_LobbyGate.WaitAsync();
#if DEBUG
			m_bGateHeldInThisFlow.Value = true;
#endif
			try
			{
				return await action();
			}
			finally
			{
#if DEBUG
				m_bGateHeldInThisFlow.Value = false;
#endif
				m_LobbyGate.Release();
			}
		}

		[JsonIgnore]
		public bool? LastFullMeshConnectivityCheckOutcome { get; private set; } = null;

		[JsonIgnore]
		public int FullMeshCheckAttempt { get; private set; } = 0;

		[JsonIgnore]
		public Int64 FullMeshCheckID { get; private set; } = 0;

		[JsonIgnore]
		private Int64 m_TimeToRetryFullMeshChecks = -1;

		[JsonIgnore]
		private Int64 m_TimeNextFullMeshSnapshotRequest = -1;

		[JsonIgnore]
		private Dictionary<Int64, HashSet<Int64>> m_FullMeshConnecting = new();

		// per reporter, the peers it is connected to but has not yet exchanged match keys with
		[JsonIgnore]
		private Dictionary<Int64, HashSet<Int64>> m_FullMeshAwaitingKeys = new();

		private static Int64 s_NextFullMeshCheckID = ProcessCounterStart();

		[JsonIgnore]
		public ConcurrentDictionary<Int64, ConcurrentList<Int64>> FullMeshConnectivityChecks { get; set; } = new();


		// AC Probes
		[JsonIgnore]
		ConcurrentDictionary<Int64, int> m_dictProbe1_Sent = new();

		[JsonIgnore]
		ConcurrentDictionary<Int64, int> m_dictProbe2_Sent = new();

		[JsonIgnore]
		ConcurrentDictionary<Int64, int> m_dictProbe1_Received = new();

		[JsonIgnore]
		ConcurrentDictionary<Int64, int> m_dictProbe2_Received = new();
		public void RegisterProbeSent_Type1(Int64 userID)
		{
			// AddOrUpdate is atomic; the previous check-then-write on the dictionary indexer
			// could lose an increment when two probes for the same user race.
			m_dictProbe1_Sent.AddOrUpdate(userID, 1, (_, count) => count + 1);
		}

		public void RegisterProbeSent_Type2(Int64 userID)
		{
			m_dictProbe2_Sent.AddOrUpdate(userID, 1, (_, count) => count + 1);
		}

		public void RegisterProbeResponse_Type1(Int64 userID)
		{
			m_dictProbe1_Received.AddOrUpdate(userID, 1, (_, count) => count + 1);
		}

		public void RegisterProbeResponse_Type2(Int64 userID)
		{
			m_dictProbe2_Received.AddOrUpdate(userID, 1, (_, count) => count + 1);
		}

		[JsonIgnore]
		private readonly ConcurrentDictionary<string, Int64> m_PendingProbes = new(StringComparer.Ordinal);

		[JsonIgnore]
		private readonly ConcurrentDictionary<string, Int64> m_PendingScans = new(StringComparer.Ordinal);

		private static Int64 s_NextProbeID = ProcessCounterStart();

		private static string NextProbeID(string prefix) => $"{prefix}-{Interlocked.Increment(ref s_NextProbeID)}";

		public bool CompleteProbe(Int64 userID, string probeID)
		{
			if (!m_PendingProbes.TryRemove(new KeyValuePair<string, Int64>(probeID, userID)))
			{
				return false;
			}
			RegisterProbeResponse_Type1(userID);
			return true;
		}

		private sealed class ContentRound
		{
			public required Int64 Deadline { get; init; }
			public required Dictionary<string, Int64> Asked { get; init; }
			public ConcurrentDictionary<Int64, string> Answers { get; } = new();
		}

		private ContentRound? m_ContentRound;
		private Int64 m_NextContentProbe;

		public bool CompleteContentProbe(Int64 userID, string probeID, string hash)
		{
			ContentRound? round = m_ContentRound;
			if (round == null || !round.Asked.TryGetValue(probeID, out Int64 asked) || asked != userID || hash.Length > ContentProbe.MaxHashLength)
			{
				return false;
			}
			return round.Answers.TryAdd(userID, hash);
		}

		private async Task TickContentProbes(Int64 now)
		{
			IConfiguration? ac = Program.g_Config?.GetSection("AC");
			ContentRound? round = m_ContentRound;
			if (round != null)
			{
				if (now >= round.Deadline || round.Asked.Values.All(round.Answers.ContainsKey))
				{
					m_ContentRound = null;
					await FinishContentRound(round);
				}
				return;
			}

			if (!ContentProbe.Enabled(ac))
			{
				return;
			}
			if (m_NextContentProbe == 0)
			{
				m_NextContentProbe = now + ContentProbe.NextDelayMs(ContentProbe.IntervalMs(ac), Random.Shared);
			}
			if (now < m_NextContentProbe)
			{
				return;
			}
			m_NextContentProbe = now + ContentProbe.NextDelayMs(ContentProbe.IntervalMs(ac), Random.Shared);

			ContentProbeSelector selector = ContentProbe.Pick(ContentProbe.Tables(ac), Random.Shared);
			string nonce = ContentProbe.NewNonce();
			Dictionary<string, Int64> asked = new(StringComparer.Ordinal);
			List<(UserSession Session, string ProbeID)> targets = new();
			foreach (LobbyMember member in Members)
			{
				if (member.IsHuman() && member.GetSession().TryGetTarget(out UserSession? session) && session != null)
				{
					string probeID = NextProbeID("c");
					asked[probeID] = member.UserID;
					targets.Add((session, probeID));
				}
			}
			if (asked.Count == 0)
			{
				return;
			}

			m_ContentRound = new ContentRound { Deadline = now + ContentProbe.TimeoutMs, Asked = asked };
			foreach ((UserSession session, string probeID) in targets)
			{
				RealtimeOut.Fire(RealtimeOut.Session(session).ContentProbeRequest(new ContentProbeRequestEvent { ProbeId = probeID, Nonce = nonce, Selector = selector }));
			}
		}

		private async Task FinishContentRound(ContentRound round)
		{
			// Members who left are not judged, they cannot answer
			Int64[] asked = round.Asked.Values.Where(user => GetMemberFromUserID(user) != null).ToArray();
			var flags = ContentProbe.Verdicts(asked, round.Answers);
			if (flags.Count == 0)
			{
				return;
			}

			using var scope = ServiceLocator.Services.CreateScope();
			var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
			await using var db = await factory.CreateDbContextAsync();
			foreach ((Int64 userID, string reason) in flags)
			{
				await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userID, MatchID, reason);
			}
		}

		public bool CompleteModuleScan(Int64 userID, string scanID)
		{
			if (!m_PendingScans.TryRemove(new KeyValuePair<string, Int64>(scanID, userID)))
			{
				return false;
			}
			RegisterProbeResponse_Type2(userID);
			return true;
		}

		public async Task RegisterProbeResponse_Malformed_Type2(Int64 userID)
		{
			// register immediately
			using var scope = ServiceLocator.Services.CreateScope();
			var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
			await using var db = await factory.CreateDbContextAsync();
			await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userID, MatchID, "Malformed probe response (Type 2)");
		}

		// End AC Probes
		private sealed record MeshParticipant(LobbyMember Member, UserSession Session, RealtimeConnection? Socket);
		private Dictionary<long, MeshParticipant> m_MeshParticipants = new();
		private MeshParticipant? m_MeshHost;
		private long m_MembershipVersion;
		private long m_MembershipVersionAtMeshCheckStart;
		[JsonIgnore]
		public string? LastFullMeshCheckFailureReason { get; private set; }

		public Task<long> StartMeshCheckAsync(UserSession? requester = null, RealtimeConnection? socket = null)
		{
			return RunExclusiveAsync(() =>
			{
				var host = GetMemberFromUserID(Owner);
				if (State != ELobbyState.GAME_SETUP || host == null || !host.GetSession().TryGetTarget(out var hostSession)
					|| (requester != null && (!ReferenceEquals(hostSession, requester)
						|| !ReferenceEquals(m_sessions.GetWebSocketForSession(requester), socket))))
					return Task.FromResult(0L);

				if (requester != null)
				{
					foreach (var member in Members)
						if (member.SlotState == EPlayerType.SLOT_OPEN) member.SetPlayerSlotState(EPlayerType.SLOT_CLOSED);
					DirtyRetransmit();
				}
				BeginMeshCheckLocked();
				if (EnsureMeshCheckIsCurrentLocked()) SendFullMeshConnectivityCheckRequestToMembers();
				return Task.FromResult(FullMeshCheckID);
			});
		}

		private void BeginMeshCheckLocked()
		{
			FullMeshCheckID = Interlocked.Increment(ref s_NextFullMeshCheckID);
			FullMeshCheckAttempt = 1;
			m_MembershipVersionAtMeshCheckStart = m_MembershipVersion;
			m_MeshParticipants = new();
			foreach (var member in Members.Where(member => member.IsHuman()))
				if (member.GetSession().TryGetTarget(out var session))
					m_MeshParticipants[member.UserID] = new(member, session, m_sessions.GetWebSocketForSession(session));
			m_MeshHost = m_MeshParticipants.GetValueOrDefault(Owner);
			m_TimeToRetryFullMeshChecks = -1;
			LastFullMeshConnectivityCheckOutcome = null;
			LastFullMeshCheckFailureReason = null;
			BeginFullMeshConnectivityCheckAttempt();
		}

		private enum EStartPhase { None, MeshCheck, Countdown }

		internal const int StartCountdownMs = 5000;

		private volatile EStartPhase m_StartPhase = EStartPhase.None;
		private Int64 m_TimeCountdownEnds = -1;

		internal enum EStartResult { Begun, AlreadyStarted, NotReady, NotHost, NotMember }

		internal Task<(EStartResult Result, IReadOnlyList<Int64> Missing)> BeginStartAsync(Int64 requesterID) => RunExclusiveAsync(() =>
		{
			IReadOnlyList<Int64> none = Array.Empty<Int64>();
			if (GetMemberFromUserID(requesterID) == null) return Task.FromResult((EStartResult.NotMember, none));
			if (Owner != requesterID) return Task.FromResult((EStartResult.NotHost, none));
			if (State != ELobbyState.GAME_SETUP) return Task.FromResult((EStartResult.AlreadyStarted, none));
			IReadOnlyList<Int64> notReady = Members.Where(member => member.IsHuman() && member.UserID != Owner && !member.IsReady).Select(member => member.UserID).ToArray();
			if (notReady.Count > 0) return Task.FromResult((EStartResult.NotReady, notReady));

			State = ELobbyState.COUNTDOWN;
			m_StartPhase = EStartPhase.MeshCheck;
			DirtyRetransmitLobbyList();
			s_log.LogInformation("Lobby {LobbyId}: start requested, running the mesh check", LobbyID);
			BeginMeshCheckLocked();
			if (EnsureMeshCheckIsCurrentLocked()) SendFullMeshConnectivityCheckRequestToMembers();
			return Task.FromResult((EStartResult.Begun, none));
		});

		internal void CancelStartForSettingsChangeLocked()
		{
			if (m_StartPhase != EStartPhase.None) CancelStartLocked(CountdownCancelReason.SettingsChanged);
		}

		private void ResetStartLocked(string reason)
		{
			m_StartPhase = EStartPhase.None;
			m_TimeCountdownEnds = -1;
			m_RestoredCountdown = false;
			PendingFullMeshConnectivityChecks = false;
			TimeStartFullMeshChecks = -1;
			m_TimeToRetryFullMeshChecks = -1;
			LastFullMeshConnectivityCheckOutcome = false;
			LastFullMeshCheckFailureReason = reason;
			State = ELobbyState.GAME_SETUP;
			DirtyRetransmitLobbyList();
		}

		private void CancelStartLocked(CountdownCancelReason reason, IReadOnlyList<Int64>? missing = null)
		{
			s_log.LogInformation("Lobby {LobbyId}: start cancelled ({Reason})", LobbyID, reason);
			ResetStartLocked(reason.ToString());
			RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).CountdownCancelled(new CountdownCancelledEvent { LobbyId = LobbyID, Reason = reason, Missing = missing }));
		}

		private void FailStartMeshCheckLocked(List<MeshPair> missing)
		{
			s_log.LogInformation("Lobby {LobbyId}: start refused, mesh check incomplete", LobbyID);
			ResetStartLocked("mesh_incomplete");
			RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).CountdownCancelled(new CountdownCancelledEvent { LobbyId = LobbyID, Reason = CountdownCancelReason.MeshIncomplete, Missing = ToUserIDs(missing) }));
		}

		private void BeginCountdownLocked()
		{
			m_StartPhase = EStartPhase.Countdown;
			m_TimeCountdownEnds = Environment.TickCount64 + StartCountdownMs;
			MarkLiveDirty();
			m_TimeNextFullMeshSnapshotRequest = Environment.TickCount64 + FullMeshCheckSettings.SnapshotIntervalMs;
			s_log.LogInformation("Lobby {LobbyId}: mesh check complete, countdown started", LobbyID);
			RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).CountdownStarted(new CountdownStartedEvent { LobbyId = LobbyID, DurationS = (StartCountdownMs + 999) / 1000 }));
		}

		private static IReadOnlyList<Int64> ToUserIDs(IEnumerable<MeshPair> missing) => missing
			.SelectMany(pair => new[] { pair.SourceUserId, pair.TargetUserId })
			.Distinct()
			.OrderBy(userID => userID)
			.ToArray();

		public async Task ProcessStartCountdown()
		{
			if (m_StartPhase != EStartPhase.Countdown) return;

			bool bStart = await RunExclusiveAsync(() =>
			{
				// a countdown restored after a failover has no mesh check to watch, it only runs to its deadline
				if (m_StartPhase != EStartPhase.Countdown || (!m_RestoredCountdown && !EnsureMeshCheckIsCurrentLocked())) return Task.FromResult(false);
				if (Environment.TickCount64 >= m_TimeCountdownEnds)
				{
					m_StartPhase = EStartPhase.None;
					m_TimeCountdownEnds = -1;
					m_RestoredCountdown = false;
					State = ELobbyState.INGAME;
					DirtyRetransmitLobbyList();
					return Task.FromResult(true);
				}
				if (!m_RestoredCountdown && Environment.TickCount64 >= m_TimeNextFullMeshSnapshotRequest)
				{
					m_TimeNextFullMeshSnapshotRequest = Environment.TickCount64 + FullMeshCheckSettings.SnapshotIntervalMs;
					SendFullMeshConnectivityCheckRequestToMembers();
				}
				return Task.FromResult(false);
			});

			if (bStart)
			{
				await OnStateUpdated(ELobbyState.INGAME);
				await BroadcastStartGameAsync();
			}
		}

		public async Task BroadcastStartGameAsync()
		{
			IReadOnlyDictionary<string, string> matchKeys = await InitializeMatchRefereeAsync();
			Dictionary<Int64, string?> screenshotURLs = new();
			foreach (LobbyMember lobbyMember in Members)
			{
				if (lobbyMember.IsHuman())
				{
					string? screenshotURL = await S3CredentialManager.GetPresignedURL(EMetadataFileType.FILE_TYPE_SCREENSHOT, EScreenshotType.SCREENSHOT_TYPE_LOADSCREEN, MatchID, lobbyMember.UserID, lobbyMember.SlotIndex, TimeCreated);
					screenshotURLs[lobbyMember.UserID] = String.IsNullOrEmpty(screenshotURL) ? null : screenshotURL;
				}
			}

			// LobbyState carries the same start data, so a member who misses GameStart still starts
			long matchId = (long)MatchID;
			HashSet<long> refereePlayers = Members.Where(member => member.IsHuman() && member.Side != ClientFeatures.ObserverSide)
				.Select(member => member.UserID).ToHashSet();
			long[] refereeOrder = RefereeOrder.Rank(refereePlayers, LinkHealth.RefereeMeasures(refereePlayers, Clock.GetUtcNow()), matchId).ToArray();
			m_StartData = new LobbyStartData(matchId, RNGSeed, screenshotURLs, refereeOrder, matchKeys);
			foreach (LobbyMember lobbyMember in Members)
			{
				if (lobbyMember.GetSession().TryGetTarget(out UserSession? sess) && sess != null)
				{
					RealtimeOut.Fire(RealtimeOut.Session(sess).GameStart(new GameStartEvent
					{
						LobbyId = LobbyID,
						MatchId = (long)MatchID,
						RefereeOrder = refereeOrder,
						MatchKeys = matchKeys,
						RngSeed = RNGSeed,
						ScreenshotUrl = screenshotURLs.GetValueOrDefault(lobbyMember.UserID)
					}));
				}
			}
			DirtyRetransmit();
		}

		internal LobbyStart? StartFor(Int64 userID)
		{
			LobbyStartData? start = m_StartData;
			if (start == null || (State != ELobbyState.INGAME && State != ELobbyState.COMPLETE))
			{
				return null;
			}
			return new LobbyStart { MatchId = start.MatchId, RefereeOrder = start.RefereeOrder, RngSeed = start.RngSeed, ScreenshotUrl = start.ScreenshotURLs.GetValueOrDefault(userID), MatchKeys = start.MatchKeys };
		}

		private bool IsCurrentMeshParticipant(MeshParticipant participant) =>
			ReferenceEquals(GetMemberFromUserID(participant.Session.m_UserID), participant.Member)
			&& participant.Member.GetSession().TryGetTarget(out var session) && ReferenceEquals(session, participant.Session)
			&& !session.IsRetired && participant.Socket?.IsOpen == true
			&& ReferenceEquals(m_sessions.GetWebSocketForSession(session), participant.Socket);

		private bool EnsureMeshCheckIsCurrentLocked()
		{
			if (FullMeshCheckID == 0) return false;
			string? reason = State != ELobbyState.GAME_SETUP && State != ELobbyState.COUNTDOWN ? "lobby_state_changed"
				: m_MembershipVersion != m_MembershipVersionAtMeshCheckStart
				|| m_MeshParticipants.Count != GetNumberOfHumans() ? "membership_changed"
				: m_MeshParticipants.Values.Any(participant => !IsCurrentMeshParticipant(participant)) ? "session_changed"
				: m_MeshHost == null || Owner != m_MeshHost.Session.m_UserID ? "host_changed" : null;
			if (reason == null) return true;
			InvalidateMeshCheck(reason);
			return false;
		}

		private void InvalidateMeshCheck(string reason)
		{
			if (m_StartPhase != EStartPhase.None) CancelStartLocked(CountdownCancelReason.PlayerLeft);
			else if (PendingFullMeshConnectivityChecks) CompleteMeshCheck(false, reason, new());
			else if (FullMeshCheckID != 0)
			{
				LastFullMeshConnectivityCheckOutcome = false;
				LastFullMeshCheckFailureReason = reason;
			}
		}

		internal Task InvalidateMeshForSessionAsync(UserSession session) => RunExclusiveAsync(() =>
		{
			if (m_MeshParticipants.Values.Any(participant => ReferenceEquals(participant.Session, session)))
				InvalidateMeshCheck("session_changed");
			return Task.CompletedTask;
		});

		public Task<bool?> GetValidatedMeshCheckResultAsync(long checkID) => RunExclusiveAsync(() =>
		{
			EnsureMeshCheckIsCurrentLocked();
			return Task.FromResult(checkID == FullMeshCheckID && checkID != 0
				? LastFullMeshConnectivityCheckOutcome : (bool?)false);
		});

		private void CompleteMeshCheck(bool success, string? reason, List<MeshPair> missing)
		{
			if (!PendingFullMeshConnectivityChecks) return;
			PendingFullMeshConnectivityChecks = false;
			TimeStartFullMeshChecks = -1;
			m_TimeToRetryFullMeshChecks = -1;
			LastFullMeshConnectivityCheckOutcome = success;
			LastFullMeshCheckFailureReason = reason;
			if (m_StartPhase == EStartPhase.MeshCheck)
			{
				if (success) BeginCountdownLocked();
				else FailStartMeshCheckLocked(missing);
				return;
			}
			if (m_MeshHost == null || Owner != m_MeshHost.Session.m_UserID || !IsCurrentMeshParticipant(m_MeshHost)) return;
			RealtimeOut.Fire(RealtimeOut.Session(m_MeshHost.Session).MeshCheckResult(new MeshCheckResultEvent
			{
				MeshCheckId = FullMeshCheckID,
				Attempt = FullMeshCheckAttempt,
				Complete = success,
				Reason = reason ?? string.Empty,
				Missing = missing
			}));
		}

		private void BeginFullMeshConnectivityCheckAttempt()
		{
			PendingFullMeshConnectivityChecks = true;
			FullMeshConnectivityChecks = new();
			m_FullMeshConnecting = new();
			m_FullMeshAwaitingKeys = new();
			TimeStartFullMeshChecks = Environment.TickCount64;
			m_TimeNextFullMeshSnapshotRequest = TimeStartFullMeshChecks + FullMeshCheckSettings.SnapshotIntervalMs;
		}

		private bool IsFullMeshPairStillConnecting(Int64 userA, Int64 userB)
		{
			return (m_FullMeshConnecting.TryGetValue(userA, out HashSet<Int64>? fromA) && fromA.Contains(userB))
				|| (m_FullMeshConnecting.TryGetValue(userB, out HashSet<Int64>? fromB) && fromB.Contains(userA));
		}

		// the source holds a link to the target and only the match keys are missing, so the pair waits for them instead of signalling again
		private bool IsFullMeshLinkAwaitingKeys(Int64 sourceUserID, Int64 targetUserID) =>
			m_FullMeshAwaitingKeys.TryGetValue(sourceUserID, out HashSet<Int64>? awaiting) && awaiting.Contains(targetUserID);

		private void LogFullMeshCheckAttempt(bool bMeshComplete, List<MeshPair> lstMissingConnections)
		{
			Int64 elapsedMS = Environment.TickCount64 - TimeStartFullMeshChecks;
			string strMissing = string.Join(", ", lstMissingConnections
				.Select(c => (Math.Min(c.SourceUserId, c.TargetUserId), Math.Max(c.SourceUserId, c.TargetUserId)))
				.Distinct()
				.Select(p => $"{p.Item1}<->{p.Item2}"));
			string strConnecting = string.Join(", ", lstMissingConnections
				.Where(c => IsFullMeshPairStillConnecting(c.SourceUserId, c.TargetUserId))
				.Select(c => (Math.Min(c.SourceUserId, c.TargetUserId), Math.Max(c.SourceUserId, c.TargetUserId)))
				.Distinct()
				.Select(p => $"{p.Item1}<->{p.Item2}"));
			string strAwaitingKeys = string.Join(", ", lstMissingConnections
				.Where(c => IsFullMeshLinkAwaitingKeys(c.SourceUserId, c.TargetUserId))
				.Select(c => (Math.Min(c.SourceUserId, c.TargetUserId), Math.Max(c.SourceUserId, c.TargetUserId)))
				.Distinct()
				.Select(p => $"{p.Item1}<->{p.Item2}"));

			s_log.LogInformation("Lobby {LobbyId}: mesh check {MeshCheckId} attempt {Attempt}/{MaxAttempts} {MeshResult} after {ElapsedMs} ms with {HumanCount} humans{MeshDetail}",
				LobbyID, FullMeshCheckID, FullMeshCheckAttempt, FullMeshCheckSettings.MaxAttempts,
				bMeshComplete ? "complete" : "incomplete", elapsedMS, GetNumberOfHumans(),
				bMeshComplete ? "" : $", missing {strMissing}{(strConnecting.Length > 0 ? $" (still connecting {strConnecting})" : "")}{(strAwaitingKeys.Length > 0 ? $" (awaiting match keys {strAwaitingKeys})" : "")}");
		}

		private void SendFullMeshConnectivityCheckRequestToMembers()
		{
			RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).MeshCheckRequest(new MeshCheckRequestEvent { MeshCheckId = FullMeshCheckID, Attempt = FullMeshCheckAttempt }));
		}

		// Re-issues signalling between the pairs that failed to connect. This is the same handshake a player
		// gets when they join, which is why manually rejoining the lobby often repairs a broken mesh.
		private void RestartSignallingForMissingConnections(List<MeshPair> lstMissingConnections)
		{
			HashSet<(Int64, Int64)> alreadyResignalled = new();

			foreach (MeshPair missingConnection in lstMissingConnections)
			{
				Int64 lowUserID = Math.Min(missingConnection.SourceUserId, missingConnection.TargetUserId);
				Int64 highUserID = Math.Max(missingConnection.SourceUserId, missingConnection.TargetUserId);

				if (!alreadyResignalled.Add((lowUserID, highUserID)))
				{
					continue;
				}

				LobbyMember? sourceMember = GetMemberFromUserID(missingConnection.SourceUserId);
				LobbyMember? targetMember = GetMemberFromUserID(missingConnection.TargetUserId);

				if (sourceMember == null || targetMember == null)
				{
					continue;
				}

				s_log.LogDebug("Lobby {LobbyId}: re-signalling {SourceUserId} <-> {TargetUserId} before mesh check retry", LobbyID, sourceMember.UserID, targetMember.UserID);

				RestartPairLocked(sourceMember, targetMember, true);
			}
		}

		private void SendStartSignallingToMember(LobbyMember recipient, LobbyMember peer, PeerStepValues values)
		{
			ForgetConnection(recipient.UserID, peer.UserID);
			RealtimeOut.Fire(GameClientOf(recipient).StartSignalling(StartSignallingFor(peer, values)));
		}

		private readonly PeerPairs m_PeerPairs = new();

		private static IReadOnlyList<string>? TransportsOf(LobbyMember member) =>
			member.GetSession().TryGetTarget(out UserSession? session) ? session?.PeerTransports : null;

		// Step 2 needs both account ids at the provider, so only the registered linked-account providers count as plugin transports;
		// read lazily, so a pair where a member listed no transports never resolves them
		private static IEnumerable<string> LinkedAccountProviderNames()
		{
			foreach (GenOnlineService.Rest.ILinkedAccountProvider provider in ServiceLocator.Services.GetServices<GenOnlineService.Rest.ILinkedAccountProvider>())
			{
				yield return provider.Name;
			}
		}

		private void RestartPairLocked(LobbyMember a, LobbyMember b, bool advance)
		{
			IReadOnlyList<string>? transportsA = TransportsOf(a);
			IReadOnlyList<string>? transportsB = TransportsOf(b);
			m_PeerPairs.Restart(a.UserID, b.UserID, advance, ConnectionOrder.SharedTransport(transportsA, transportsB, LinkedAccountProviderNames()) != null, NowMs);
			MarkLiveDirty();
			PeerStepValues values = PairValuesLocked(a, b, transportsA, transportsB);
			SendStartSignallingToMember(a, b, values);
			SendStartSignallingToMember(b, a, values);
		}

		internal Task RequestSignallingAsync(Int64 sourceUserID, Int64 targetUserID, int? failedAttempt, IRealtimeClient caller) => RunExclusiveAsync(() =>
		{
			LobbyMember? source = GetMemberFromUserID(sourceUserID);
			LobbyMember? target = sourceUserID == targetUserID ? null : GetMemberFromUserID(targetUserID);
			if (source == null || target == null)
			{
				return Task.CompletedTask;
			}

			int bridgeAttempt = m_matchBridges.AttemptFor(sourceUserID, targetUserID);
			if (SuppressBridgeSignallingRequest(bridgeAttempt, failedAttempt, m_PeerPairs.Current(sourceUserID, targetUserID).Step)) return Task.CompletedTask;
			IReadOnlyList<string>? transportsSource = TransportsOf(source);
			IReadOnlyList<string>? transportsTarget = TransportsOf(target);
			if (m_PeerPairs.Request(sourceUserID, targetUserID, failedAttempt, ConnectionOrder.SharedTransport(transportsSource, transportsTarget, LinkedAccountProviderNames()) != null, NowMs) == null)
			{
				return Task.CompletedTask;
			}

			MarkLiveDirty();
			PeerStepValues values = PairValuesLocked(source, target, transportsSource, transportsTarget);
			ForgetConnection(sourceUserID, targetUserID);
			RealtimeOut.Fire(caller.StartSignalling(StartSignallingFor(target, values) with { BridgeAttempt = bridgeAttempt }));
			RealtimeOut.Fire(RealtimeOut.UserGame(targetUserID).StartSignalling(StartSignallingFor(source, values) with { BridgeAttempt = bridgeAttempt }));
			return Task.CompletedTask;
		});

		private long NowMs => Clock.GetUtcNow().ToUnixTimeMilliseconds();

		internal Task ReportPeerTransportAsync(Int64 sourceUserID, Int64 targetUserID, string transport) => RunExclusiveAsync(() =>
		{
			if (sourceUserID != targetUserID && GetMemberFromUserID(sourceUserID) != null && GetMemberFromUserID(targetUserID) != null)
			{
				m_PeerPairs.SetWinner(sourceUserID, targetUserID, transport);
				// a winner report follows a RequestSignalling that forgot the pair, so it records the caller's link again
				m_ReportedConnections[(sourceUserID, targetUserID)] = 0;
				MarkLiveDirty();
			}
			return Task.CompletedTask;
		});

		private bool IsPairConnected(Int64 userA, Int64 userB) =>
			m_ReportedConnections.ContainsKey((userA, userB)) && m_ReportedConnections.ContainsKey((userB, userA));

		internal void ForgetConnection(Int64 userA, Int64 userB)
		{
			m_ReportedConnections.TryRemove((userA, userB), out _);
			m_ReportedConnections.TryRemove((userB, userA), out _);
			MarkLiveDirty();
		}

		private void ForgetConnectionsOf(Int64 userID)
		{
			foreach ((Int64 Reporter, Int64 Peer) pair in m_ReportedConnections.Keys)
			{
				if (pair.Reporter == userID || pair.Peer == userID)
				{
					m_ReportedConnections.TryRemove(pair, out _);
				}
			}

			m_PeerPairs.Forget(userID);
		}

		private void RecordReportedConnections(Int64 reporter, IReadOnlyList<Int64> connected)
		{
			MarkLiveDirty();
			foreach (LobbyMember peer in Members)
			{
				if (!peer.IsHuman() || peer.UserID == reporter)
				{
					continue;
				}
				if (connected.Contains(peer.UserID))
				{
					m_ReportedConnections[(reporter, peer.UserID)] = 0;
				}
				else
				{
					m_ReportedConnections.TryRemove((reporter, peer.UserID), out _);
				}
			}
		}

		// a match keeps its peer links across a hub reconnect, so its unconnected pairs restart like those of a lobby
		internal static bool ResignalsAfterReconnect(ELobbyState state) =>
			state == ELobbyState.GAME_SETUP || state == ELobbyState.COUNTDOWN || state == ELobbyState.INGAME;

		internal Task ResendSignallingAfterReconnectAsync(Int64 userID) => RunExclusiveAsync(() =>
		{
			LobbyMember? member = GetMemberFromUserID(userID);
			bool returning = member != null && IsReturningFromHandoverLocked(member);
			m_HandoverReturning.Remove(userID);
			if (member == null || !ResignalsAfterReconnect(State))
			{
				EndHandoverSignallingIfDoneLocked();
				return Task.CompletedTask;
			}

			foreach (LobbyMember peer in Members)
			{
				if (peer == member || !peer.IsHuman() || !peer.GetSession().TryGetTarget(out UserSession? peerSession) || peerSession == null
					|| IsPairConnected(userID, peer.UserID))
				{
					continue;
				}

				(Int64, Int64) pair = PairKey(userID, peer.UserID);
				bool peerReturning = IsReturningFromHandoverLocked(peer);
				// only a member still on the connection it came back on skips a pair the handover already restarted,
				// any newer connection restarts its pairs as an ordinary reconnect does
				if (returning && m_HandoverRestartedPairs.Contains(pair))
				{
					continue;
				}

				if (returning && peerReturning)
				{
					DeferHandoverPairLocked(pair);
					continue;
				}

				CancelDeferredHandoverPairLocked(pair);
				s_log.LogDebug("Lobby {LobbyId}: re-signalling {SourceUserId} <-> {TargetUserId} after a reconnect", LobbyID, userID, peer.UserID);
				RestartPairLocked(member, peer, false);

				// an ordinary reconnect's restart is not the handover's one, so the other member's return restarts the pair again
				if (returning)
				{
					m_HandoverRestartedPairs.Add(pair);
				}
				else
				{
					m_HandoverRestartedPairs.Remove(pair);
				}
			}

			EndHandoverSignallingIfDoneLocked();
			return Task.CompletedTask;
		});

		private readonly Dictionary<Int64, object?> m_HandoverReturning = new();

		private readonly Dictionary<(Int64, Int64), DeferredHandoverPair> m_HandoverDeferredPairs = new();

		private readonly HashSet<(Int64, Int64)> m_HandoverRestartedPairs = new();

		private sealed class DeferredHandoverPair
		{
			public ITimer? Timer;
		}

		private static (Int64, Int64) PairKey(Int64 userA, Int64 userB) => (Math.Min(userA, userB), Math.Max(userA, userB));

		internal void NoteHandoverReturnLocked(UserSession session) => m_HandoverReturning[session.m_UserID] = session.PeerTransportsConnection;

		private bool IsReturningFromHandoverLocked(LobbyMember member) =>
			m_HandoverReturning.TryGetValue(member.UserID, out object? connection)
			&& member.GetSession().TryGetTarget(out UserSession? session) && session != null && !session.IsRetired
			&& ReferenceEquals(session.PeerTransportsConnection, connection);

		private void DeferHandoverPairLocked((Int64, Int64) pair)
		{
			if (m_HandoverDeferredPairs.ContainsKey(pair))
			{
				return;
			}

			s_log.LogDebug("Lobby {LobbyId}: re-signalling {SourceUserId} <-> {TargetUserId} waits for the other member back from the handover", LobbyID, pair.Item1, pair.Item2);
			DeferredHandoverPair deferred = new();
			m_HandoverDeferredPairs[pair] = deferred;

			// the timer must not capture this flow, which holds the lobby gate: its callback takes the gate itself
			using (ExecutionContext.SuppressFlow())
			{
				deferred.Timer = Clock.CreateTimer(_ => _ = RestartDeferredHandoverPairAsync(pair, deferred), null, TimeSpan.FromMilliseconds(HandoverSignallingSettings.GraceMs), Timeout.InfiniteTimeSpan);
			}
		}

		private bool CancelDeferredHandoverPairLocked((Int64, Int64) pair)
		{
			if (!m_HandoverDeferredPairs.Remove(pair, out DeferredHandoverPair? deferred))
			{
				return false;
			}

			deferred.Timer?.Dispose();
			return true;
		}

		// The grace expired before the second member's SetPeerTransports: the pair restarts once for whoever is still connected.
		// A lobby moving away when it fires restarts nothing; if that move is cancelled, the late member's own return restarts the pair
		private async Task RestartDeferredHandoverPairAsync((Int64, Int64) pair, DeferredHandoverPair deferred)
		{
			try
			{
				await RunExclusiveAsync(() =>
				{
					if (!m_HandoverDeferredPairs.TryGetValue(pair, out DeferredHandoverPair? current) || !ReferenceEquals(current, deferred))
					{
						return Task.CompletedTask;
					}

					CancelDeferredHandoverPairLocked(pair);
					LobbyMember? low = GetMemberFromUserID(pair.Item1);
					LobbyMember? high = GetMemberFromUserID(pair.Item2);
					bool here = Volatile.Read(ref m_LiveRemoved) == 0 && !IsMovingAway;
					if (here && low != null && high != null && ResignalsAfterReconnect(State) && !IsPairConnected(pair.Item1, pair.Item2))
					{
						s_log.LogDebug("Lobby {LobbyId}: re-signalling {SourceUserId} <-> {TargetUserId} after the handover grace", LobbyID, pair.Item1, pair.Item2);
						RestartPairLocked(low, high, false);
						m_HandoverRestartedPairs.Add(pair);
					}

					EndHandoverSignallingIfDoneLocked();
					return Task.CompletedTask;
				});
			}
			catch (Exception ex)
			{
				s_log.LogWarning(ex, "Lobby {LobbyId}: re-signalling {SourceUserId} <-> {TargetUserId} after the handover grace failed", LobbyID, pair.Item1, pair.Item2);
			}
		}

		private void ForgetHandoverReturnLocked(Int64 userID)
		{
			m_HandoverReturning.Remove(userID);
			foreach ((Int64, Int64) pair in m_HandoverDeferredPairs.Keys.Where(pair => pair.Item1 == userID || pair.Item2 == userID).ToArray())
			{
				CancelDeferredHandoverPairLocked(pair);
			}
			EndHandoverSignallingIfDoneLocked();
		}

		private void EndHandoverSignallingIfDoneLocked()
		{
			foreach (Int64 userID in m_HandoverReturning.Keys.ToArray())
			{
				LobbyMember? member = GetMemberFromUserID(userID);
				if (member == null || !IsReturningFromHandoverLocked(member))
				{
					m_HandoverReturning.Remove(userID);
				}
			}

			if (m_HandoverReturning.Count == 0 && m_HandoverDeferredPairs.Count == 0)
			{
				m_HandoverRestartedPairs.Clear();
			}
		}

		private PeerStepValues PairValuesLocked(LobbyMember a, LobbyMember b, IReadOnlyList<string>? transportsA, IReadOnlyList<string>? transportsB)
		{
			string? shared = ConnectionOrder.SharedTransport(transportsA, transportsB, LinkedAccountProviderNames());
			PeerPairState state = m_PeerPairs.Settle(a.UserID, b.UserID, shared != null);
			MarkLiveDirty();

			// a plugin transport reaches a peer by its middleware id, so without both ids this send uses the next step and the stored step stays
			bool idsKnown = !String.IsNullOrEmpty(a.MiddlewareUserID) && !String.IsNullOrEmpty(b.MiddlewareUserID);
			return ConnectionOrder.ValuesOf(state, idsKnown ? shared : null, m_PeerPairs.Winner(a.UserID, b.UserID));
		}

		private PeerStepValues PairValuesLocked(LobbyMember a, LobbyMember b) => PairValuesLocked(a, b, TransportsOf(a), TransportsOf(b));

		private StartSignallingEvent StartSignallingFor(LobbyMember peer, PeerStepValues values)
		{
			return new StartSignallingEvent
			{
				LobbyId = LobbyID,
				UserId = peer.UserID,
				PreferredPort = peer.Port,
				MiddlewareId = peer.MiddlewareUserID,
				Attempt = values.Attempt,
				Transport = values.Transport,
				Relay = values.Relay,
				Candidates = values.Candidates.Select(candidate => new SignallingCandidate { Transport = candidate.Transport, Relay = candidate.Relay }).ToList(),
				TimeoutS = values.TimeoutS
			};
		}

		// A peer without an EOS id cannot be registered with anti-cheat. NotifyMemberMiddlewareIDResolved registers it once the id arrives.
		internal static AnticheatPeerEvent? AnticheatPeerFor(LobbyMember peer)
		{
			string middlewareID = peer.MiddlewareUserID;
			return String.IsNullOrEmpty(middlewareID) ? null : new AnticheatPeerEvent { UserId = peer.UserID, MiddlewareId = middlewareID };
		}

		public Task NotifyMemberMiddlewareIDResolved(Int64 userID)
		{
			// Iterates Members, so it must run under the lobby gate. Everything called from inside
			// (GetMemberFromUserID, SendStartSignallingToMember, RealtimeOut.Fire, DirtyRetransmit)
			// is non-blocking and never re-enters the gate.
			return RunExclusiveAsync(() =>
			{
				LobbyMember? resolvedMember = GetMemberFromUserID(userID);
				if (resolvedMember == null || String.IsNullOrEmpty(resolvedMember.MiddlewareUserID))
				{
					return Task.CompletedTask;
				}

				foreach (LobbyMember member in Members)
				{
					if (member.SlotState == EPlayerType.SLOT_PLAYER && member.UserID != userID)
					{
						// the peer already started this attempt with an empty middleware id, so the pair restarts with one more attempt
						RestartPairLocked(member, resolvedMember, false);
						RealtimeOut.Fire(RealtimeLobbies.GameOf(member).AnticheatRegister(AnticheatPeerFor(resolvedMember)!));
					}
				}

				DirtyRetransmit();
				return Task.CompletedTask;
			});
		}

		public Task StoreMeshResponseAsync(UserSession source, RealtimeConnection socket, MeshCheckResponseRequest response) => RunExclusiveAsync(() =>
		{
			if (!EnsureMeshCheckIsCurrentLocked()
				|| !m_MeshParticipants.TryGetValue(source.m_UserID, out var participant)
				|| !ReferenceEquals(participant.Session, source) || !ReferenceEquals(participant.Socket, socket)
				|| !FullMeshCheckProtocol.MatchesCurrentAttempt(response.MeshCheckId, response.Attempt, FullMeshCheckID, FullMeshCheckAttempt))
				return Task.CompletedTask;
			IReadOnlyList<Int64> connected = response.Connected ?? Array.Empty<Int64>();
			// a match binds every player's key, so a peer counts for the start only once the two exchanged keys, and a reply without a keyed list counts its connected peers
			IReadOnlyList<Int64> linked = response.Keyed is { } keyed ? connected.Where(keyed.Contains).ToArray() : connected;
			// every valid answer of the current check counts for the reconnect pairs, also after the check finished
			// reconnect pairs follow the transport alone, so a missing key never restarts a working link
			RecordReportedConnections(source.m_UserID, connected);
			if ((!PendingFullMeshConnectivityChecks && m_StartPhase != EStartPhase.Countdown) || m_TimeToRetryFullMeshChecks != -1)
				return Task.CompletedTask;
			if (m_StartPhase == EStartPhase.Countdown)
			{
				var missingLinks = m_MeshParticipants.Keys
					.Where(target => target != source.m_UserID && !linked.Contains(target))
					.Select(target => new MeshPair { SourceUserId = source.m_UserID, TargetUserId = target })
					.ToList();
				if (missingLinks.Count > 0 && !IsFullMeshCheckDisabled()) CancelStartLocked(CountdownCancelReason.MeshIncomplete, ToUserIDs(missingLinks));
				return Task.CompletedTask;
			}
			FullMeshConnectivityChecks[source.m_UserID] = new(linked);
			m_FullMeshConnecting[source.m_UserID] = new(response.Connecting ?? Array.Empty<Int64>());
			m_FullMeshAwaitingKeys[source.m_UserID] = new(connected.Except(linked));
			ProcessPendingFullMeshConnectivityChecksInternal();
			return Task.CompletedTask;
		});

		public async Task ProcessPendingFullMeshConnectivityChecks()
		{
			// Lock-free early-out: a check that starts right after is picked up on the next tick, the gate re-checks authoritatively
			if (!PendingFullMeshConnectivityChecks)
			{
				return;
			}

			await RunExclusiveAsync(() =>
			{
				ProcessPendingFullMeshConnectivityChecksInternal();
				return Task.CompletedTask;
			});
		}

		// Must only be called while holding m_LobbyGate (via RunExclusiveAsync).
		private void ProcessPendingFullMeshConnectivityChecksInternal()
		{
			if (!EnsureMeshCheckIsCurrentLocked() || !PendingFullMeshConnectivityChecks) return;
			if (m_TimeToRetryFullMeshChecks != -1)
			{
				if (Environment.TickCount64 < m_TimeToRetryFullMeshChecks) return;
				m_TimeToRetryFullMeshChecks = -1;
				BeginFullMeshConnectivityCheckAttempt();
				SendFullMeshConnectivityCheckRequestToMembers();
				return;
			}

			var missing = new List<MeshPair>();
			foreach (var source in m_MeshParticipants.Keys)
				foreach (var target in m_MeshParticipants.Keys)
					if (source != target && (!FullMeshConnectivityChecks.TryGetValue(source, out var connected) || !connected.Contains(target)))
						missing.Add(new() { SourceUserId = source, TargetUserId = target });
			bool disabled = IsFullMeshCheckDisabled();
			bool allReported = m_MeshParticipants.Keys.All(FullMeshConnectivityChecks.ContainsKey);
			bool complete = disabled || (allReported && missing.Count == 0);
			bool attemptTimedOut = Environment.TickCount64 - TimeStartFullMeshChecks >= FullMeshCheckSettings.AttemptWindowMs;
			if (!complete && !attemptTimedOut)
			{
				if (Environment.TickCount64 >= m_TimeNextFullMeshSnapshotRequest)
				{
					m_TimeNextFullMeshSnapshotRequest = Environment.TickCount64 + FullMeshCheckSettings.SnapshotIntervalMs;
					SendFullMeshConnectivityCheckRequestToMembers();
				}
				return;
			}
			LogFullMeshCheckAttempt(complete, missing);
			if (FullMeshCheckProtocol.ShouldRetry(complete, FullMeshCheckAttempt, FullMeshCheckSettings.MaxAttempts))
			{
				++FullMeshCheckAttempt;
				RestartSignallingForMissingConnections(missing.Where(connection => !IsFullMeshPairStillConnecting(connection.SourceUserId, connection.TargetUserId)
					&& !IsFullMeshLinkAwaitingKeys(connection.SourceUserId, connection.TargetUserId)).ToList());
				m_TimeToRetryFullMeshChecks = Environment.TickCount64 + FullMeshCheckSettings.RetryDelayMs;
				return;
			}
			CompleteMeshCheck(complete, complete ? null : allReported ? "missing_connections" : "timeout", disabled ? new() : missing);
		}

		private static bool IsFullMeshCheckDisabled() =>
			Program.g_Config?.GetSection("Core").GetValue<bool>("disable_full_mesh_check") == true;

		public void AddPassword(string password)
		{
			if (IsPassworded && Password == password)
			{
				return;
			}

			Password = password;
			IsPassworded = true;
			DirtyRetransmitLobbyList();
		}

		public void RemovePassword()
		{
			if (!IsPassworded && Password.Length == 0)
			{
				return;
			}

			Password = String.Empty;
			IsPassworded = false;
			DirtyRetransmitLobbyList();
		}

		public double GetLatitude() { return m_dHostLatitude; }
		public double GetLongitude() { return m_dHostLongitude; }

		public Task SetMatchID(UInt64 a_matchID)
		{
			MatchID = a_matchID;

			// Reported outcomes are per-match, not per-lobby. Nothing guards a lobby from entering INGAME
			// more than once, so drop anything carried over from a previous match on this lobby.
			ReportedOutcomes.Clear();
			m_SavedOutcomes.Clear();

			// store on each player
			foreach (LobbyMember member in Members)
			{
				if (member.GetSession().TryGetTarget(out UserSession? session))
				{
					session.RegisterHistoricMatchID(MatchID, member.SlotIndex, member.Side, TimeCreated);
				}
			}

			DirtyRetransmit();
			return Task.CompletedTask;
		}

		// NOTE: Do not use Members.Length on a lobby. It will include empty slots. Use NumCurrentPlayers instead
		public int NumCurrentPlayers
		{
			get
			{
				// TODO: More optimal to store this instead of looping for it every time
				int currentPlayers = 0;
				foreach (LobbyMember member in Members)
				{
					if (member.SlotState != EPlayerType.SLOT_CLOSED && member.SlotState != EPlayerType.SLOT_OPEN)
					{
						++currentPlayers;
					}
				}

				return currentPlayers;
			}
		}
		//public int MaxPlayers { get; private set; } = 0;
		public int MaxPlayers
		{
			get
			{
				// TODO: More optimal to store this instead of looping for it every time
				int maxPlayers = 0;
				foreach (LobbyMember member in Members)
				{
					if (member.SlotState != EPlayerType.SLOT_CLOSED)
					{
						++maxPlayers;
					}
				}

				return maxPlayers;
			}
		}

		public bool IsVanillaTeamsOnly { get; private set; } = false;
		public UInt32 StartingCash { get; private set; } = 0;
		public bool IsLimitSuperweapons { get; private set; } = false;
		public bool IsTrackingStats { get; private set; } = false;
		public bool IsPassworded { get; private set; } = false;

		[JsonIgnore] // never serialize the password, we only need it on the service
		public string Password { get; private set; } = String.Empty;

		public bool AllowObservers { get; private set; } = false;

		// true when the user who made the lobby held lobby.twelve_slots: its clients show the slots above eight and any later host may open them
		public bool TwelveSlots { get; private set; } = false;
		public void SetTwelveSlots(bool twelveSlots) => TwelveSlots = twelveSlots;

		// false for a quick match lobby whose playlist has allow_army_selection off: every side stays random
		public bool AllowArmySelection { get; private set; } = true;

		public int PlaylistID { get; private set; } = 0;

		// A quick match of one human against a bot runner, which never rates and where the bot always plays the GLA Stealth General
		public bool IsBotOpponent { get; private set; } = false;

		internal const int BotSide = 13;

		internal bool IsBotRunner(Int64 userID) => IsBotOpponent && StaffRoles.HasPermission(userID, Permissions.BotsRun);

		internal void SetQuickMatchPlaylist(int playlistID, bool allowArmySelection, bool botOpponent)
		{
			PlaylistID = playlistID;
			AllowArmySelection = allowArmySelection;
			IsBotOpponent = botOpponent;
			MarkLiveDirty();
		}

		// player and request pairs already kept for staff review in this lobby, so a repeat costs no database write
		private readonly ConcurrentDictionary<(Int64 UserID, string Request), byte> m_IllegalRequestReports = new();

		internal bool TryMarkIllegalRequestReported(Int64 userID, string request) => m_IllegalRequestReports.TryAdd((userID, request), 0);

		public UInt32 ExeCRC { get; private set; } = 0;
		public UInt32 IniCRC { get; private set; } = 0;

		[JsonIgnore]
		public string Game { get; private set; } = String.Empty;

		[JsonIgnore]
		public GameBuild Build => new GameBuild(Game, ExeCRC, IniCRC, AnticheatID);

		public Int16 NetworkRoomID { get; private set; } = -1;

		public int RNGSeed { get; private set; } = -1;

		private sealed record LobbyStartData(long MatchId, int RngSeed, IReadOnlyDictionary<Int64, string?> ScreenshotURLs, IReadOnlyList<long> RefereeOrder,
			IReadOnlyDictionary<string, string>? MatchKeys);
		private volatile LobbyStartData? m_StartData;

		private readonly ConcurrentDictionary<(Int64 Reporter, Int64 Peer), byte> m_ReportedConnections = new();

		public ELobbyType LobbyType { get; private set; } = ELobbyType.CustomGame;

		// quick match lobbies only admit the players the matchmaker paired
		public HashSet<Int64> MatchedUserIDs { get; } = new();

		internal HashSet<Int64> BannedUserIDs { get; } = new();

		internal Dictionary<Int64, LobbyInviteEntry> Invites { get; } = new();
		internal const int InviteLifetimeMinutes = 10;
		internal const int InviteResendSeconds = 15;

		internal Task<string?> InviteAsync(Int64 actor, Int64 target) => RunExclusiveAsync(() =>
		{
			if (GetMemberFromUserID(actor) == null) return Task.FromResult<string?>(ErrorCodes.LobbyNotMember);
			if (State != ELobbyState.GAME_SETUP || LobbyType != ELobbyType.CustomGame) return Task.FromResult<string?>(ErrorCodes.LobbyNotInSetup);
			if (GetMemberFromUserID(target) != null) return Task.FromResult<string?>(ErrorCodes.LobbyAlreadyMember);

			DateTime now = DateTime.UtcNow;
			foreach (var expired in Invites.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray()) Invites.Remove(expired);
			if (Invites.TryGetValue(target, out var pending) && pending.Expires > now.AddMinutes(InviteLifetimeMinutes).AddSeconds(-InviteResendSeconds))
				return Task.FromResult<string?>(ErrorCodes.LobbyInvitePending);
			Invites[target] = new LobbyInviteEntry(Guid.NewGuid().ToString("N"), now.AddMinutes(InviteLifetimeMinutes));
			return Task.FromResult<string?>(null);
		});

		private bool HasInvite(Int64 userID) => Invites.TryGetValue(userID, out var invite) && invite.Expires > DateTime.UtcNow;

		public string Region { get; private set; } = "";

		public UInt16 MaximumCameraHeight { get; private set; } = GenOnlineService.Constants.g_DefaultCameraMaxHeight;

        [JsonIgnore] // This is not serialized as the client doesn't need to know, the service checks it
        public ELobbyJoinability LobbyJoinability { get; private set; } = ELobbyJoinability.Public; // public by default


        public const int DefaultSlotCount = 8;
		public const int ExtendedSlotCount = 12;

		// The slot ranges the game itself accepts (GameInfo.cpp ParseAsciiStringToGameInfo), the client indexes arrays with these
		public const int MultiplayerColorCount = 12; // the retail eight of multiplayer.ini and the four of ZZ_GenOnline_Colors12.INI in both games
		public static bool IsValidColor(int color) => color >= -1 && color < MultiplayerColorCount;
		// random never conflicts, a real colour belongs to one occupied slot at a time
		public static bool IsColorTaken(int color, IEnumerable<int> otherColors) => color >= 0 && otherColors.Contains(color);
		// a favourite that is invalid or already used by another player or AI starts the joiner on random
		// a joiner starts on one of the retail eight colors, which every lobby shows
		public static int ColorForJoiner(int favorite, IEnumerable<int> otherColors) => IsValidColor(favorite) && favorite < DefaultSlotCount && !IsColorTaken(favorite, otherColors) ? favorite : -1;
		public static bool IsValidStartPosition(int startPosition, int slotCount = DefaultSlotCount) => startPosition >= -1 && startPosition < slotCount;
		public static bool IsValidTeam(int team, int slotCount = DefaultSlotCount) => team >= -1 && team < slotCount / 2;
		// random, the observer seat or one of the twelve playable factions (the Boss General is not offered)
		public static bool IsValidSide(int side) => side == -1 || side == ClientFeatures.ObserverSide
			|| (side >= FactionStatsRepository.FirstSide && side < FactionStatsRepository.FirstSide + FactionStatsStructure.numSides);
		// the observer seat needs observers allowed, and limited armies leave random, the observer seat and the three base armies
		public bool IsAllowedSide(int side) => IsValidSide(side) && (side != ClientFeatures.ObserverSide || AllowObservers)
			&& (!IsVanillaTeamsOnly || side < FactionStatsRepository.FirstSide + BaseArmyCount);
		public const int BaseArmyCount = 3;

		public LobbyMember[] Members { get; private set; } = new LobbyMember[DefaultSlotCount];

		// a lobby has 8 slots unless it was created with the twelve slot flag, the wire list is as long as the slot count
		[JsonIgnore]
		public int SlotCount => Members.Length;

		public EKnownAnticheatID AnticheatID { get; private set; } = EKnownAnticheatID.GO_INTEGRATED_AC;

		[JsonIgnore]
		public ConcurrentDictionary<Int64, DateTime> TimeMemberLeft { get; private set; } = new();

		// every player who joined this lobby, kept for the lobby's lifetime so connection reports may name a former member
		private readonly ConcurrentDictionary<Int64, byte> m_EverMemberUserIDs = new();

		public bool WasEverMember(Int64 userID) => m_EverMemberUserIDs.ContainsKey(userID);

		// Records the first time each player's in-game WebSocket connection dropped (i.e., when they first "quit"
		// while the match was in progress). Only the first disconnect is stored � reconnects do not reset it.
		// Used by DetermineLobbyWinnerIfNotPresent to find who abandoned first (= loser) vs last (= winner).
		// NOTE: These are mutated from HTTP/websocket threads and the lobby tick loop at the same time, so they must
		// be concurrent collections.
		[JsonIgnore]
		public ConcurrentDictionary<Int64, DateTime> TimePlayerAbandonedIngame { get; private set; } = new();

		// Records which players submitted their own /Outcome for this match, and what they claimed.
		// Kept here rather than on UserSession because a disconnected player's session is destroyed before
		// the lobby closes - and that player is exactly the one the winner determination needs to reason
		// about. Used by DetermineLobbyWinnerIfNotPresent to tell "reported a loss" apart from "never
		// reported", which the stored won flag alone cannot express (it defaults to false).
		[JsonIgnore]
		public ConcurrentDictionary<Int64, bool> ReportedOutcomes { get; private set; } = new();

		/// <summary>
		/// Records the moment a player's WebSocket dropped while the lobby was in INGAME state.
		/// Only the FIRST disconnect is stored; subsequent reconnect/disconnect cycles are ignored
		/// so that a player who briefly loses connection is not penalised more than the player who
		/// intentionally killed the game first.
		/// </summary>
		public void RecordPlayerIngameAbandon(Int64 userId)
		{
			DateTime abandonTime = DateTime.UtcNow;
			if (TimePlayerAbandonedIngame.TryAdd(userId, abandonTime))
			{
				s_log.LogInformation("Lobby {LobbyId}: recorded in-game abandon for user {UserId} at {AbandonTime}", LobbyID, userId, abandonTime);
			}
		}

		/// <summary>
		/// Removes the in-game abandon timestamp for a player who successfully reconnected.
		/// This ensures a future disconnect records the correct (later) quit time.
		/// </summary>
		public void ClearPlayerIngameAbandon(Int64 userId)
		{
			if (TimePlayerAbandonedIngame.TryRemove(userId, out _))
			{
				s_log.LogInformation("Lobby {LobbyId}: cleared in-game abandon record for reconnected user {UserId}", LobbyID, userId);
			}
		}

		/// <summary>
		/// Records that a player reported their own match outcome. Only the FIRST report is kept: the
		/// outcome endpoint can be called repeatedly for the same match, and a later call must not be
		/// able to flip a result that was already reported.
		/// </summary>
		public void RecordPlayerOutcome(Int64 userId, bool bWon)
		{
			if (ReportedOutcomes.TryAdd(userId, bWon))
			{
				s_log.LogInformation("Lobby {LobbyId}: recorded reported outcome for user {UserId}, won={Won}", LobbyID, userId, bWon);
			}
		}

		// Players whose report of the current match is saved, so the published entry holds their result and stats
		[JsonIgnore]
		private readonly ConcurrentDictionary<Int64, byte> m_SavedOutcomes = new();

		public void MarkOutcomeSaved(Int64 userId) => m_SavedOutcomes.TryAdd(userId, 0);

		// Every player still seated has a saved report; observers and AI never report
		public bool HasEveryPlayerReported()
		{
			List<LobbyMember> players = Members.Where(m => m != null && m.IsHuman() && m.Side != Constants.OBSERVER_SIDE_VALUE).ToList();
			return players.Count > 0 && players.All(m => m_SavedOutcomes.ContainsKey(m.UserID));
		}

		[JsonIgnore]
		private long m_earlyPublishedMatchID;

		// The early finalize and the lobby's deletion would both insert the publication row; one at a time
		[JsonIgnore]
		internal SemaphoreSlim FinalizeGate { get; } = new(1, 1);

		// Counted under the finalize gate, for the match that is finishing
		[JsonIgnore]
		internal int FailedRatings { get; set; }

		// True once per match, for the report that completes it; the lobby's deletion still finalizes it as before
		public bool TryTakeEarlyPublication(UInt64 matchID)
		{
			if (matchID == 0 || MatchID != matchID)
			{
				return false;
			}
			long previous = Interlocked.Read(ref m_earlyPublishedMatchID);
			return previous != (long)matchID && Interlocked.CompareExchange(ref m_earlyPublishedMatchID, (long)matchID, previous) == previous;
		}

		private int m_lobbyUpdatePending = 0;

		[JsonIgnore]
		private bool m_ProbesEnabled = false;

		[JsonIgnore]
		private readonly ConcurrentDictionary<Int64, Int64> m_NextProbeOf = new();

		[JsonIgnore]
		private readonly ConcurrentDictionary<Int64, byte> m_LoadedMembers = new();

		// Zero once the probe schedule runs
		[JsonIgnore]
		private Int64 m_ProbeScheduleDeadline = 0;

		// used for ping calculation but never sent to clients
		[JsonIgnore]
		private double m_dHostLatitude = 0;

		[JsonIgnore]
		private double m_dHostLongitude = 0;

		public Lobby(SessionRegistry sessions, Int64 lobby_id, UserSession owner, string name, ELobbyState state, string map_name, string map_path, bool vanilla_teams, UInt32 starting_cash, bool limit_superweapons,
			bool track_stats, bool passworded, string password, bool map_official, int rng_seed, Int16 network_room, bool allow_observers, UInt16 max_cam_height, GameBuild build,
			int max_players, ELobbyType lobbyType, bool requireEasyAnticheat = false)
		{
			LobbyID = lobby_id;
			m_sessions = sessions;
			Owner = owner.m_UserID;

			// the name is the host's text only, region and anticheat travel as their own fields
			Name = name;
			Region = (owner.m_strContinent ?? String.Empty).ToLowerInvariant();
			m_dHostLatitude = owner.m_dLatitude;
			m_dHostLongitude = owner.m_dLongitude;
			State = state;
			MapName = map_name;
			MapPath = FixMapPathForGame(map_path);
			MapPathWire = map_path;
			IsMapOfficial = map_official;
			IsVanillaTeamsOnly = vanilla_teams;
			StartingCash = starting_cash;
			IsLimitSuperweapons = limit_superweapons;
			IsTrackingStats = track_stats;
			IsPassworded = passworded;
			Password = password;
			AllowObservers = allow_observers;
			Game = build.Game;
			ExeCRC = build.ExeCRC;
			IniCRC = build.IniCRC;
			NetworkRoomID = network_room;
			RNGSeed = rng_seed;
			MaximumCameraHeight = max_cam_height;
			LobbyType = lobbyType;
			// every lobby has twelve slots and the game always runs the twelve slot format, the four above eight need the lobby.twelve_slots permission to open
			Members = new LobbyMember[ExtendedSlotCount];
			AnticheatID = LobbyAnticheat.RequirementOf(requireEasyAnticheat);

			// create default slots
			for (UInt16 i = 0; i < Members.Length; ++i)
			{
				LobbyMember placeholderMember = new LobbyMember(this, null, -1, String.Empty, String.Empty, 0, -1, -1, -1, i < max_players ? EPlayerType.SLOT_OPEN : EPlayerType.SLOT_CLOSED, i, true);
				Members[i] = placeholderMember;
			}

        }

        public event Action<Lobby>? OnLobbyNeedsDestroyed;

		// Must only be called while holding m_LobbyGate (from within RemoveMemberAsync's callback): it reads
		// and mutates Members/Owner and must observe RemoveMemberAsync's slot clear atomically with any
		// concurrent join/leave/migration.
		private void OnAfterPlayerLeftLocked(Int64 leavingUserID)
		{
			// NOTE: By the time this is called, the member is no longer in the members list
			bool bNeedsHostMigrate = Owner == leavingUserID;

			// we need human members, not real members
			int numHumanMembers = GetNumberOfHumans();

			if (numHumanMembers == 0)
			{
				s_log.LogInformation("Lobby {LobbyId}: last human member left, requesting destruction", LobbyID);

				OnLobbyNeedsDestroyed?.Invoke(this);
			}
			else
			{
				// Host migration is only meaningful in the lobby setup phase.
				// During an active game the P2P host is determined by the game engine,
				// and migrating the server-side owner causes confusing mid-game lobby
				// state broadcasts to surviving clients.
				if (bNeedsHostMigrate && State != ELobbyState.INGAME)
				{
					DoHostMigration();
				}
			}
		}

public async Task FinalizeACChecks()
		{
			// do AC checks
			foreach (var kvPair in m_dictProbe1_Sent)
			{
				Int64 userID = kvPair.Key;

				if (!m_dictProbe1_Received.ContainsKey(userID))
				{
					m_dictProbe1_Received[userID] = 0;
				}

				if (m_dictProbe1_Received[userID] != kvPair.Value)
				{
					using var scope = ServiceLocator.Services.CreateScope();
					var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
					await using var db = await factory.CreateDbContextAsync();
					await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userID, MatchID, String.Format("Missing probe response (Type 1): Sent {0}, Got {1} responses", kvPair.Value, m_dictProbe1_Received[userID]));
				}
			}

			foreach (var kvPair in m_dictProbe2_Sent)
			{
				Int64 userID = kvPair.Key;

				if (!m_dictProbe2_Received.ContainsKey(userID))
				{
					m_dictProbe2_Received[userID] = 0;
				}

				if (m_dictProbe2_Received[userID] != kvPair.Value)
				{
					using var scope = ServiceLocator.Services.CreateScope();
					var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
					await using var db = await factory.CreateDbContextAsync();
					await Database.AntiCheat.FlagAccountForReview_SuspectProbes(db, userID, MatchID, String.Format("Missing probe response (Type 1): Sent {0}, Got {1} responses", kvPair.Value, m_dictProbe2_Received[userID]));
				}
			}
		}

		// Runs under the per-lobby gate: this mutates slot state and previously ran unguarded,
		// racing against AddMember/RemoveMemberAsync/other slot updates. Sequential with (never nested
		// inside) StartMeshCheckAsync's own gate use - callers await this first and then
		// await StartMeshCheckAsync as a separate gated operation, so the gate is never
		// re-entered.
		public async Task CloseOpenSlots()
		{
			await RunExclusiveAsync(() =>
			{
				foreach (LobbyMember member in Members)
				{
					if (member.SlotState == EPlayerType.SLOT_OPEN)
					{
						member.SetPlayerSlotState(EPlayerType.SLOT_CLOSED);
					}
				}

				DirtyRetransmit();
				return Task.CompletedTask;
			});
		}

		// Must only be called while holding m_LobbyGate (currently only true from
		// OnAfterPlayerLeftLocked, itself only called from within RemoveMemberAsync's callback).
		private void DoHostMigration()
		{
			Int64 oldOwner = Owner;

			// the human who joined earliest becomes the host
			LobbyMember? member = Members.Where(candidate => candidate.IsHuman() && candidate.UserID != oldOwner).MinBy(candidate => candidate.JoinSequence);
			if (member == null)
			{
				return;
			}

			UInt16 oldSlot = member.SlotIndex;

			Owner = member.UserID;

			member.UpdateSlotIndex(0);
			var migrated = (LobbyMember[])Members.Clone();
			migrated[0] = member;
			migrated[oldSlot] = new LobbyMember(this, null, -1, String.Empty, String.Empty, 0, -1, -1, -1, EPlayerType.SLOT_OPEN, oldSlot, true);
			Members = migrated;

			member.SetReadyState(true);
			// the host's leave cancels a pending start right after, as PlayerLeft
			ResetReadyStates(keep: member);
			DirtyRetransmitLobbyList();
		}

		// The first probe waits past the map load and each member draws its own delay, so the clients never read back their screens at the same moment
		internal static Int64 ProbeDelayMs(bool bIsFirstProbe, Random random)
		{
			return bIsFirstProbe ? random.NextInt64(60000, 120001) : random.NextInt64(5 * 60000, 10 * 60000);
		}

		private static Int64 NextProbeDelayMs(bool bIsFirstProbe)
		{
#if DEBUG
			return bIsFirstProbe ? 5000 : 30000;
#else
			return ProbeDelayMs(bIsFirstProbe, Random.Shared);
#endif
		}

		// Old clients never report the load, so the schedule starts at this point anyway
		internal const Int64 MatchLoadWaitMs = 180000;

		// A crashed client drops its connection and never reports the load, so the schedule does not wait for it
		internal static bool ProbeScheduleStarts(IEnumerable<Int64> humans, Func<Int64, bool> connected, Func<Int64, bool> loaded, Int64 now, Int64 deadline)
		{
			return now >= deadline || humans.Where(connected).All(loaded);
		}

		// A restored lobby starts at once because its members reported the load to the earlier copy
		internal void StartProbes(bool waitForLoad)
		{
			m_NextProbeOf.Clear();
			m_ContentRound = null;
			m_NextContentProbe = 0;
			m_LoadedMembers.Clear();
			m_ProbeScheduleDeadline = waitForLoad ? Environment.TickCount64 + MatchLoadWaitMs : 0;
			m_ProbesEnabled = true;
		}

		internal void MarkLoaded(Int64 userID)
		{
			if (GetMemberFromUserID(userID) != null)
			{
				m_LoadedMembers[userID] = 0;
			}
		}

		private bool IsMemberConnected(Int64 userID)
		{
			LobbyMember? member = GetMemberFromUserID(userID);
			return member != null && member.GetSession().TryGetTarget(out UserSession? session) && session != null
				&& m_sessions.GetWebSocketForSession(session) != null;
		}

		private bool ProbeScheduleRuns(Int64 now)
		{
			if (m_ProbeScheduleDeadline != 0
				&& ProbeScheduleStarts(Members.Where(member => member.IsHuman()).Select(member => member.UserID), IsMemberConnected, m_LoadedMembers.ContainsKey, now, m_ProbeScheduleDeadline))
			{
				m_ProbeScheduleDeadline = 0;
			}
			return m_ProbeScheduleDeadline == 0;
		}

		public async Task Tick()
		{
			if (IsMovingAway)
			{
				return;
			}

			await ProcessPendingFullMeshConnectivityChecks();
			await ProcessStartCountdown();

			if (m_ProbesEnabled && ProbeScheduleRuns(Environment.TickCount64))
			{
				Int64 now = Environment.TickCount64;
				foreach (LobbyMember memberEntry in Members)
				{
					if (!memberEntry.GetSession().TryGetTarget(out UserSession? session) || session == null)
					{
						continue;
					}

					// a bot runner has no anticheat client to answer a probe
					if (IsBotRunner(memberEntry.UserID))
					{
						continue;
					}

					if (now < m_NextProbeOf.GetOrAdd(memberEntry.UserID, _ => now + NextProbeDelayMs(true)))
					{
						continue;
					}
					m_NextProbeOf[memberEntry.UserID] = now + NextProbeDelayMs(false);

					IRealtimeClient client = RealtimeOut.Session(session);

					GenOnlineService.Service.UploadTarget? probeTarget = await S3CredentialManager.GetUploadTarget(EMetadataFileType.FILE_TYPE_SCREENSHOT, EScreenshotType.SCREENSHOT_TYPE_GAMEPLAY, MatchID, memberEntry.UserID, memberEntry.SlotIndex, TimeCreated, "probe_upload_mode");
					if (probeTarget != null)
					{
						string probeID = NextProbeID("p");
						m_PendingProbes[probeID] = memberEntry.UserID;
						RealtimeOut.Fire(client.ProbeRequest(new ProbeRequestEvent { ProbeId = probeID, Url = probeTarget.Url, Fields = probeTarget.Fields }));
					}

					// TODO_AC: We should increment the number of expected screenshots here (individually for each user, since people might've quit), so we can compare later
					string scanID = NextProbeID("s");
					m_PendingScans[scanID] = memberEntry.UserID;
					RealtimeOut.Fire(client.ModuleScanRequest(new ModuleScanRequestEvent { ScanId = scanID }));
					RegisterProbeSent_Type2(memberEntry.UserID);
				}

				await TickContentProbes(now);
			}

			if (Interlocked.Exchange(ref m_lobbyUpdatePending, 0) != 0)
			{
				LobbyInfo state = RealtimeLobbies.StateOf(this);
				if (m_StartData == null)
				{
					RealtimeOut.Fire(RealtimeOut.Lobby(LobbyID).LobbyState(new LobbyStateEvent { Lobby = state }));
				}
				else
				{
					foreach (LobbyMember member in Members)
					{
						if (member.IsHuman())
						{
							RealtimeOut.Fire(RealtimeOut.UserGame(member.UserID).LobbyState(new LobbyStateEvent { Lobby = state with { Start = StartFor(member.UserID) } }));
						}
					}
				}
			}

			await PublishLiveStateAsync();
		}

		internal static async Task<LobbyMembershipStatus> TransferMemberAsync(Lobby destination, IReadOnlyCollection<Lobby> sources,
			JoinLobbyCommand command, UserSession session, string displayName, int nameTag, UserLobbyPreferences preferences, IReadOnlySet<long>? blockers = null, IReadOnlySet<long>? friends = null)
		{
			var locked = sources.Append(destination).Distinct().OrderBy(lobby => lobby.LobbyID).ToArray();
			int acquired = 0;
			try
			{
				// The caller holds the user's membership gate. All multi-lobby operations use
				// ascending IDs; only synchronous state changes and queue writes follow.
				foreach (var lobby in locked)
				{
					await lobby.m_LobbyGate.WaitAsync();
					++acquired;
				}
				var admission = destination.ValidateJoin(command);
				if (admission != LobbyMembershipStatus.Success) return admission;
				var added = destination.AddMemberLocked(session, displayName, nameTag, command.PreferredPort, command.HasMap, preferences, blockers, friends);
				if (added.Member == null) return added.Status;
				destination.Invites.Remove(command.UserID);
				foreach (var source in sources)
				{
					if (ReferenceEquals(source, destination)) continue;
					var member = source.GetMemberFromUserID(command.UserID);
					if (member != null && source.RemoveMemberLocked(member)) source.PublishMemberRemoval(member);
				}
				destination.PublishMemberAddition(session, added.Member);
				return LobbyMembershipStatus.Success;
			}
			finally
			{
				for (int index = acquired - 1; index >= 0; --index) locked[index].m_LobbyGate.Release();
			}
		}

		// Completes a lobby in setup and returns its human members, unless one of them may not be removed. The members are
		// read under the gate, so nobody joins between the check and the close.
		internal Task<(LobbyMembershipStatus Status, long[] Members)> TryCloseInSetupAsync(Func<long, bool> mayRemove) =>
			RunExclusiveAsync(() =>
			{
				if (State != ELobbyState.GAME_SETUP || IsMovingAway) return Task.FromResult((LobbyMembershipStatus.NotInSetup, Array.Empty<long>()));
				long[] members = Members.Where(member => member.IsHuman()).Select(member => member.UserID).ToArray();
				if (!members.All(mayRemove)) return Task.FromResult((LobbyMembershipStatus.Outranked, Array.Empty<long>()));
				State = ELobbyState.COMPLETE;
				DirtyRetransmitLobbyList();
				return Task.FromResult((LobbyMembershipStatus.Success, members));
			});

		internal Task<bool> TryMarkCompleteIfEmptyAsync(long? expectedOwner = null, bool setupOnly = false) =>
			RunExclusiveAsync(() =>
			{
				if ((expectedOwner.HasValue && Owner != expectedOwner.Value) || (setupOnly && State != ELobbyState.GAME_SETUP)
					|| GetNumberOfHumans() != 0) return Task.FromResult(false);
				State = ELobbyState.COMPLETE;
				DirtyRetransmitLobbyList();
				return Task.FromResult(true);
			});

		internal Task<LobbyMembershipStatus> AddCreatorAsync(UserSession session, string displayName, int nameTag, ushort preferredPort, UserLobbyPreferences preferences) =>
			RunExclusiveAsync(() =>
			{
				var added = AddMemberLocked(session, displayName, nameTag, preferredPort, true, preferences);
				if (added.Member != null) PublishMemberAddition(session, added.Member);
				return Task.FromResult(added.Status);
			});

		private (LobbyMembershipStatus Status, LobbyMember? Member) AddMemberLocked(UserSession playerSession, string strDisplayName, int nameTag, UInt16 userPreferredPort, bool bHasMap, UserLobbyPreferences lobbyPrefs, IReadOnlySet<long>? blockers = null, IReadOnlySet<long>? friends = null)
		{
			if (State != ELobbyState.GAME_SETUP) return (LobbyMembershipStatus.NotInSetup, null);
			if (GetMemberFromUserID(playerSession.m_UserID) != null) return (LobbyMembershipStatus.AlreadyMember, null);

			int openSlot = Array.FindIndex(Members, member => member.SlotState == EPlayerType.SLOT_OPEN);
			if (openSlot < 0) return (LobbyMembershipStatus.NoOpenSlot, null);
			ushort slotIndex = (ushort)openSlot;

			// QuickMatch applies social eligibility during matchmaking, and the host creating the lobby is never refused by its own blocks or friends
			if (LobbyType == ELobbyType.CustomGame && playerSession.m_UserID != Owner)
			{
				// the stored blocks read before the gate count with the cache, so a change another copy made and this one missed opens no hole
				bool cached = RealtimeBlocks.Local.HasBlocked(Owner, playerSession.m_UserID);
				bool stored = blockers?.Contains(Owner) == true;
				if (blockers != null && cached != stored) RealtimeBlocks.Resync(Owner);
				if (cached || stored) return (LobbyMembershipStatus.BlockedByOwner, null);

				// the stored friendship decides when it was read and the cache only when the read failed, so an unfriend another copy made counts at once
				if (LobbyJoinability == ELobbyJoinability.FriendsOnly)
				{
					bool? cachedFriend = RealtimeBlocks.Local.HasFriend(Owner, playerSession.m_UserID);
					bool? storedFriend = friends == null ? null : friends.Contains(Owner);
					if (storedFriend != null && cachedFriend != null && storedFriend != cachedFriend) RealtimeBlocks.Resync(Owner);
					if ((storedFriend ?? cachedFriend) != true) return (LobbyMembershipStatus.FriendshipRequired, null);
				}
			}

			string strOriginalDisplayName = strDisplayName;

			// only apply lobby prefs if not QM
			LobbyMember? newMember = null;
			if (LobbyType == ELobbyType.CustomGame)
			{

				// if vanilla teams, dont apply favorite
				int sideToUse = lobbyPrefs.favorite_side;
				if (IsVanillaTeamsOnly || !IsValidSide(sideToUse))
				{
					sideToUse = -1;
				}

				if (sideToUse == ClientFeatures.ObserverSide && !AllowObservers)
				{
					sideToUse = -1;
				}

				// only occupied slots count, empty and closed placeholders hold no colour of a player
				int colorToUse = ColorForJoiner(lobbyPrefs.favorite_color, Members.Where(m => m.IsHuman() || m.IsAI()).Select(m => m.Color));

				newMember = new LobbyMember(this, playerSession, playerSession.m_UserID, strDisplayName, strOriginalDisplayName, userPreferredPort, sideToUse, colorToUse, -1, EPlayerType.SLOT_PLAYER, slotIndex, bHasMap, nameTag);
			}
			else
			{
				// NOTE: In quick match, we need to pick their team, client doesn't do it for us.
				int[] allowedTeams =
				[
					2, // USA
					3, // CHINA
					4, // GLA
					5, // USA Super Weapon
					6, // USA Laser
					7, // USA Airforce
					8, // China Tank
					9, // China Infantry
					10, // China Nuke
					11, // GLA Toxin
					12, // GLA Demo
					13 // GLA Stealth
				];

				int sideToUse = IsBotRunner(playerSession.m_UserID) ? BotSide : allowedTeams[Random.Shared.Next(0, allowedTeams.Length)];

				newMember = new LobbyMember(this, playerSession, playerSession.m_UserID, strDisplayName, strOriginalDisplayName, userPreferredPort, sideToUse, -1, -1, EPlayerType.SLOT_PLAYER, slotIndex, bHasMap, nameTag);
			}

			newMember.JoinSequence = ++m_JoinCounter;
			Members[slotIndex] = newMember;
			ForgetConnectionsOf(playerSession.m_UserID);
			++m_MembershipVersion;
			InvalidateMeshCheck("membership_changed");
			TimeMemberLeft[playerSession.m_UserID] = DateTime.UnixEpoch;
			m_EverMemberUserIDs[playerSession.m_UserID] = 0;
			RefreshLobbyNamesLocked();

			Int16 oldRoom = playerSession.networkRoomID;
			playerSession.ClearSessionNetworkRoom();
			RealtimeHub.LeaveRoomForLobby(playerSession, oldRoom);

			playerSession.UpdateSessionLobbyID(LobbyID);

			return (LobbyMembershipStatus.Success, newMember);
		}

		private void PublishMemberAddition(UserSession playerSession, LobbyMember newMember)
		{
			IRealtimeClient joining = RealtimeOut.Session(playerSession);
			foreach (LobbyMember memberEntry in Members)
			{
				if (memberEntry == newMember || !memberEntry.GetSession().TryGetTarget(out UserSession? remoteSession) || remoteSession == null)
				{
					continue;
				}

				PeerStepValues values = PairValuesLocked(newMember, memberEntry);
				RealtimeOut.Fire(joining.StartSignalling(StartSignallingFor(memberEntry, values)));
				if (AnticheatPeerFor(memberEntry) is AnticheatPeerEvent existingPeer)
				{
					RealtimeOut.Fire(joining.AnticheatRegister(existingPeer));
				}

				IRealtimeClient existing = RealtimeOut.Session(remoteSession);
				RealtimeOut.Fire(existing.StartSignalling(StartSignallingFor(newMember, values)));
				if (AnticheatPeerFor(newMember) is AnticheatPeerEvent joiningPeer)
				{
					RealtimeOut.Fire(existing.AnticheatRegister(joiningPeer));
				}
			}

			string? connectionID = RealtimeLobbies.ConnectionOf(playerSession);
			if (connectionID != null)
			{
				RealtimeOut.Fire(RealtimeOut.AddToGroupAsync(connectionID, RealtimeGroups.Lobby(LobbyID)));
			}

			DirtyRetransmitLobbyList();

			s_log.LogInformation("User {UserId} joined lobby {LobbyId} in slot {SlotIndex}", playerSession.m_UserID, LobbyID, newMember.SlotIndex);

		}

		public void SendPeerTeardownToDepartingMember(LobbyMember departingMember)
		{
			if (!departingMember.GetSession().TryGetTarget(out UserSession? departingSession) || departingSession == null)
			{
				return;
			}

			IRealtimeClient departing = RealtimeOut.Session(departingSession);
			foreach (LobbyMember remoteMember in Members)
			{
				if (remoteMember.SlotState != EPlayerType.SLOT_PLAYER || remoteMember.UserID == departingMember.UserID)
				{
					continue;
				}

				if (AnticheatPeerFor(remoteMember) is AnticheatPeerEvent remotePeer)
				{
					RealtimeOut.Fire(departing.AnticheatDeregister(remotePeer));
				}

				if (State != ELobbyState.INGAME)
				{
					RealtimeOut.Fire(departing.DisconnectPeer(new DisconnectPeerEvent { LobbyId = LobbyID, UserId = remoteMember.UserID }));
				}
			}
		}

		// graceEnded: the member's realtime connection ran out its grace, which in a match does not mean it left the game
		internal async Task<LobbyMember?> RemoveMemberAsync(long userID, LobbyMember? expectedMember = null, bool graceEnded = false, bool voluntary = false)
		{
			LobbyMember? removed = await RunExclusiveAsync(() =>
			{
				var member = GetMemberFromUserID(userID);
				bool removedNow = member != null && (expectedMember == null || ReferenceEquals(member, expectedMember)) && RemoveMemberLocked(member);
				if (removedNow && voluntary && !graceEnded)
				{
					NoteRefereeLeaverLocked(userID);
				}
				return Task.FromResult(removedNow ? member : null);
			});
			if (removed != null) PublishMemberRemoval(removed, graceEnded: graceEnded);
			return removed;
		}

		internal async Task<LobbyMembershipStatus> KickMemberAsync(KickLobbyMemberCommand command)
		{
			LobbyMember? removed = null;
			var status = await RunExclusiveAsync(() =>
			{
				if (command.Staff)
				{
					if (State != ELobbyState.GAME_SETUP)
						return Task.FromResult(LobbyMembershipStatus.NotInSetup);
				}
				else
				{
					if (GetMemberFromUserID(command.ActorUserID) == null)
						return Task.FromResult(LobbyMembershipStatus.ActorNotMember);
					if (Owner != command.ActorUserID)
						return Task.FromResult(LobbyMembershipStatus.ActorNotHost);
					if (command.TargetUserID == Owner)
						return Task.FromResult(LobbyMembershipStatus.NoChange);
					// A host kick during the match would turn the opponent into a player off the service for the referee
					if (State == ELobbyState.INGAME)
						return Task.FromResult(LobbyMembershipStatus.NotInSetup);
				}
				var member = command.TargetUserID.HasValue ? GetMemberFromUserID(command.TargetUserID.Value) : null;
				if (member != null && RemoveMemberLocked(member))
				{
					removed = member;
					if (command.Ban)
					{
						BannedUserIDs.Add(member.UserID);
						Invites.Remove(member.UserID);
					}
				}
				return Task.FromResult(removed != null ? LobbyMembershipStatus.Success : LobbyMembershipStatus.NoChange);
			});
			if (removed != null) PublishMemberRemoval(removed, LobbyLeftReason.Kicked);
			return status;
		}

		// The host hands the lobby to another human member: the two swap seats, so the new host sits in slot 0 and nobody loses a seat
		internal Task<LobbyMembershipStatus> TransferHostAsync(Int64 actorUserID, Int64 targetUserID) => RunExclusiveAsync(() =>
		{
			if (GetMemberFromUserID(actorUserID) is not LobbyMember oldHost)
				return Task.FromResult(LobbyMembershipStatus.ActorNotMember);
			if (Owner != actorUserID)
				return Task.FromResult(LobbyMembershipStatus.ActorNotHost);
			if (State != ELobbyState.GAME_SETUP || LobbyType != ELobbyType.CustomGame)
				return Task.FromResult(LobbyMembershipStatus.NotInSetup);
			if (targetUserID == actorUserID || GetMemberFromUserID(targetUserID) is not LobbyMember newHost || !newHost.IsHuman())
				return Task.FromResult(LobbyMembershipStatus.NoChange);

			UInt16 hostSlot = oldHost.SlotIndex;
			UInt16 targetSlot = newHost.SlotIndex;
			var swapped = (LobbyMember[])Members.Clone();
			swapped[hostSlot] = newHost;
			swapped[targetSlot] = oldHost;
			newHost.UpdateSlotIndex(hostSlot);
			oldHost.UpdateSlotIndex(targetSlot);
			Members = swapped;

			Owner = targetUserID;
			newHost.SetReadyState(true);
			// a hand-over happens in setup only, so no start is pending
			ResetReadyStates(keep: newHost);
			DirtyRetransmitLobbyList();
			return Task.FromResult(LobbyMembershipStatus.Success);
		});

		// Lobbies show names alone; while two human members share a name (compared like names in the database), both show
		// Name#tag, which is unique, and a member drops back to the bare name once nobody else has it.
		// Changed names reach everyone in the next LobbyState.
		private void RefreshLobbyNamesLocked()
		{
			List<LobbyMember> humans = Members.Where(m => m.IsHuman()).ToList();
			bool changed = false;
			foreach (LobbyMember member in humans)
			{
				string key = NameNormalizer.Normalize(member.DisplayNameNotDeduped);
				bool shared = humans.Any(other => !ReferenceEquals(other, member) && NameNormalizer.Normalize(other.DisplayNameNotDeduped) == key);
				string shown = !shared ? member.DisplayNameNotDeduped
					: member.NameTag > 0 ? Database.DisplayNames.Format(member.DisplayNameNotDeduped, member.NameTag)
					: $"{member.DisplayNameNotDeduped} ({member.UserID})";
				if (!String.Equals(shown, member.DisplayName, StringComparison.Ordinal))
				{
					member.SetLobbyName(shown);
					changed = true;
				}
			}

			if (changed)
			{
				DirtyRetransmit();
			}
		}

		private bool RemoveMemberLocked(LobbyMember member)
		{
			if (member.SlotIndex < 0
				|| member.SlotIndex >= Members.Length
				|| !ReferenceEquals(Members[member.SlotIndex], member))
			{
				return false;
			}

			LobbyMember placeholderMember = new LobbyMember(this, null, -1, String.Empty, String.Empty, 0, -1, -1, -1, EPlayerType.SLOT_OPEN, member.SlotIndex, true);
			Members[member.SlotIndex] = placeholderMember;
			TimeMemberLeft[member.UserID] = DateTime.UtcNow;
			ForgetConnectionsOf(member.UserID);
			CloseMatchBridgesForLocked(member.UserID);
			RefreshLobbyNamesLocked();

			ForgetHandoverReturnLocked(member.UserID);
			OnAfterPlayerLeftLocked(member.UserID);
			++m_MembershipVersion;
			InvalidateMeshCheck("membership_changed");

			return true;
		}

		private void PublishMemberRemoval(LobbyMember member, LobbyLeftReason reason = LobbyLeftReason.Left, bool graceEnded = false)
		{
			// a player that only lost the service may still be in the match, so the others keep it as an anti-cheat peer
			bool deregister = !(graceEnded && State == ELobbyState.INGAME);
			s_log.LogInformation("User {UserId} left lobby {LobbyId}", member.UserID, LobbyID);

			AnticheatPeerEvent? anticheatPeer = AnticheatPeerFor(member);
			DisconnectPeerEvent disconnect = new DisconnectPeerEvent { LobbyId = LobbyID, UserId = member.UserID };
			foreach (LobbyMember remoteMember in Members)
			{
				if (remoteMember.UserID == member.UserID)
				{
					continue;
				}

				IRealtimeClient remote = GameClientOf(remoteMember);
				if (deregister && anticheatPeer != null)
				{
					RealtimeOut.Fire(remote.AnticheatDeregister(anticheatPeer));
				}

				// in game the clients keep their peers, so a service disconnect never ends the match
				if (State != ELobbyState.INGAME)
				{
					RealtimeOut.Fire(remote.DisconnectPeer(disconnect));
				}
			}

			if (member.GetSession().TryGetTarget(out UserSession? departingSession) && departingSession != null)
			{
				SendLobbyLeft(departingSession, reason);
			}

			DirtyRetransmitLobbyList();
		}

		private void SendLobbyLeft(UserSession session, LobbyLeftReason reason)
		{
			string? connectionID = RealtimeLobbies.ConnectionOf(session);
			if (connectionID != null)
			{
				RealtimeOut.Fire(RealtimeOut.RemoveFromGroupAsync(connectionID, RealtimeGroups.Lobby(LobbyID)));
			}
			RealtimeOut.Fire(RealtimeOut.Session(session).LobbyLeft(new LobbyLeftEvent { LobbyId = LobbyID, Reason = reason }));
		}

		internal void PublishClosed()
		{
			foreach (LobbyMember member in Members)
			{
				if (member.IsHuman() && member.GetSession().TryGetTarget(out UserSession? session) && session != null)
				{
					SendLobbyLeft(session, LobbyLeftReason.Closed);
					if (session.currentLobbyID == LobbyID)
					{
						session.UpdateSessionLobbyID(-1);
						RealtimeHub.PublishPresence(session.m_UserID);
					}
				}
			}
		}

		internal LobbyMembershipStatus ValidateJoin(JoinLobbyCommand command)
		{
			if (LobbyType == ELobbyType.QuickMatch && !MatchedUserIDs.Contains(command.UserID))
				return LobbyMembershipStatus.NotMatched;
			if (BannedUserIDs.Contains(command.UserID))
				return LobbyMembershipStatus.Banned;
			if (IsPassworded && command.Password != Password && !HasInvite(command.UserID))
				return LobbyMembershipStatus.PasswordMismatch;
			if (!LobbyAnticheat.Admits(AnticheatID, command.Build.AnticheatID) && !IsBotRunner(command.UserID))
				return LobbyMembershipStatus.AnticheatMismatch;
			// the anti-cheat of a build is checked above, the lobby build carries the requirement instead
			// a bot runner runs its own executable, so only the game and the INI checksum must match
			GameBuild joining = IsBotRunner(command.UserID) ? command.Build with { ExeCRC = ExeCRC } : command.Build;
			return joining with { AnticheatID = AnticheatID } == Build ? LobbyMembershipStatus.Success : LobbyMembershipStatus.BuildMismatch;
		}

		public int GetNumberOfHumans()
		{
			int numHumanMembers = 0;
			foreach (LobbyMember memberEntry in Members)
			{
				if (memberEntry.SlotState == EPlayerType.SLOT_PLAYER) // we only care about human members, AI can't play alone
				{
					++numHumanMembers;
				}
			}

			return numHumanMembers;
		}

		public void GetParticipantBreakdown(out int numHumans, out int numAI, out int numOpen, out int numClosed)
		{
			numHumans = 0;
			numAI = 0;
			numOpen = 0;
			numClosed = 0;

			foreach (LobbyMember memberEntry in Members)
			{
				if (memberEntry.SlotState == EPlayerType.SLOT_OPEN)
				{
					++numOpen;
				}
				else if (memberEntry.SlotState == EPlayerType.SLOT_CLOSED)
				{
					++numClosed;
				}
				else if (memberEntry.SlotState == EPlayerType.SLOT_EASY_AI || memberEntry.SlotState == EPlayerType.SLOT_MED_AI || memberEntry.SlotState == EPlayerType.SLOT_BRUTAL_AI)
				{
					++numAI;
				}
				else if (memberEntry.SlotState == EPlayerType.SLOT_PLAYER)
				{
					++numHumans;
				}
			}
		}

		public void DirtyRetransmit()
		{
			Interlocked.Exchange(ref m_lobbyUpdatePending, 1);
			MarkLiveDirty();
		}

		public void DirtyRetransmitLobbyList()
		{
			DirtyRetransmit();
			LobbyListPublisher.MarkDirty(LobbyID);
		}

		// players and observers of a running match never message each other privately
		public bool InStartedMatchWith(Int64 a, Int64 b) =>
			State == ELobbyState.INGAME && GetMemberFromUserID(a) != null && GetMemberFromUserID(b) != null;

		// a group line from a running match reaches everyone except the others in that match, who read it in the history later
		public IEnumerable<Int64> OutsideStartedMatchOf(Int64 author, IEnumerable<Int64> others) =>
			others.Where(other => other == author || !InStartedMatchWith(author, other));

		public LobbyMember? GetMemberFromUserID(Int64 user_id)
		{
			foreach (LobbyMember memberEntry in Members)
			{
				if (memberEntry.UserID == user_id && memberEntry.SlotState == EPlayerType.SLOT_PLAYER)
				{
					return memberEntry;
				}
			}
			return null;
		}

		public LobbyMember? GetMemberFromSlot(int slotIndex)
		{
			if (slotIndex >= 0 && slotIndex < Members.Length)
			{
				return Members[slotIndex];
			}

			return null;
		}

		private static String FixMapPathForGame(string strMapPath)
		{
			strMapPath = String.Format(@"{0}\{1}", Path.GetFileNameWithoutExtension(strMapPath), strMapPath);
			return strMapPath;
		}

		public async Task UpdateMap(AppDbContext _db, string strMap, string strMapPath, bool bOfficialMap, int newMaxPlayers)
		{
			int oldMaxPlayers = MaxPlayers;
			MapName = strMap;
			MapPath = FixMapPathForGame(strMapPath);
			MapPathWire = strMapPath;
			IsMapOfficial = bOfficialMap;

			// close any slots that were open and now below the max, open anything not already occupied, up to new max
			foreach (var slot in Members)
			{
				if (slot.SlotIndex < newMaxPlayers)
				{
					if (slot.SlotState == EPlayerType.SLOT_CLOSED)
					{
						slot.SetPlayerSlotState(EPlayerType.SLOT_OPEN);
					}
				}

				if (slot.SlotIndex >= newMaxPlayers)
				{
					if (slot.SlotState == EPlayerType.SLOT_OPEN)
					{
						slot.SetPlayerSlotState(EPlayerType.SLOT_CLOSED);
					}
				}
			}

			// only if official, since we cant guarantee if they log in on another machine that the map is installed
			if (bOfficialMap)
			{
				await Database.Users.SetFavorite_Map(_db, Owner, strMapPath);
			}

			DirtyRetransmitLobbyList();
		}

		public async Task UpdateStartingCash(AppDbContext _db, UInt32 newStartingCash)
		{
			StartingCash = newStartingCash;

			await Database.Users.SetFavorite_StartingMoney(_db, Owner, (int)newStartingCash);

			DirtyRetransmitLobbyList();
		}

		public async Task UpdateLimitSuperweapons(AppDbContext _db, bool bLimitSuperweapons)
		{
			IsLimitSuperweapons = bLimitSuperweapons;

			await Database.Users.SetFavorite_LimitSuperweapons(_db, Owner, bLimitSuperweapons);

			DirtyRetransmitLobbyList();
		}

		public void ForceReady()
		{
			foreach (var member in Members)
			{
				member.SetReadyState(true);
			}

			DirtyRetransmit();
		}

		private int m_cachedAtStart_numHumans = -1;
		private int m_cachedAtStart_numOpen = -1;
		private int m_cachedAtStart_numClosed = -1;
		private int m_cachedAtStart_numAI = -1;

		// A match is recorded when at least two humans start it, with or without AI; one human against AI is not
		public static bool RecordsMatch(int humansAtStart) => humansAtStart >= 2;

		// From the counts cached at the start, so it still answers after players left
		public bool WasRecordedAtStart() => RecordsMatch(m_cachedAtStart_numHumans);

		public async Task UpdateState(ELobbyState state)
		{
			await RunExclusiveAsync(() =>
			{
				if (state != ELobbyState.INGAME) ClearMatchBridgesLocked();
				State = state;
				return Task.CompletedTask;
			});

			await OnStateUpdated(state);
		}

		public async Task<bool> TryStartMatch()
		{
			bool bStarted = await RunExclusiveAsync(() =>
			{
				if (State != ELobbyState.GAME_SETUP)
				{
					return Task.FromResult(false);
				}

				State = ELobbyState.INGAME;
				return Task.FromResult(true);
			});

			if (bStarted)
			{
				await OnStateUpdated(ELobbyState.INGAME);
			}

			return bStarted;
		}

		private async Task OnStateUpdated(ELobbyState state)
		{
			// if start, init our AC probe
			if (state == ELobbyState.INGAME)
			{
				// cache starting data, we use this later in replay/ss upload
				GetParticipantBreakdown(out int numHumans, out int numAI, out int numOpen, out int numClosed);
				m_cachedAtStart_numHumans = numHumans;
				m_cachedAtStart_numOpen = numOpen;
				m_cachedAtStart_numClosed = numClosed;
				m_cachedAtStart_numAI = numAI;

				// A start that records no match, or whose placeholder fails, must not send the match of an earlier start of this lobby
				MatchID = 0;

				if (WasRecordedAtStart())
				{
					try
					{
						// create placeholder
						using var scope = ServiceLocator.Services.CreateScope();
						var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
						await using var db = await factory.CreateDbContextAsync();
						await Database.MatchHistory.CreatePlaceholderMatchHistory(db, this, scope.ServiceProvider.GetRequiredService<MatchIdGenerator>());
					}
					catch (Exception ex)
					{
						s_log.LogError(ex, "Lobby {LobbyId}: UpdateState placeholder creation failed", LobbyID);
					}

					// calculate first probe time
					StartProbes(waitForLoad: true);
				}
				else
				{
					// disable probes
					m_ProbesEnabled = false;
				}


			}

			DirtyRetransmitLobbyList();

			foreach (LobbyMember member in Members)
			{
				if (member.IsHuman())
				{
					RealtimeHub.PublishPresence(member.UserID);
				}
			}
		}

		public void UpdateJoinability(ELobbyJoinability newJoinability)
		{
			if (LobbyType == ELobbyType.CustomGame && LobbyJoinability != newJoinability)
			{
				LobbyJoinability = newJoinability;
				DirtyRetransmitLobbyList();
			}
		}

		public void UpdateName(string name)
		{
			if (Name != name)
			{
				Name = name;
				DirtyRetransmitLobbyList();
			}
		}

		// the lobby list shows the camera height too
		public void UpdateMaxCameraHeight(UInt16 maxCamHeight)
		{
			if (maxCamHeight >= RealtimeHub.MinCameraHeight && maxCamHeight <= RealtimeHub.MaxCameraHeight)
			{
				MaximumCameraHeight = maxCamHeight;
				DirtyRetransmitLobbyList();
			}
		}

		// favourites holds the lobby preferences of the human members, a member without them falls back to random
		public void UpdateVanillaTeams(bool bVanillaTeams, IReadOnlyDictionary<Int64, UserLobbyPreferences>? favourites = null)
		{
			IsVanillaTeamsOnly = bVanillaTeams;
			ResetDisallowedSides(favourites);
			DirtyRetransmitLobbyList();
		}

		public void UpdateAllowObservers(bool bAllowObservers, IReadOnlyDictionary<Int64, UserLobbyPreferences>? favourites = null)
		{
			AllowObservers = bAllowObservers;
			ResetDisallowedSides(favourites);
			DirtyRetransmitLobbyList();
		}

		// A player or AI on a side the settings no longer allow plays their favourite army, or random when it is not allowed either.
		// A human also takes their favourite colour, or random when another slot holds it.
		private void ResetDisallowedSides(IReadOnlyDictionary<Int64, UserLobbyPreferences>? favourites)
		{
			foreach (LobbyMember member in Members.Where(m => (m.IsHuman() || m.IsAI()) && !IsAllowedSide(m.Side)))
			{
				UserLobbyPreferences? favourite = member.IsHuman() ? favourites?.GetValueOrDefault(member.UserID) : null;
				int side = favourite?.favorite_side ?? -1;
				member.SetSide(side != ClientFeatures.ObserverSide && IsAllowedSide(side) ? side : -1);
				if (favourite != null)
				{
					member.SetColor(ColorForJoiner(favourite.favorite_color, Members.Where(m => m != member && (m.IsHuman() || m.IsAI())).Select(m => m.Color)));
				}
			}
		}

		// A change the others must accept again clears every ready flag but keep's
		public void ResetReadyStates(LobbyMember? keep = null)
		{
			foreach (LobbyMember member in Members)
			{
				if (member != keep) member.SetReadyState(false);
			}

			DirtyRetransmit();
		}

	}
	public partial class LobbyMember
	{
		public Int64 UserID { get; private set; } = -999999;
		public string DisplayName { get; private set; } = "";

		[JsonIgnore]
		public int NameTag { get; private set; }

		internal void SetLobbyName(string name) => DisplayName = name;

		[JsonIgnore]
		public string DisplayNameNotDeduped { get; set; } = ""; // internal only, used for determining dedupe counts

		private bool m_Ready;
		public bool IsReady
		{
			get
			{
				// host is always ready
				if (SlotIndex == 0)
				{
					return true;
				}

				// AI is always ready
				if (IsAI())
				{
					return true;
				}

				return m_Ready;
			}
			set { m_Ready = value; }
		}

		public UInt16 Port { get; private set; } = 0;

		// The order in which members joined, the earliest present human inherits the host
		[JsonIgnore]
		public long JoinSequence { get; internal set; }

		public void UpdateSlotIndex(UInt16 index)
		{
			SlotIndex = index;
		}
		public int Side { get; private set; } = 0;
		public int Team { get; private set; } = -1;
		public int Color { get; private set; } = 0;
		public int StartingPosition { get; private set; } = 0;
		public bool HasMap { get; private set; } = false;

		public MapSuggestionLimit MapSuggestions { get; } = new();
		private readonly SessionRegistry m_sessions;

		public EPlayerType SlotState { get; private set; } = 0;
		public UInt16 SlotIndex { get; private set; } = 0;
		public string Region { get; private set; } = "Unknown";
		public string MiddlewareUserID
		{
			get
			{
				if (UserID != -1)
				{
					return m_sessions.GetMiddlewareIDForUser(UserID);
				}

				if (PlayerSession.TryGetTarget(out UserSession? session) && session != null)
				{
					return m_sessions.GetMiddlewareIDForUser(session.m_UserID);
				}

				return String.Empty;
			}
		}

		[JsonIgnore] // cant serialize refs
		private WeakReference<Lobby?> CurrentLobby = new(null);

		[JsonIgnore]
		private WeakReference<UserSession?> PlayerSession = new(null);

		public WeakReference<UserSession?> GetSession()
		{
			return PlayerSession;
		}

		public LobbyMember(Lobby owningLobby, UserSession? owningSession, Int64 UserID_in, string DisplayName_in, string strUndedupedDisplayName, UInt16 Port_in, int Side_in, int Color_in, int StartingPosition_in, EPlayerType SlotState_in, UInt16 SlotIndex_in, bool bHasMap_in, int nameTag_in = 0)
		{
			NameTag = nameTag_in;
			CurrentLobby = new WeakReference<Lobby?>(owningLobby);
			m_sessions = owningLobby.Sessions;
			PlayerSession = new WeakReference<UserSession?>(owningSession);

			UserID = UserID_in;
			DisplayName = DisplayName_in;
			DisplayNameNotDeduped = strUndedupedDisplayName;
			Port = Port_in;
			Side = Side_in;
			Color = Color_in;
			StartingPosition = StartingPosition_in;
			HasMap = bHasMap_in;
			SlotState = SlotState_in;
			SlotIndex = SlotIndex_in;

			IsReady = false;
			Region = owningSession == null ? "Unknown" : owningSession.GetFullContinentName();
		}

		public bool IsHuman() {  return SlotState == EPlayerType.SLOT_PLAYER; }
		public bool IsAI() { return SlotState == EPlayerType.SLOT_EASY_AI || SlotState == EPlayerType.SLOT_MED_AI || SlotState == EPlayerType.SLOT_BRUTAL_AI; }

		private void DirtyRetransmit()
		{
			CurrentLobby.TryGetTarget(out Lobby? lobby);
			lobby?.DirtyRetransmit();
		}

		private void DirtyRetransmitLobbyList()
		{
			CurrentLobby.TryGetTarget(out Lobby? lobby);
			lobby?.DirtyRetransmitLobbyList();
		}

		public void SetReadyState(bool bReady)
		{
			IsReady = bReady;

			DirtyRetransmit();
		}

		public void SetPlayerSlotState(EPlayerType newState)
		{
			SlotState = newState;

			// AI is always ready
			if (IsAI())
			{
				IsReady = true;
			}

			DirtyRetransmitLobbyList();
		}

		public async Task UpdateSide(AppDbContext _db, int newSide)
		{
			Side = newSide;

			// the favourite stays an army, so a closed observer seat can send its players back to it
			if (newSide != ClientFeatures.ObserverSide)
			{
				await Database.Users.SetFavorite_Side(_db, UserID, newSide);
			}

			DirtyRetransmit();
		}

		public async Task UpdateColor(AppDbContext _db, int newColor)
		{
			Color = newColor;
			// the observer seat has no colour, so it keeps the favourite of the last army
			if (Side != ClientFeatures.ObserverSide)
			{
				await Database.Users.SetFavorite_Color(_db, UserID, newColor);
			}

			DirtyRetransmit();
		}

		public void SetSide(int newSide)
		{
			Side = newSide;
			DirtyRetransmit();
		}

		public void SetColor(int newColor)
		{
			Color = newColor;
			DirtyRetransmit();
		}

		public void UpdateStartPos(int startpos)
		{
			StartingPosition = startpos;

			DirtyRetransmit();
		}

		public void UpdateTeam(int team)
		{
			Team = team;

			DirtyRetransmit();
		}

		public void UpdateHasMap(bool bHasMap)
		{
			HasMap = bHasMap;

			DirtyRetransmit();
		}
	}

	public enum ELobbyType
	{
		CustomGame = 0,
		QuickMatch = 1
	}

	public enum EKnownAnticheatID
	{
		NONE = -1,
		GO_INTEGRATED_AC = 0,
		EASY_ANTICHEAT = 9481
	}


	public partial class LobbyManager
	{
		private ConcurrentDictionary<Int64, Lobby> m_dictLobbies = new();

		// lobby ids come from database blocks, so no restart or other service copy reuses one
		private readonly LobbyIdAllocator m_lobbyIds;
		private readonly SessionRegistry m_sessions;
		private readonly MatchmakingQueue m_matchmaking;
		private readonly MatchResultService m_results;
		private readonly PlayerRatingService m_ratings;
		internal MatchmakingQueue Matchmaking => m_matchmaking;

		private readonly IServiceProvider _services;
		private readonly ILogger<LobbyManager> _logger;

		public LobbyManager(IServiceProvider services, IDbContextFactory<AppDbContext> membershipDbFactory, LobbyMembershipConnections membershipConnections, LobbyIdAllocator lobbyIds, ILogger<LobbyManager> logger, SessionRegistry sessions, MatchmakingQueue matchmaking, MatchResultService results, PlayerRatingService ratings)
		{
			_services = services;
			_logger = logger;
			this.membershipDbFactory = membershipDbFactory;
			this.membershipConnections = membershipConnections;
			m_lobbyIds = lobbyIds;
			m_sessions = sessions;
			m_matchmaking = matchmaking;
			m_results = results;
			m_ratings = ratings;
        }

        public async Task Cleanup()
		{
			// Remove any lobby that has 0 members and has been around for a bit (enough time for host to join)
			List<Lobby> lstLobbiesToRemove = new List<Lobby>();
			foreach (var kvPair in m_dictLobbies)
			{
				Lobby iterLobby = kvPair.Value;

				TimeSpan timeSinceCreated = DateTime.UtcNow.Subtract(iterLobby.TimeCreated);
				if (iterLobby.GetNumberOfHumans() == 0 && timeSinceCreated.TotalMinutes >= 1.0)
				{
					_logger.LogInformation("Garbage collecting lobby {LobbyId}", iterLobby.LobbyID);

					// mark for removal
					lstLobbiesToRemove.Add(iterLobby);
				}
			}

			foreach (Lobby lobbyToRemove in lstLobbiesToRemove)
			{
                // remove it, also commit it + update leaderboard
                if (await lobbyToRemove.TryMarkCompleteIfEmptyAsync()) await DeleteLobby(lobbyToRemove);
            }
		}

		// Lobbies that asked to be destroyed from a synchronous event callback. They are deleted from the tick loop so
		// the delete is properly awaited and its exceptions are observed (an `async void` handler would let a failure
		// escape unobserved and leave the lobby leaked in m_dictLobbies forever).
		private readonly ConcurrentQueue<Lobby> m_queueLobbiesNeedingDestroyed = new();

		private readonly SemaphoreSlim m_signalLobbiesNeedingDestroyed = new(0);

		private void HandleLobbyNeedsDestroyed(Lobby lobby)
		{
			m_queueLobbiesNeedingDestroyed.Enqueue(lobby);
			m_signalLobbiesNeedingDestroyed.Release();
		}

		// Long-running loop that destroys queued lobbies as soon as they are signalled. Kept separate from the
		// main lobby tick so a slow delete never blocks it. Never exits on an exception; only on cancellation.
		public async Task RunLobbyDestroyLoopAsync(CancellationToken cancellationToken)
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				try
				{
					await m_signalLobbiesNeedingDestroyed.WaitAsync(cancellationToken);
					await ProcessLobbiesNeedingDestroyed();
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Lobby destroy loop failed");
				}
			}
		}

		public async Task ProcessLobbiesNeedingDestroyed()
		{
			while (m_queueLobbiesNeedingDestroyed.TryDequeue(out Lobby? lobbyToDestroy))
			{
				if (lobbyToDestroy == null)
				{
					continue;
				}

				try
				{
					if (await lobbyToDestroy.TryMarkCompleteIfEmptyAsync()) await DeleteLobby(lobbyToDestroy);
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Failed to destroy lobby {LobbyId}", lobbyToDestroy.LobbyID);
				}
			}
		}

		public async Task<Int64> CreateLobby(AppDbContext _db, UserSession owningSession, string strOwnerDisplayName, string strName, string strMapName, string strMapPath, bool bMapOfficial, int maxPlayers,
			UInt16 hostPreferredPort, bool bVanillaTeams, bool bTrackStats, UInt32 starting_cash, bool bLimitSuperweapons, bool bPassworded, String strPassword, Int16 parentNetworkRoom, bool bAllowObservers,
			UInt16 maxCamHeight, GameBuild build, ELobbyType lobbyType, ELobbyJoinability joinability = ELobbyJoinability.Public, int ownerNameTag = 0, bool requireEasyAnticheat = false, bool twelveSlots = false)
		{
			// the id is taken before the membership gate so a block refill never holds it, a database failure throws before anything changes
			Int64 newLobbyID = await m_lobbyIds.NextAsync();

			using var membership = await AcquireMembershipGateAsync(owningSession.m_UserID);
			if (!IsCurrentSession(owningSession) || owningSession.IsRetired) return -1;
			_logger.LogInformation("Creating lobby for user {UserId}", owningSession.m_UserID);
			// cant own two lobbies at once, unless in gameplay
			await CleanupUserLobbiesNotStartedAsync(owningSession.m_UserID);

			_logger.LogDebug("User {UserId} leaving any lobby before creating a lobby", owningSession.m_UserID);
			await LeaveMembershipsAsync(owningSession.m_UserID);

			int rng_seed = new Random().Next();


			Lobby newLobby = new Lobby(m_sessions, newLobbyID, owningSession, strName, ELobbyState.GAME_SETUP, strMapName, strMapPath, bVanillaTeams, starting_cash, bLimitSuperweapons, bTrackStats, bPassworded, strPassword, bMapOfficial, rng_seed, parentNetworkRoom, bAllowObservers, maxCamHeight, build, maxPlayers, lobbyType, requireEasyAnticheat);
			newLobby.UpdateJoinability(joinability);
			newLobby.SetTwelveSlots(twelveSlots);
			m_dictLobbies[newLobbyID] = newLobby;

			newLobby.OnLobbyNeedsDestroyed += HandleLobbyNeedsDestroyed;

			if (lobbyType != ELobbyType.QuickMatch) // QuickMatch clients join after allocation.
			{
				var preferences = await Database.Users.GetUserLobbyPreferences(_db, owningSession.m_UserID);
				if (preferences != null && await newLobby.AddCreatorAsync(owningSession, strOwnerDisplayName, ownerNameTag, hostPreferredPort, preferences) == LobbyMembershipStatus.Success)
					RealtimeHub.PublishPresence(owningSession.m_UserID);
			}

			// Send initial lobby state and invalidate room listings.
			newLobby.DirtyRetransmitLobbyList();

			return newLobbyID;
		}

		public async Task Tick()
		{
			// the list flush runs first and apart from the lobbies, so a slow or failing lobby tick cannot hold back the list updates
			try
			{
				LobbyListPublisher.Flush(this);
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Lobby list flush failed");
			}

			foreach (var kvPair in m_dictLobbies)
			{
				try
				{
					await kvPair.Value.Tick();
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Tick of lobby {LobbyId} failed", kvPair.Key);
				}
			}

			await DropUnclaimedRestoredMembersAsync();
		}

		public int GetNumLobbies()
		{
			return m_dictLobbies.Count;
		}

		private async Task CleanupUserLobbiesNotStartedAsync(Int64 userID)
		{
			foreach (var lobby in GetPlayerOwnedLobbies(userID))
				if (await lobby.TryMarkCompleteIfEmptyAsync(userID, setupOnly: true)) await DeleteLobby(lobby);
		}

		public IEnumerable<Lobby> GetLobbies() => m_dictLobbies.Values;

		internal Lobby? GetLobbyOfMatch(long matchID) => matchID <= 0 ? null
			: m_dictLobbies.Values.FirstOrDefault(lobby => (long)lobby.MatchID == matchID && lobby.State == ELobbyState.INGAME);

		public Lobby? GetLobby(Int64 lobbyID)
		{
			if (m_dictLobbies.TryGetValue(lobbyID, out Lobby? lobby))
			{
				return lobby;
			}

			return null;
		}

		public Lobby? GetLobbyFiltered(Int64 lobbyID, bool bIncludePassword, bool bAllowInSetup, bool bAllowInGame, bool bAllowCompleted)
		{
			if (m_dictLobbies.TryGetValue(lobbyID, out Lobby? lobby))
			{
				bool bMeetsCriteria = true;

				if (lobby.IsPassworded && !bIncludePassword)
				{
					bMeetsCriteria = false;
				}

				if ((lobby.State == ELobbyState.GAME_SETUP || lobby.State == ELobbyState.COUNTDOWN) && !bAllowInSetup)
				{
					bMeetsCriteria = false;
				}

				if (lobby.State == ELobbyState.INGAME && !bAllowInGame)
				{
					bMeetsCriteria = false;
				}

				if (lobby.State == ELobbyState.COMPLETE && !bAllowCompleted)
				{
					bMeetsCriteria = false;
				}

				if (bMeetsCriteria)
				{
					return lobby;
				}
				else
				{
					return null;
				}
			}
			return null;
		}

		public Lobby? GetPlayerParticipantLobby(Int64 userID)
		{
			// TODO_LOBBY: Optimize this, maintain a dictionary of userid
			foreach (Lobby lobbyInst in m_dictLobbies.Values)
			{
				if (lobbyInst.GetMemberFromUserID(userID) != null)
				{
					return lobbyInst;
				}
			}

			return null;
		}

		public List<Lobby> GetPlayerOwnedLobbies(Int64 userID)
		{
			// NOTE: This function doesnt account for games in progress, the callee must process those (the owner can have left and orphaned the session if in-game)
			// TODO_LOBBY: Optimize this, maintain a dictionary of userid
			List<Lobby> lstLobbies = new List<Lobby>();
			foreach (Lobby lobbyInst in m_dictLobbies.Values)
			{
				if (lobbyInst.Owner == userID)
				{
					lstLobbies.Add(lobbyInst);
				}
			}

			return lstLobbies;
		}

		internal static async Task FinalizeMatch(MatchResultService results, AppDbContext db, Lobby lobby)
		{
			var changes = await results.FinishAsync(db, lobby);
			Realtime.RatingChanges.Publish((long)lobby.MatchID, ClientGames.RatedOf(lobby.Game), changes);
		}

		public async Task<bool> DeleteLobby(Lobby lobby)
		{
			try
			{
				using var scope = _services.CreateScope();
				var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
				await using var db = await factory.CreateDbContextAsync();

				if (lobby.State != ELobbyState.COMPLETE)
				{
					await lobby.UpdateState(ELobbyState.COMPLETE);
				}
				await lobby.FinalizeGate.WaitAsync();
				try
				{
					await FinalizeMatch(m_results, db, lobby);
				}
				finally
				{
					lobby.FinalizeGate.Release();
				}

				// delete
				bool bRemoved = m_dictLobbies.Remove(lobby.LobbyID, out _);

				if (bRemoved)
				{
					lobby.PublishLiveRemoval();
					lobby.PublishClosed();
					LobbyListPublisher.MarkDirty(lobby.LobbyID);

					lobby.OnLobbyNeedsDestroyed -= HandleLobbyNeedsDestroyed;
				}

				return bRemoved;
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "DeleteLobby failed");
				return false;
			}
		}

		// Finishes, rates and queues the match for the external leaderboards once every player reported, instead of waiting for the
		// last human to leave the lobby; the deletion finalizes it again, which changes nothing the first call did
		public async Task FinalizeIfEveryPlayerReported(Lobby lobby, UInt64 matchID)
		{
			if (!lobby.HasEveryPlayerReported() || !lobby.TryTakeEarlyPublication(matchID))
			{
				return;
			}

			try
			{
				using var scope = _services.CreateScope();
				var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
				await using var db = await factory.CreateDbContextAsync();

				await lobby.FinalizeGate.WaitAsync();
				try
				{
					// the lobby may have started another match while this report waited, and reports that leave the winner open are
					// settled by who left first, which only the lobby's deletion knows
					if (lobby.MatchID == matchID && await m_results.IsDecidedByReports(db, (long)matchID))
					{
						await FinalizeMatch(m_results, db, lobby);
					}
				}
				finally
				{
					lobby.FinalizeGate.Release();
				}
			}
			catch (Exception ex)
			{
				// the lobby's deletion finalizes the match as before
				_logger.LogError(ex, "Early finalize of match {MatchId} in lobby {LobbyId} failed", matchID, lobby.LobbyID);
			}
		}

		public bool IsUserInLobby(Lobby lobby, Int64 user_id)
		{
			LobbyMember? member = lobby.GetMemberFromUserID(user_id);
			return member != null;
		}
	}
}
