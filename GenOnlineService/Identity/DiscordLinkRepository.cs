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
	// The Discord accounts the bot treats as GenOnline accounts, by a link staff set or by a sign-in with that Discord account
	public sealed class DiscordLinkRepository
	{
		// The accounts one Discord user acts for in the bot, those signing in with it first
		public async Task<List<Int64>> AccountsOf(AppDbContext db, ulong discordUserID)
		{
			string externUid = discordUserID.ToString();
			List<Int64> accounts = await db.Identities.AsNoTracking()
				.Where(i => i.Provider == IdentityProviders.Discord && i.ExternUid == externUid)
				.Select(i => i.UserID)
				.ToListAsync();
			if (discordUserID <= Int64.MaxValue && await UserOf(db, (Int64)discordUserID) is Int64 botLinked && !accounts.Contains(botLinked))
			{
				accounts.Add(botLinked);
			}
			return accounts;
		}

		public async Task<Int64?> Get(AppDbContext db, Int64 userID)
		{
			return await db.DiscordBotLinks.AsNoTracking().Where(l => l.UserID == userID).Select(l => (Int64?)l.DiscordUserID).FirstOrDefaultAsync();
		}

		public async Task<Int64?> UserOf(AppDbContext db, Int64 discordUserID)
		{
			return await db.DiscordBotLinks.AsNoTracking().Where(l => l.DiscordUserID == discordUserID).Select(l => (Int64?)l.UserID).FirstOrDefaultAsync();
		}

		// Replaces the account's link and refuses a Discord account another GenOnline account holds, so one Discord user never acts as two
		public async Task<(Database.DiscordBotLinkOutcome Outcome, Int64? HeldBy)> Set(AppDbContext db, Int64 userID, Int64 discordUserID, Database.ModerationActor actor)
		{
			Int64? holder = await UserOf(db, discordUserID);
			if (holder == userID)
			{
				return (Database.DiscordBotLinkOutcome.Unchanged, null);
			}
			if (holder != null)
			{
				return (Database.DiscordBotLinkOutcome.InUse, holder);
			}

			DateTime now = DateTime.UtcNow;
			DiscordBotLink? existing = await db.DiscordBotLinks.AsTracking().FirstOrDefaultAsync(l => l.UserID == userID);
			Int64? previous = existing?.DiscordUserID;
			if (existing == null)
			{
				db.DiscordBotLinks.Add(new DiscordBotLink { UserID = userID, DiscordUserID = discordUserID, LinkedBy = actor.Name, LinkedAt = now });
			}
			else
			{
				existing.DiscordUserID = discordUserID;
				existing.LinkedBy = actor.Name;
				existing.LinkedAt = now;
			}
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.DiscordBotLink, AuditTargetKinds.User, userID, null, new { discord_user_id = discordUserID.ToString(), previous = previous?.ToString() }, now));

			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another account took that Discord user meanwhile
				db.ChangeTracker.Clear();
				return (Database.DiscordBotLinkOutcome.InUse, await UserOf(db, discordUserID));
			}

			return (Database.DiscordBotLinkOutcome.Linked, null);
		}

		public async Task<bool> Clear(AppDbContext db, Int64 userID, Database.ModerationActor actor)
		{
			DiscordBotLink? existing = await db.DiscordBotLinks.AsTracking().FirstOrDefaultAsync(l => l.UserID == userID);
			if (existing == null)
			{
				return false;
			}

			db.DiscordBotLinks.Remove(existing);
			db.AuditLog.Add(Database.Moderation.Entry(actor, ModerationActions.DiscordBotUnlink, AuditTargetKinds.User, userID, null, new { discord_user_id = existing.DiscordUserID.ToString() }, DateTime.UtcNow));
			await db.SaveChangesAsync();
			return true;
		}
	}
}
