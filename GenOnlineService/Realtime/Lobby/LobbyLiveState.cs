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
using System.Globalization;

namespace GenOnlineService
{
	// Live state of one lobby: captured under the lobby gate on the owner, restored on the copy that takes over
	public partial class Lobby
	{
		private int m_LiveDirty = 1;
		private int m_LiveRemoved;
		private long m_LiveNextRefresh;
		private long m_LiveNextRewrite;
		private int m_LiveGeneration = -1;
		private string? m_LivePublished;

		// Set while a planned handover gives this lobby to another copy, the tick then writes nothing of it
		private int m_MovingAway;

		internal bool IsMovingAway => Volatile.Read(ref m_MovingAway) != 0;

		// A quick match start or abort that decided under the gate holds the lobby, a forced move waits for it
		private int m_StartReservations;

		internal Task<bool> TryReserveForStartAsync() => RunExclusiveAsync(() =>
		{
			if (IsMovingAway)
			{
				return Task.FromResult(false);
			}
			Interlocked.Increment(ref m_StartReservations);
			return Task.FromResult(true);
		});

		internal void ReleaseStartReservation() => Interlocked.Decrement(ref m_StartReservations);

		// A countdown restored from another copy runs to its deadline without the mesh watch, the members reconnect meanwhile
		private bool m_RestoredCountdown;

		private void MarkLiveDirty() => Volatile.Write(ref m_LiveDirty, 1);

		// Process counters start at a time based value, so a check or probe id of an earlier copy never matches one of this copy
		private static Int64 ProcessCounterStart() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;

		// a changed lobby, a new generation or the refresh interval captures the state under the gate and queues it outside, only when it differs
		private async Task PublishLiveStateAsync()
		{
			if (!RealtimeLiveState.Writing || Volatile.Read(ref m_LiveRemoved) != 0 || IsMovingAway)
			{
				return;
			}

			long now = Environment.TickCount64;
			int generation = RealtimeLiveState.Generation;
			bool dirty = Interlocked.Exchange(ref m_LiveDirty, 0) != 0;
			if (!dirty && generation == m_LiveGeneration && now < m_LiveNextRefresh)
			{
				return;
			}

			LobbyLive live = await RunExclusiveAsync(() => Task.FromResult(CaptureLiveLocked()));
			string json = LiveJson.Data(live);
			m_LiveNextRefresh = now + RealtimeLiveState.RefreshMs;

			// an unchanged lobby is written again only when rewrite_ms asks for it, compare on write keeps late writes out
			bool rewrite = RealtimeLiveState.RewriteMs > 0 && now >= m_LiveNextRewrite;
			if (!rewrite && generation == m_LiveGeneration && String.Equals(json, m_LivePublished, StringComparison.Ordinal))
			{
				return;
			}

			m_LiveNextRewrite = now + RealtimeLiveState.RewriteMs;
			m_LivePublished = json;
			m_LiveGeneration = generation;
			RealtimeLiveState.Set(LiveKeys.Lobby(LobbyID), json);

			// a delete that raced this write is queued again behind it
			if (Volatile.Read(ref m_LiveRemoved) != 0)
			{
				RealtimeLiveState.Delete(LiveKeys.Lobby(LobbyID));
			}
		}

		// A lobby that left this copy without being destroyed writes nothing more, its stored state belongs to another owner
		internal void MarkReplaced() => Volatile.Write(ref m_LiveRemoved, 1);

		internal void PublishLiveRemoval()
		{
			if (Interlocked.Exchange(ref m_LiveRemoved, 1) == 0)
			{
				RealtimeLiveState.Delete(LiveKeys.Lobby(LobbyID));
			}
		}

		private static LiveBuild LiveBuildOf(GameBuild build) => new LiveBuild { Game = build.Game, ExeCrc = build.ExeCRC, IniCrc = build.IniCRC, AnticheatId = (int)build.AnticheatID };

		private static GameBuild GameBuildOf(LiveBuild build) => new GameBuild(build.Game ?? String.Empty, build.ExeCrc, build.IniCrc, (EKnownAnticheatID)build.AnticheatId);

		private static string Id(Int64 value) => value.ToString(CultureInfo.InvariantCulture);

