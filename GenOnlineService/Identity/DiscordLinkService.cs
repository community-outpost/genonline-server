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

using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;

namespace GenOnlineService.Identity
{
	// Links a player to the Discord account the bot takes for them. It hands that Discord user the player's staff permissions in
	// the bot, so a change follows the rank rule of roles
	public sealed class DiscordLinkService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, DiscordLinkRepository links, UserRepository users, RoleRepository roles)
	{
		// Discord ids are snowflakes, so anything else is a typo, and one above Int64.MaxValue cannot be stored
		public static bool TryParse(string? text, out Int64 discordUserID)
		{
			discordUserID = 0;
			string trimmed = text?.Trim() ?? String.Empty;
			return trimmed.Length is >= 15 and <= 20 && trimmed.All(Char.IsAsciiDigit) && Int64.TryParse(trimmed, out discordUserID) && discordUserID > 0;
		}

		public async Task<List<Int64>> AccountsOfAsync(ulong discordUserID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			return await links.AccountsOf(db, discordUserID);
		}

		public async Task<Result<DiscordBotLinkResponse>> GetAsync(long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			return Result.Success(new DiscordBotLinkResponse { DiscordUserId = (await links.Get(db, userID))?.ToString() });
		}

		public async Task<Result<DiscordBotLinkResponse>> SetAsync(Database.ModerationActor actor, long userID, string? discordUser)
		{
			if (!TryParse(discordUser, out long discordUserID))
			{
				return Result.Invalid("discord_user_id");
			}

			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (await CheckAsync(db, actor, userID) is Failure refused)
			{
				return refused;
			}

			(Database.DiscordBotLinkOutcome outcome, long? heldBy) = await links.Set(db, userID, discordUserID, actor);
			if (outcome == Database.DiscordBotLinkOutcome.InUse)
			{
				return Result.Fail(RestCodes.DiscordBotInUse, new { UserId = heldBy });
			}
			return Result.Success(new DiscordBotLinkResponse { DiscordUserId = discordUserID.ToString() });
		}

		public async Task<Result<Empty>> ClearAsync(Database.ModerationActor actor, long userID)
		{
			await using AppDbContext db = await dbFactory.CreateDbContextAsync();
			if (await CheckAsync(db, actor, userID) is Failure refused)
			{
				return refused;
			}
			return await links.Clear(db, userID, actor) ? Result.Success() : Result.NotFound("discord_bot_link");
		}

		// The rank rule of roles with no role changed: the caller outranks the player, so never links themself or a peer
		private async Task<Failure?> CheckAsync(AppDbContext db, Database.ModerationActor actor, long userID)
		{
			if (!await users.Exists(db, userID))
			{
				return Result.NotFound("user");
			}
			return RoleRules.Check(staffRoles, actor, await RoleRules.CallerRankAsync(staffRoles, roles, db, actor), userID, await RoleRules.RankAsync(staffRoles, roles, db, userID), []);
		}
	}
}
