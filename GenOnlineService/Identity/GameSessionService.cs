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
using System.Text.Json;

namespace GenOnlineService.Identity
{
	// Starts the game session of a sign-in, and ends every session of a user for staff
	public sealed class GameSessionService(IDbContextFactory<AppDbContext> dbFactory, AuditRepository audit, UserRepository users, Names.DisplayNameRepository names, SessionRegistry sessions,
		GameSessions registrations, SessionRevocation revocation, EvasionCheck evasion, AntiCheatRepository antiCheat, DeviceRepository devices, Rules.RuleEvents ruleEvents)
	{
		// The caller has checked the sign-in, the client and the body. A ban means the session was refused and nothing was registered
		public async Task<(PlayBan? Ban, string Name, int Tag)> RegisterAsync(Int64 userID, EUserSessionType sessionType, RegisteredClient client, string authorizationID, AuthSessionRequest body, string ipAddress)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();

			long? machineID = null;
			if (sessionType == EUserSessionType.GameClient)
			{
				machineID = await devices.RegisterUserDevice(db, userID, body.MachineGuid ?? "NONE", body.MacAddress ?? "NONE", body.VolumeSerial ?? "NONE", ipAddress);
				if (await evasion.CheckAsync(userID, ipAddress) is PlayBan ban)
				{
					return (ban, String.Empty, 0);
				}
			}

			(string Name, int Tag) name = await names.Get(db, userID) ?? (String.Empty, 0);

			await SessionHelpers.SetUsedLoggedIn(userID, sessionType, sessions);
			await sessions.ClearDataFromUser(userID, sessionType);
			await registrations.RegisterAsync(db, userID, sessionType, new GameSessionRegistration(authorizationID, client.ClientID, client.Game, DateTime.UtcNow, body.ExeCrc, body.IniCrc, body.AnticheatID ?? -1));
			if (sessionType == EUserSessionType.GameClient)
			{
				await Database.GameSessionStore.SetMachine(db, userID, sessionType, authorizationID, machineID);

				// staff review the finding, the player is not told, and an open finding with the same text is not raised again
				if (AntiCheatDataRules.Finding(client.Game, body.ContentHashes, body.DataArchives) is string finding
					&& !await antiCheat.HasOpenDeviceFinding(db, userID, finding))
				{
					await antiCheat.FlagAccountForReview_SuspectProbes(db, userID, 0, finding);
				}
			}
			AppMetrics.RecordAuthentication("session", client.ClientID, "success");
			ruleEvents.Raise(Rules.RuleEvent.Of(Rules.RuleTriggers.GameSession, userID, ipAddress, (Rules.RuleEventFields.Client, client.ClientID)));

			return (null, name.Name, name.Tag);
		}

		// The session of one type, whichever sign-in registered it
		public async Task EndAsync(Int64 userID, EUserSessionType sessionType)
		{
			await registrations.RemoveAsync(userID, sessionType);
			await revocation.CloseRealtime(userID, sessionType);
			await sessions.ClearDataFromUser(userID, sessionType);
		}

		// How many sign-ins it revoked, or null for an unknown user
		public async Task<int?> RevokeAllAsync(Int64 userID, Int64? tokenID, string tokenName)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, userID))
			{
				return null;
			}

			int revoked = await revocation.RevokeUser(userID, false, "revoke_sessions");

			audit.AddAuditRow(db, new AuditLogEntry
			{
				CreatedAt = DateTime.UtcNow,
				ActorKind = AuditActorKinds.ServiceAccount,
				ActorID = tokenID,
				Actor = tokenName,
				Action = "revoke_sessions",
				TargetKind = AuditTargetKinds.User,
				TargetID = userID,
				Source = "api",
				Details = JsonSerializer.Serialize(new { authorizations = revoked })
			});
			await db.SaveChangesAsync();

			return revoked;
		}
	}
}
