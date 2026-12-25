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
using Discord.Rest;
using GenOnlineService.Failover;
using GenOnlineService.Realtime;
using GenOnlineService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text;
using System;

// The way in for the callers that take no injection yet: it holds no state, every call goes to MatchmakingQueue
static class MatchmakingManager
{
	public static bool PlayerWidenSearch(UserSession playerSession) => MatchmakingQueue.Shared.PlayerWidenSearch(playerSession);
	public static IReadOnlyDictionary<UInt16, Playlist> GetPlaylists() => MatchmakingQueue.GetPlaylists();
	internal static Task CancelQueuedAsync(IReadOnlySet<UInt16> playlistIDs) => MatchmakingQueue.Shared.CancelQueuedAsync(playlistIDs);
	internal static HashSet<UserSession> QueuedSessions() => MatchmakingQueue.Shared.QueuedSessions();
	public static int GetTotalQueuedPlayersInPlaylist(UInt16 playlistID) => MatchmakingQueue.Shared.GetTotalQueuedPlayersInPlaylist(playlistID);
	public static Task Tick(SessionRegistry registry) => MatchmakingQueue.Shared.Tick(registry);
	internal static Task<bool> TryRequeueRegisteredPlayer(UserSession session, MatchRequeueReason reason) => MatchmakingQueue.Shared.TryRequeueRegisteredPlayer(session, reason);
	public static int MinSelectedMapsOf(Playlist playlist) => MatchmakingQueue.MinSelectedMapsOf(playlist);
	internal static Task<MatchmakingQueue.ERegisterResult> RegisterPlayer(UserSession plr, UInt16 playlistID, IReadOnlyList<int> mapIndices, GameBuild build, SessionRegistry registry) => MatchmakingQueue.Shared.RegisterPlayer(plr, playlistID, mapIndices, build, registry);
	internal static Task<MatchmakingQueue.MatchmakingDetachment> DetachSessionAsync(UserSession player) => MatchmakingQueue.Shared.DetachSessionAsync(player);
	public static Task DeregisterPlayerAsync(UserSession player) => MatchmakingQueue.DeregisterPlayerAsync(player);
	internal static bool HasRestoredTickets => MatchmakingQueue.Shared.HasRestoredTickets;
	internal static bool HasRestoredTicket(long userID) => MatchmakingQueue.Shared.HasRestoredTicket(userID);
	internal static long[] RestoredTicketUsers() => MatchmakingQueue.Shared.RestoredTicketUsers();
	internal static Action<long> PublishPresence { get => MatchmakingQueue.PublishPresence; set => MatchmakingQueue.PublishPresence = value; }
	internal static bool HoldFormation { get => MatchmakingQueue.Shared.HoldFormation; set => MatchmakingQueue.Shared.HoldFormation = value; }
	internal static void ForceLivePublish() => MatchmakingQueue.Shared.ForceLivePublish();
	internal static Task<IReadOnlyCollection<(UserSession Session, QueueTicketLive Ticket)>> ReleaseQueueAsync() => MatchmakingQueue.Shared.ReleaseQueueAsync();
	internal static void DropAllLocal() => MatchmakingQueue.Shared.DropAllLocal();
	internal static QueueLive CaptureQueue() => MatchmakingQueue.Shared.CaptureQueue();
	internal static int RestoreQueue(QueueLive queue, long graceMs) => MatchmakingQueue.Shared.RestoreQueue(queue, graceMs);
	internal static void AddRestoredTicket(QueueTicketLive ticket, long graceMs) => MatchmakingQueue.Shared.AddRestoredTicket(ticket, graceMs);
	internal static void DropExpiredRestoredTickets() => MatchmakingQueue.Shared.DropExpiredRestoredTickets();
	internal static Task<bool> ReattachRestoredTicketAsync(UserSession session, SessionRegistry registry) => MatchmakingQueue.Shared.ReattachRestoredTicketAsync(session, registry);
}