		internal LobbyLive CaptureLiveLocked()
		{
			long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			LobbyStartData? start = m_StartData;
			EStartPhase phase = m_StartPhase;
			return new LobbyLive
			{
				Id = LobbyID,
				Type = (int)LobbyType,
				State = (int)State,
				Owner = Owner,
				Name = Name,
				MapName = MapName,
				MapPath = MapPathWire,
				MapOfficial = IsMapOfficial,
				MatchId = MatchID,
				CreatedAt = TimeCreated,
				StartedAt = TimeStarted,
				VanillaTeams = IsVanillaTeamsOnly,
				StartingCash = StartingCash,
				LimitSuperweapons = IsLimitSuperweapons,
				TrackStats = IsTrackingStats,
				Passworded = IsPassworded,
				Password = Password,
				AllowObservers = AllowObservers,
				TwelveSlots = TwelveSlots,
				AllowArmySelection = AllowArmySelection,
				BotOpponent = IsBotOpponent,
				PlaylistId = PlaylistID,
				Build = LiveBuildOf(Build),
				NetworkRoomId = NetworkRoomID,
				RngSeed = RNGSeed,
				Region = Region,
				Latitude = m_dHostLatitude,
				Longitude = m_dHostLongitude,
				MaxCameraHeight = MaximumCameraHeight,
				Joinability = (int)LobbyJoinability,
				Slots = Members.Select(member => new LobbyMemberLive
				{
					SlotIndex = member.SlotIndex,
					SlotState = (int)member.SlotState,
					UserId = member.UserID,
					DisplayName = member.DisplayName,
					NameNotDeduped = member.DisplayNameNotDeduped,
					NameTag = member.NameTag,
					Ready = member.IsReadyStored,
					Port = member.Port,
					Side = member.Side,
					Team = member.Team,
					Color = member.Color,
					StartPosition = member.StartingPosition,
					HasMap = member.HasMap,
					JoinSequence = member.JoinSequence,
					Region = member.Region
				}).ToList(),
				EverMembers = m_EverMemberUserIDs.Keys.OrderBy(id => id).ToList(),
				MemberLeftAt = TimeMemberLeft.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
				MatchedUserIds = MatchedUserIDs.OrderBy(id => id).ToList(),
				BannedUserIds = BannedUserIDs.OrderBy(id => id).ToList(),
				Invites = Invites.Where(invite => invite.Value.Expires > DateTime.UtcNow).OrderBy(invite => invite.Key)
					.Select(invite => new LobbyInviteLive { UserId = invite.Key, Id = invite.Value.Id, ExpiresAt = invite.Value.Expires }).ToList(),
				StartPhase = phase switch { EStartPhase.Countdown => "countdown", EStartPhase.MeshCheck => "mesh_check", _ => "none" },
				CountdownEndsAtMs = phase == EStartPhase.Countdown && m_TimeCountdownEnds > 0 ? nowMs + Math.Max(0, m_TimeCountdownEnds - Environment.TickCount64) : null,
				Start = start == null ? null : new LobbyStartLive
				{
					MatchId = start.MatchId,
					RngSeed = start.RngSeed,
					RefereeOrder = start.RefereeOrder.ToList(),
					ScreenshotUrls = start.ScreenshotURLs.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
					MatchKeys = start.MatchKeys?.ToDictionary()
				},
				Mesh = new LobbyMeshLive
				{
					CheckId = FullMeshCheckID,
					Attempt = FullMeshCheckAttempt,
					LastOutcome = LastFullMeshConnectivityCheckOutcome,
					LastFailureReason = LastFullMeshCheckFailureReason,
					Pending = PendingFullMeshConnectivityChecks
				},
				ReportedConnections = m_ReportedConnections.Keys.OrderBy(pair => pair.Reporter).ThenBy(pair => pair.Peer).Select(pair => new[] { pair.Reporter, pair.Peer }).ToList(),
				PeerPairs = m_PeerPairs.All().OrderBy(pair => pair.Low).ThenBy(pair => pair.High).Select(pair => new PeerPairLive { Low = pair.Low, High = pair.High, Attempt = pair.State?.Attempt ?? 0, Step = pair.State?.Step ?? 0, Winner = pair.Winner }).ToList(),
				AtStart = m_cachedAtStart_numHumans < 0 ? null : new LobbyCountsLive { Humans = m_cachedAtStart_numHumans, Ai = m_cachedAtStart_numAI, Open = m_cachedAtStart_numOpen, Closed = m_cachedAtStart_numClosed },
				AbandonedInGame = TimePlayerAbandonedIngame.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
				ReportedOutcomes = ReportedOutcomes.OrderBy(entry => entry.Key).ToDictionary(entry => Id(entry.Key), entry => entry.Value),
				ProbesEnabled = m_ProbesEnabled,
				Referee = CaptureRefereeLocked()
			};
		}

		private static Int64 ParseID(string text) => Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int64 id) ? id : throw new FormatException($"'{text}' is no user id");

