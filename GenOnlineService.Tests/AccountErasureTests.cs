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

using System.Text.Json.Nodes;
using GenOnlineService.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// Erasure on request (Privacy Policy, "Your rights"): personal data goes, the account id stays so matches, ratings and bans
// keep it, the name leaves the matches, and an active ban keeps the device ids and provider links until it ends
public class AccountErasureTests
{
	private const long MatchID = 700001;
	private static readonly Database.ModerationActor Operator = new() { Kind = AuditActorKinds.Cli, Name = "cli:operator", Source = ModerationSources.Cli };

	private sealed record Seeded(long Erased, long Other);

	private static async Task<Seeded> Seed(ProbeDatabase probe, bool banned)
	{
		await using AppDbContext db = probe.Open();
		DateTime now = DateTime.UtcNow;
		var user = new User
		{
			Username = "Hunter", UsernameNormalized = NameNormalizer.Normalize("Hunter"), NameTag = 1234,
			Email = "hunter@example.org", EmailNormalized = NameNormalizer.Normalize("hunter@example.org"), EmailConfirmedAt = now,
			PasswordHash = "hash", SecurityStamp = "old-stamp", TwoFactorEnabled = true, AuthenticatorKey = "protected-key",
			LockoutEndAt = now.AddMinutes(5), FailedSignInCount = 2, LastSignInAt = now, RenamedAt = now, CreatedAt = now.AddYears(-1), UpdatedAt = now
		};
		var other = new User { Username = "Friend", UsernameNormalized = NameNormalizer.Normalize("Friend"), NameTag = 4321, Email = "friend@example.org", EmailNormalized = NameNormalizer.Normalize("friend@example.org"), CreatedAt = now, UpdatedAt = now };
		db.Users.AddRange(user, other);
		await db.SaveChangesAsync();
		long id = user.ID, otherID = other.ID;

		db.UserUsernameHistory.Add(new UserUsernameHistory { UserID = id, Username = "OldName", NameTag = 1, ChangedAt = now, ChangedBy = "user:1" });
		db.UserRecoveryCodes.Add(new UserRecoveryCode { UserID = id, CodeHash = new string('a', 64), CreatedAt = now });
		db.UserAgreements.Add(new UserAgreement { UserID = id, Document = "terms", Version = "1", AgreedAt = now });
		db.Identities.Add(new UserIdentity { UserID = id, Provider = IdentityProviders.Steam, ExternUid = "76561190000000001", CreatedAt = now });
		db.Identities.Add(new UserIdentity { UserID = otherID, Provider = IdentityProviders.Steam, ExternUid = "76561190000000002", CreatedAt = now });
		db.Friendships.Add(new Friendship { UserIdLow = Math.Min(id, otherID), UserIdHigh = Math.Max(id, otherID), CreatedAt = now });
		db.FriendRequests.Add(new FriendRequest { FromUserId = otherID, ToUserId = id, CreatedAt = now });
		db.Blocks.Add(new UserBlock { UserId = otherID, BlockedUserId = id, CreatedAt = now });
		db.PlayerPreferences.Add(new PlayerPreference { UserID = id, Color = 3 });
		db.UserRoles.Add(new UserRole { UserID = id, Role = "moderator", Source = AuthoritySources.Local, GrantedAt = now });
		db.SessionEvents.Add(new SessionEvent { UserID = id, Kind = "start", Result = SessionEventResults.Ok, Ip = "192.0.2.7", CreatedAt = now });
		db.Devices.Add(new Device { UserID = id, Kind = "mac", ValueHmac = Enumerable.Repeat((byte)9, Device.ValueHmacLength).ToArray(), ValueRaw = "AA-BB", FirstSeenAt = now, LastSeenAt = now });
		db.ChatMessages.Add(new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = id, Type = ChatMessageTypes.Chat, Content = "hello", CreatedAt = now });
		db.ChatMessages.Add(new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = otherID, Type = ChatMessageTypes.Chat, Content = "hi", CreatedAt = now });
		db.PlayerRatings.Add(new PlayerRating { UserID = id, Rating = 1600, MatchesPlayed = 10, UpdatedAt = now });
		db.Matches.Add(new Match { Id = MatchID, Name = "lobby", MapName = "Tournament Desert", RosterType = "1v1", StartedAt = now });
		db.MatchPlayers.AddRange(
			new MatchPlayer { MatchId = MatchID, Slot = 0, UserId = id, Details = "{\"display_name\":\"Hunter\",\"units_built\":12,\"metadata\":[{\"file_name\":\"a.jpg\"}]}" },
			new MatchPlayer { MatchId = MatchID, Slot = 1, UserId = otherID, Details = "{\"display_name\":\"Friend\",\"units_built\":3}" });
		if (banned)
		{
			db.Sanctions.Add(new Sanction { UserID = id, Type = SanctionTypes.Ban, Reason = "cheating", CreatedAt = now });
		}
		await db.SaveChangesAsync();
		return new Seeded(id, otherID);
	}

	public static TheoryData<string, bool> Writers()
	{
		var data = new TheoryData<string, bool>();
		foreach (string writer in new[] { "outcome", "attach", "file" })
		{
			data.Add(writer, true);
			data.Add(writer, false);
		}
		return data;
	}

	// Another connection holds the match row until both writers wait for it in the wanted order, so neither sees what the other
	// saves unless it reads the row under the lock
	[ProbeTheory]
	[MemberData(nameof(Writers))]
	public async Task AnErasureAndAMatchWriterKeepEachOthersChange(string writer, bool erasureFirst)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create("postgres");
		if (probe == null) return;
		long erased = (await Seed(probe, banned: false)).Erased;

		async Task EraseIt()
		{
			await using AppDbContext db = probe.Open();
			ErasureResult result = await AccountErasure.Erase(db, erased, Operator, null, live: false, caseMediaStore: null);
			Assert.Equal(1, result.MatchesRenamed);
		}
		async Task WriteIt()
		{
			await using AppDbContext db = probe.Open();
			await (writer switch
			{
				"outcome" => Database.MatchHistory.CommitPlayerOutcome(db, 0, (ulong)MatchID, 2, 0, 0, 0, 99, 0, 0, 0, true, false, 600),
				"attach" => Database.MatchHistory.AttachMatchHistoryMetadata(db, (ulong)MatchID, 0, "new.rep", "replays/new.rep", EMetadataFileType.FILE_TYPE_REPLAY, DateTime.UtcNow),
				_ => Database.MatchHistory.SetFile(db, MatchID, 0, new MemberMetadataModel { file_name = "new.rep" })
			});
		}

		await using AppDbContext holder = probe.Open();
		await using var held = await holder.Database.BeginTransactionAsync();
		await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM match_players WHERE match_id = {MatchID} FOR UPDATE");

		Task first = erasureFirst ? EraseIt() : WriteIt();
		await UntilWaiting(probe, 1, first);
		Task second = erasureFirst ? WriteIt() : EraseIt();
		await UntilWaiting(probe, 2, first, second);
		await held.RollbackAsync();
		await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

		await using AppDbContext read = probe.Open();
		List<MatchPlayer> players = await read.MatchPlayers.Where(p => p.MatchId == MatchID).OrderBy(p => p.Slot).ToListAsync();
		MatchPlayerDetails details = Database.MatchHistory.ReadDetails(players[0].Details);
		Assert.Equal("", details.display_name);
		Assert.Equal(writer == "outcome" ? 99 : 12, details.units_built);
		Assert.Equal(writer switch { "outcome" => ["a.jpg"], "attach" => ["a.jpg", "new.rep"], _ => new[] { "new.rep" } }, details.metadata.Select(f => f.file_name));
		Assert.Equal("Friend", Database.MatchHistory.ReadDetails(players[1].Details).display_name);
	}

	private static async Task UntilWaiting(ProbeDatabase probe, int count, params Task[] writers)
	{
		await using AppDbContext db = probe.Open();
		for (DateTime end = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < end; await Task.Delay(20))
		{
			int waiting = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync();
			if (waiting == count) return;
			foreach (Task done in writers.Where(w => w.IsCompleted))
			{
				await done;
				Assert.Fail("a writer did not wait for the match row");
			}
		}
		Assert.Fail($"{count} writers never waited for the match row");
	}

	// two erasures of one account at the same time: one erases and audits, the other finds it already erased
	// a live player cannot take a name that reads as an erased account's, look-alikes included
	[Fact]
	public void ATombstoneShapedNameIsReserved()
	{
		Assert.Equal(GenOnlineService.ErrorCodes.NameReserved, GenOnlineService.Realtime.ProfileActions.ReservedNameRefusal(AccountErasure.TombstoneName())!.Value.Code);
	}
}