		// a finished lobby, or a quick match setup that the queue restores as tickets
		internal static string? SkipReasonOf(LobbyLive live)
		{
			ELobbyState state = (ELobbyState)live.State;
			if (state == ELobbyState.COMPLETE || state == ELobbyState.UNKNOWN)
			{
				return "finished";
			}
			if ((ELobbyType)live.Type == ELobbyType.QuickMatch && state != ELobbyState.INGAME)
			{
				return "quick_match_setup";
			}
			return null;
		}

		// The seats and the start of a stored match only, for a copy that does not run it: FromLive would start its probes here too
		internal static Lobby SeatsOf(LobbyLive live)
		{
			Lobby lobby = new Lobby(SessionRegistry.Shared, new Realtime.RealtimeLobbyClients(SessionRegistry.Shared)) { LobbyID = live.Id, State = (ELobbyState)live.State, TimeStarted = live.StartedAt ?? live.CreatedAt };
			lobby.Members = live.Slots.Select(slot => LobbyMember.FromLive(lobby, slot)).ToArray();
			return lobby;
		}

		// No member sessions yet, no pending checks or probes; the countdown continues and a mesh check goes back to setup
		internal static Lobby FromLive(LobbyLive live, SessionRegistry? sessions = null, ILobbyClients? clients = null, LobbyRecords? records = null)
		{
			if (live.Id <= 0 || (live.Slots.Count != DefaultSlotCount && live.Slots.Count != ExtendedSlotCount) || live.Slots.Select(slot => slot.SlotIndex).Distinct().Count() != live.Slots.Count
				|| live.Slots.Any(slot => slot.SlotIndex < 0 || slot.SlotIndex >= live.Slots.Count || !Enum.IsDefined(typeof(EPlayerType), slot.SlotState))
				|| !Enum.IsDefined(typeof(ELobbyState), live.State) || !Enum.IsDefined(typeof(ELobbyType), live.Type))
			{
				throw new FormatException($"Lobby {live.Id} has an unreadable slot layout or state");
			}

			// shortcut: a caller without a registry (the tests) gets the shared one, drop the default when they pass theirs
			sessions ??= SessionRegistry.Shared;
			Lobby lobby = new Lobby(sessions, clients ?? new Realtime.RealtimeLobbyClients(sessions), records);
			lobby.LobbyID = live.Id;
			lobby.Owner = live.Owner;
			lobby.Name = live.Name ?? String.Empty;
			lobby.State = (ELobbyState)live.State;
			lobby.MapName = live.MapName ?? String.Empty;
			lobby.MapPath = FixMapPathForGame(live.MapPath ?? String.Empty);
			lobby.MapPathWire = live.MapPath ?? String.Empty;
			lobby.IsMapOfficial = live.MapOfficial;
			lobby.MatchID = live.MatchId;
			lobby.TimeCreated = live.CreatedAt;
			lobby.TimeStarted = live.StartedAt ?? (lobby.State == ELobbyState.INGAME ? live.CreatedAt : null);
			lobby.IsVanillaTeamsOnly = live.VanillaTeams;
			lobby.StartingCash = live.StartingCash;
			lobby.IsLimitSuperweapons = live.LimitSuperweapons;
			lobby.IsTrackingStats = live.TrackStats;
			lobby.IsPassworded = live.Passworded;
			lobby.Password = live.Password ?? String.Empty;
			lobby.AllowObservers = live.AllowObservers;
			lobby.TwelveSlots = live.TwelveSlots;
			lobby.AllowArmySelection = live.AllowArmySelection;
			lobby.IsBotOpponent = live.BotOpponent;
			lobby.PlaylistID = live.PlaylistId;
			GameBuild build = GameBuildOf(live.Build ?? new LiveBuild());
			lobby.Game = build.Game;
			lobby.ExeCRC = build.ExeCRC;
			lobby.IniCRC = build.IniCRC;
			lobby.AnticheatID = LobbyAnticheat.RequirementOf(build.AnticheatID == EKnownAnticheatID.EASY_ANTICHEAT);
			lobby.NetworkRoomID = live.NetworkRoomId;
			lobby.RNGSeed = live.RngSeed;
			lobby.Region = live.Region ?? String.Empty;
			lobby.m_dHostLatitude = live.Latitude;
			lobby.m_dHostLongitude = live.Longitude;
			lobby.MaximumCameraHeight = live.MaxCameraHeight;
			lobby.LobbyType = (ELobbyType)live.Type;
			lobby.LobbyJoinability = (ELobbyJoinability)live.Joinability;

			LobbyMember[] members = new LobbyMember[live.Slots.Count];
			foreach (LobbyMemberLive slot in live.Slots)
			{
				members[slot.SlotIndex] = LobbyMember.FromLive(lobby, slot);
			}
			lobby.Members = members;
			lobby.m_JoinCounter = members.Max(member => member.JoinSequence);

			foreach (long userID in live.EverMembers ?? new())
			{
				lobby.m_EverMemberUserIDs[userID] = 0;
			}
			foreach ((string userID, DateTime at) in live.MemberLeftAt ?? new())
			{
				lobby.TimeMemberLeft[ParseID(userID)] = at;
			}
			foreach (long userID in live.MatchedUserIds ?? new())
			{
				lobby.MatchedUserIDs.Add(userID);
			}
			foreach (long userID in live.BannedUserIds ?? new())
			{
				lobby.BannedUserIDs.Add(userID);
			}
			foreach (LobbyInviteLive invite in live.Invites ?? new())
			{
				lobby.Invites[invite.UserId] = new LobbyInviteEntry(invite.Id, DateTime.SpecifyKind(invite.ExpiresAt, DateTimeKind.Utc));
			}
			foreach ((string userID, DateTime at) in live.AbandonedInGame ?? new())
			{
				lobby.TimePlayerAbandonedIngame[ParseID(userID)] = at;
			}
			foreach ((string userID, bool won) in live.ReportedOutcomes ?? new())
			{
				lobby.ReportedOutcomes[ParseID(userID)] = won;
			}

			// pairs that reported connected need no new StartSignalling when their members reconnect
			foreach (long[] pair in live.ReportedConnections ?? new())
			{
				if (pair.Length == 2)
				{
					lobby.m_ReportedConnections[(pair[0], pair[1])] = 0;
				}
			}
			foreach (PeerPairLive pair in live.PeerPairs ?? new())
			{
				lobby.m_PeerPairs.Restore(pair.Low, pair.High, pair.Attempt > 0 ? new PeerPairState(pair.Attempt, pair.Step) : null, ConnectionOrder.IsTransportName(pair.Winner) ? pair.Winner : null);
			}

			if (live.AtStart != null)
			{
				lobby.m_cachedAtStart_numHumans = live.AtStart.Humans;
				lobby.m_cachedAtStart_numAI = live.AtStart.Ai;
				lobby.m_cachedAtStart_numOpen = live.AtStart.Open;
				lobby.m_cachedAtStart_numClosed = live.AtStart.Closed;
			}
			if (live.Start != null)
			{
				lobby.m_StartData = new LobbyStartData(live.Start.MatchId, live.Start.RngSeed,
					(live.Start.ScreenshotUrls ?? new()).ToDictionary(entry => ParseID(entry.Key), entry => entry.Value), live.Start.RefereeOrder ?? [],
					live.Start.MatchKeys);
			}

			lobby.m_restoredReferee = live.Referee;

			// the last outcome stays readable, the check itself is over on this copy
			lobby.LastFullMeshConnectivityCheckOutcome = live.Mesh?.LastOutcome;
			lobby.LastFullMeshCheckFailureReason = live.Mesh?.LastFailureReason;
			lobby.FullMeshCheckID = 0;
			lobby.FullMeshCheckAttempt = 0;

			if (lobby.State == ELobbyState.COUNTDOWN)
			{
				if (live.StartPhase == "countdown" && live.CountdownEndsAtMs is long endsAt)
				{
					long remaining = Math.Max(0, endsAt - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
					lobby.m_StartPhase = EStartPhase.Countdown;
					lobby.m_TimeCountdownEnds = Environment.TickCount64 + remaining;
					lobby.m_RestoredCountdown = true;
				}
				else
				{
					lobby.State = ELobbyState.GAME_SETUP;
					lobby.LastFullMeshConnectivityCheckOutcome = false;
					lobby.LastFullMeshCheckFailureReason = "failover";
				}
			}

			// probes start over, a probe sent by the earlier copy is never expected here
			if (lobby.State == ELobbyState.INGAME && live.ProbesEnabled)
			{
				lobby.StartProbes(waitForLoad: false);
			}

			lobby.DirtyRetransmitLobbyList();
			return lobby;
		}

		internal IReadOnlyList<Int64> MembersWithoutSession() => Members
			.Where(member => member.IsHuman() && !member.HasLiveSession())
			.Select(member => member.UserID)
			.ToArray();

		// false when the seat is gone or already taken
		internal Task<bool> AttachRestoredMemberAsync(UserSession session) => RunExclusiveAsync(() =>
		{
			LobbyMember? member = GetMemberFromUserID(session.m_UserID);
			if (member == null || member.HasLiveSession() || State == ELobbyState.COMPLETE || IsMovingAway)
			{
				return Task.FromResult(false);
			}

			member.AttachSession(session);
			session.UpdateSessionLobbyID(LobbyID);
			NoteHandoverReturnLocked(session);
			if (State == ELobbyState.INGAME)
			{
				session.RegisterHistoricMatchID(MatchID, member.SlotIndex, member.Side, TimeCreated);
			}
			DirtyRetransmit();
			return Task.FromResult(true);
		});

		// Quiet for a handover: setup with no countdown, mesh check or start in progress, or in game, under the lobby gate
		private bool IsQuietLocked() => State == ELobbyState.INGAME
			|| (State == ELobbyState.GAME_SETUP && LobbyType == ELobbyType.CustomGame && m_StartPhase == EStartPhase.None && !PendingFullMeshConnectivityChecks);

		// The final state for a handover when the lobby is quiet or forced, null otherwise; from then on the tick writes nothing of it
		internal Task<LobbyLive?> BeginMoveAsync(bool force) => RunExclusiveAsync(() =>
		{
			if (IsMovingAway || State == ELobbyState.COMPLETE || Volatile.Read(ref m_LiveRemoved) != 0 || Volatile.Read(ref m_StartReservations) > 0 || (!force && !IsQuietLocked()))
			{
				return Task.FromResult<LobbyLive?>(null);
			}
			Volatile.Write(ref m_MovingAway, 1);
			return Task.FromResult<LobbyLive?>(CaptureLiveLocked());
		});

		internal void CancelMove()
		{
			Volatile.Write(ref m_MovingAway, 0);
			MarkLiveDirty();
		}

		// connected or inside their reconnect grace
		internal IReadOnlyCollection<UserSession> MemberSessions() => Members
			.Where(member => member.IsHuman())
			.Select(member => member.GetSession().TryGetTarget(out UserSession? session) ? session : null)
			.Where(session => session != null && !session.IsRetired)
			.Cast<UserSession>()
			.ToArray();

		// replaces a stale local copy of the lobby
		internal void SeatLocked(UserSession session)
		{
			LobbyMember? member = GetMemberFromUserID(session.m_UserID);
			if (member != null && !member.HasLiveSession())
			{
				member.AttachSession(session);
				session.UpdateSessionLobbyID(LobbyID);
			}
		}

		// Frees the seat of a member that a newer restored lobby also holds, before the lobby is live
		internal void RemoveRestoredSeat(Int64 userID, bool voluntary = false)
		{
			LobbyMember? member = GetMemberFromUserID(userID);
			if (member != null && !member.HasLiveSession() && RemoveMemberLocked(member) && voluntary)
			{
				NoteRefereeLeaverLocked(userID);
			}
		}

		// as the end of a reconnect grace does, or as a leave when the player left on its own during a handover
		internal async Task<bool> DropRestoredMemberAsync(Int64 userID, bool voluntary = false)
		{
			LobbyMember? removed = await RunExclusiveAsync(() =>
			{
				LobbyMember? member = GetMemberFromUserID(userID);
				if (member == null || member.HasLiveSession())
				{
					return Task.FromResult<LobbyMember?>(null);
				}
				if (State == ELobbyState.INGAME && !voluntary)
				{
					RecordPlayerIngameAbandon(userID);
				}
				bool removedNow = RemoveMemberLocked(member);
				if (removedNow && voluntary)
				{
					NoteRefereeLeaverLocked(userID);
				}
				return Task.FromResult(removedNow ? member : null);
			});
			if (removed != null)
			{
				PublishMemberRemoval(removed, graceEnded: !voluntary);
			}
			return removed != null;
		}
	}

	public partial class LobbyMember
	{
		// The stored ready flag, IsReady also answers true for the host and AI slots
		internal bool IsReadyStored => m_Ready;

		internal bool HasLiveSession() => PlayerSession.TryGetTarget(out UserSession? session) && session != null && !session.IsRetired;

		internal void AttachSession(UserSession session) => PlayerSession = new WeakReference<UserSession?>(session);

		internal static LobbyMember FromLive(Lobby lobby, LobbyMemberLive slot)
		{
			LobbyMember member = new LobbyMember(lobby, null, slot.UserId, slot.DisplayName ?? String.Empty, slot.NameNotDeduped ?? String.Empty, slot.Port, slot.Side, slot.Color,
				slot.StartPosition, (EPlayerType)slot.SlotState, (UInt16)slot.SlotIndex, slot.HasMap, slot.NameTag);
			member.Team = slot.Team;
			member.m_Ready = slot.Ready;
			member.Region = slot.Region ?? "Unknown";
			member.JoinSequence = slot.JoinSequence;
			return member;
		}
	}
}
