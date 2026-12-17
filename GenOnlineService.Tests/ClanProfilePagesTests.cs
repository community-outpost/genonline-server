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

using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Xunit;

namespace GenOnlineService.Tests;

// The clan page of /profile without a database: what a refusal reads as and the words in every language
public class ClanProfilePagesTests
{
	[Theory]
	[InlineData(ErrorCodes.ClanTagInvalid, null, "tag_invalid")]
	[InlineData(ErrorCodes.ClanTagTaken, null, "tag_taken")]
	[InlineData(ErrorCodes.ClanTagReserved, null, "tag_reserved")]
	[InlineData(ErrorCodes.ClanAccountTooNew, null, "too_new")]
	[InlineData(ErrorCodes.ClanAlreadyMember, null, "already")]
	[InlineData(ErrorCodes.ClanInviteNotFriends, null, "not_friends")]
	[InlineData(ErrorCodes.SocialBlocked, null, "blocked")]
	[InlineData(ErrorCodes.GroupFull, null, "full")]
	[InlineData(ErrorCodes.GroupInviteLimit, null, "invite_limit")]
	[InlineData(ErrorCodes.GroupInviteMissing, null, "invite_gone")]
	[InlineData(ErrorCodes.NameReserved, null, "name_reserved")]
	[InlineData(ErrorCodes.Forbidden, null, "not_allowed")]
	[InlineData(ErrorCodes.ChatMuted, null, "restricted")]
	[InlineData(ErrorCodes.ModerationBanned, null, "restricted")]
	[InlineData(ErrorCodes.InvalidArgument, "name", "name_invalid")]
	[InlineData(ErrorCodes.InvalidArgument, "description", "description_invalid")]
	[InlineData(ErrorCodes.InvalidArgument, "rank", "gone")]
	[InlineData(ErrorCodes.GroupNotOwner, null, "gone")]
	[InlineData(ErrorCodes.GroupNotOfficer, null, "gone")]
	[InlineData(ErrorCodes.GroupNotMember, null, "gone")]
	[InlineData(ErrorCodes.NotFound, null, "gone")]
	[InlineData("something.new", null, "failed")]
	public void EveryRefusalOfTheClanRulesHasItsOwnAnswer(string code, string? field, string answer)
	{
		Assert.Equal(answer, AccountsController.ClanAnswerOf(code, field));
	}

	private static readonly ResourceManager s_text = AccountsText.Resources;

	private static Dictionary<string, string> Texts(CultureInfo culture)
	{
		ResourceSet set = s_text.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!;
		return set.Cast<System.Collections.DictionaryEntry>().Where(e => ((string)e.Key).StartsWith("Clan.", StringComparison.Ordinal)).ToDictionary(e => (string)e.Key, e => (string)e.Value!);
	}

	[Fact]
	public void EveryClanTextIsInGermanRussianAndArabicWithTheSamePlaceholders()
	{
		Dictionary<string, string> english = Texts(CultureInfo.InvariantCulture);
		Assert.NotEmpty(english);
		foreach (string language in new[] { "de", "ru", "ar" })
		{
			Dictionary<string, string> translated = Texts(CultureInfo.GetCultureInfo(language));
			Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translated.Keys.Order(StringComparer.Ordinal));
			foreach ((string key, string text) in english)
			{
				string[] wanted = Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
				string[] found = Regex.Matches(translated[key], @"\{\d\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();
				Assert.True(wanted.SequenceEqual(found), $"{language} {key} has {String.Join(",", found)} for {String.Join(",", wanted)}");
				Assert.NotEqual(String.Empty, translated[key].Trim());
			}
		}
	}

	[Fact]
	public void TheClanTextsThePageUsesAllExist()
	{
		Dictionary<string, string> english = Texts(CultureInfo.InvariantCulture);
		string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "GenOnlineService", "Identity", "AccountsController.Clan.cs"))
			+ File.ReadAllText(Path.Combine(RepositoryRoot(), "GenOnlineService", "Identity", "AccountsController.Account.cs"));
		foreach (string key in Regex.Matches(source, "\"(Clan\\.[A-Za-z.]+)\"").Select(m => m.Groups[1].Value).Distinct())
		{
			Assert.True(english.ContainsKey(key), "no text for " + key);
		}
	}

	private static string RepositoryRoot()
	{
		DirectoryInfo? directory = new(AppContext.BaseDirectory);
		while (directory != null && !File.Exists(Path.Combine(directory.FullName, "GenServices.sln")))
		{
			directory = directory.Parent;
		}
		Assert.NotNull(directory);
		return directory!.FullName;
	}
}

// Runs alone with the admin area tests because it reloads the process-wide role cache that decides who may create a clan
[Collection(AdminAreaCollection.Name)]
public class ClanProfilePagesProbeTests
{
	private static Task<PageResponse> PostToken(AccountsBrowser browser, string path, PageResponse page, params (string Key, string Value)[] extra)
	{
		Dictionary<string, string> form = new() { ["__go_consent_token"] = AccountsBrowser.Token(page) };
		foreach ((string key, string value) in extra)
		{
			form[key] = value;
		}
		return browser.Post(path, form);
	}

	private static async Task<(AccountsBrowser Browser, long UserID)> SignUp(ProbeDatabase probe, string name)
	{
		var browser = new AccountsBrowser(probe, new(), services => services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()));
		PageResponse page = await browser.Get("/users/sign_up?ReturnUrl=%2Fprofile");
		PageResponse created = await PostToken(browser, "/users/sign_up", page, ("display_name", name), ("method", "passkey"), ("ReturnUrl", "/profile"),
			("agree_terms", page.Body.Contains("name=\"agree_terms\"", StringComparison.Ordinal) ? "1" : ""));
		Assert.Equal(302, created.Status);
		Assert.True(browser.SignedIn);

		await using AppDbContext db = probe.Open();
		return (browser, (await db.Users.AsNoTracking().SingleAsync(u => u.Username == name)).ID);
	}

	private static async Task<PageResponse> Act(AccountsBrowser browser, string action, params (string Key, string Value)[] form)
	{
		PageResponse page = await browser.Get(AccountsController.ClanPath);
		Assert.Equal(200, page.Status);
		return await PostToken(browser, AccountsController.ClanPath + "/" + action, page, form);
	}

	private static void AnsweredWith(PageResponse response, string answer)
	{
		Assert.True(response.Status == 302, $"answered {response.Status}: {response.Body}");
		Assert.Equal($"{AccountsController.ClanPath}?r={answer}", response.Location);
	}

	private static async Task<Database.GroupInfo?> ClanOf(ProbeDatabase probe, long userID)
	{
		await using AppDbContext db = probe.Open();
		long? id = await db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userID && m.ClanSlot == true).Select(m => (long?)m.GroupID).FirstOrDefaultAsync();
		return id == null ? null : await Database.Chat.GetGroup(db, id.Value);
	}

	private static async Task<List<string>> AuditActions(ProbeDatabase probe, long clanID)
	{
		await using AppDbContext db = probe.Open();
		return await db.AuditLog.AsNoTracking().Where(a => a.TargetKind == AuditTargetKinds.Group && a.TargetID == clanID).OrderBy(a => a.ID).Select(a => a.Action).ToListAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APlayerRunsTheirClanFromTheProfileWithinTheClanRules(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser founder, long founderID) = await SignUp(probe, "Founder");
		(AccountsBrowser friend, long friendID) = await SignUp(probe, "Recruit");
		// the role cache may hold the roles of another probe database, where these low user ids are staff
		await using (AppDbContext db = probe.Open())
		{
			await StaffRoles.Reload(db);
		}

		PageResponse closed = await founder.Get(AccountsController.ClanPath);
		Assert.Equal(200, closed.Status);
		Assert.Contains($"href=\"{AccountsController.ClanPath}\"", (await founder.Get("/profile")).Body);
		Assert.DoesNotContain($"action=\"{AccountsController.ClanPath}/create\"", closed.Body);
		Assert.Contains(AccountsText.Get("Clan.Create.ClosedTitle"), closed.Body);

		// moderators hold clans.create, so the account age is what refuses
		await using (AppDbContext db = probe.Open())
		{
			db.UserRoles.Add(new UserRole { UserID = founderID, Role = StaffRoles.Moderator, Source = AuthoritySources.Local, GrantedAt = DateTime.UtcNow, GrantedBy = "test" });
			await db.SaveChangesAsync();
			await StaffRoles.Reload(db);
		}
		PageResponse tooNew = await Act(founder, "create", ("name", "Night Raiders"), ("tag", "NR"), ("description", "We raid at night"));
		Assert.Equal(422, tooNew.Status);
		Assert.Contains(System.Net.WebUtility.HtmlEncode(AccountsText.Format("Clan.Error.TooNew", null, GroupRules.ClanMinAccountAgeDays)), tooNew.Body);
		// the form keeps what was typed
		Assert.Contains("value=\"Night Raiders\"", tooNew.Body);
		Assert.Null(await ClanOf(probe, founderID));

		await using (AppDbContext db = probe.Open())
		{
			await db.Users.Where(u => u.ID == founderID || u.ID == friendID).ExecuteUpdateAsync(set => set.SetProperty(u => u.CreatedAt, DateTime.UtcNow.AddDays(-30)));
		}

		// a moderator has no unrestricted tags, so a staff word is refused
		PageResponse reserved = await Act(founder, "create", ("name", "Night Raiders"), ("tag", "ADMIN"), ("description", ""));
		Assert.Equal(422, reserved.Status);
		Assert.Contains(System.Net.WebUtility.HtmlEncode(AccountsText.Get("Clan.Error.TagReserved")), reserved.Body);

		// a form without the antiforgery token changes nothing
		Assert.Equal(400, (await founder.Post(AccountsController.ClanPath + "/create", new() { ["name"] = "Night Raiders", ["tag"] = "NR" })).Status);

		AnsweredWith(await Act(founder, "create", ("name", "Night Raiders"), ("tag", "NR"), ("description", "We raid at night")), "created");
		Database.GroupInfo clan = (await ClanOf(probe, founderID))!;
		Assert.Equal(("Night Raiders", "NR", "We raid at night"), (clan.Group.Name, clan.Group.Tag, clan.Group.Description));
		Assert.Equal(GroupRank.Owner, clan.RankOf(founderID));
		PageResponse mine = await founder.Get(AccountsController.ClanPath + "?r=created");
		Assert.Contains("Night Raiders", mine.Body);
		Assert.Contains("[NR]", mine.Body);
		Assert.Contains(AccountsText.Get("Clan.Done.Created"), mine.Body);
		// the only friend list is empty, so there is nobody to invite yet
		Assert.Contains(AccountsText.Get("Clan.Invite.NoFriendsTitle"), mine.Body);

		// invites go to friends only, and the form lists them
		var dbFactory = new ProbeFactory(probe);
		Assert.True((await SocialActions.SendFriendRequestAsync(dbFactory, founderID, friendID)).Ok);
		Assert.True((await SocialActions.AcceptFriendRequestAsync(dbFactory, friendID, founderID)).Ok);
		Assert.Contains($"<option value=\"{friendID}\">", (await founder.Get(AccountsController.ClanPath)).Body);
		AnsweredWith(await Act(founder, "invite", ("user_id", friendID.ToString(CultureInfo.InvariantCulture))), "invited");

		// the invitee sees it, counted in the menu, and joins
		PageResponse invited = await friend.Get(AccountsController.ClanPath);
		Assert.Contains("Night Raiders", invited.Body);
		Assert.Contains(AccountsText.Format("Clan.Invites.Count", null, 1), invited.Body);
		Assert.Contains($"name=\"group_id\" value=\"{clan.Group.ID}\"", invited.Body);
		AnsweredWith(await Act(friend, "accept", ("group_id", clan.Group.ID.ToString(CultureInfo.InvariantCulture))), "joined");
		Assert.Equal(GroupRank.Member, (await ClanOf(probe, friendID))!.RankOf(friendID));

		// a member removes nobody: the owner stays and the page says it changed
		AnsweredWith(await Act(friend, "remove", ("user_id", founderID.ToString(CultureInfo.InvariantCulture))), "gone");
		Assert.Equal([founderID, friendID], (await ClanOf(probe, founderID))!.MemberIDs.Order().ToArray());
		Assert.DoesNotContain($"action=\"{AccountsController.ClanPath}/edit\"", (await friend.Get(AccountsController.ClanPath)).Body);

		// the owner promotes, edits and hands the clan over
		AnsweredWith(await Act(founder, "rank", ("user_id", friendID.ToString(CultureInfo.InvariantCulture)), ("rank", "officer")), "promoted");
		Assert.Equal(GroupRank.Officer, (await ClanOf(probe, founderID))!.RankOf(friendID));
		AnsweredWith(await Act(founder, "edit", ("name", "Day Raiders"), ("tag", "DR"), ("description", "")), "saved");
		ChatGroup edited = (await ClanOf(probe, founderID))!.Group;
		Assert.Equal(("Day Raiders", "DR", (string?)null), (edited.Name, edited.Tag, edited.Description));
		AnsweredWith(await Act(founder, "owner", ("user_id", friendID.ToString(CultureInfo.InvariantCulture))), "transferred");
		Database.GroupInfo handed = (await ClanOf(probe, founderID))!;
		Assert.Equal((GroupRank.Officer, GroupRank.Owner), (handed.RankOf(founderID), handed.RankOf(friendID)));

		// an officer cannot disband, the new owner can, once confirmed
		AnsweredWith(await Act(founder, "disband", ("confirm", "1")), "gone");
		AnsweredWith(await Act(founder, "leave"), "left");
		Assert.Null(await ClanOf(probe, founderID));
		AnsweredWith(await Act(friend, "disband"), "confirm");
		AnsweredWith(await Act(friend, "disband", ("confirm", "1")), "disbanded");
		Assert.Null(await ClanOf(probe, friendID));

		List<string> audit = await AuditActions(probe, clan.Group.ID);
		Assert.Equal([ModerationActions.GroupCreate, ModerationActions.GroupInvite, ModerationActions.GroupMemberAdd, ModerationActions.GroupRank, ModerationActions.GroupUpdate,
			ModerationActions.GroupTransfer, ModerationActions.GroupMemberRemove, ModerationActions.GroupDisband], audit);
		await using (AppDbContext db = probe.Open())
		{
			AuditLogEntry created = await db.AuditLog.AsNoTracking().FirstAsync(a => a.Action == ModerationActions.GroupCreate);
			Assert.Equal(founderID, created.ActorID);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnInviteIsDeclinedAndAnOfficerWithdrawsTheirOwn(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AccountsBrowser owner, long ownerID) = await SignUp(probe, "Leader");
		(AccountsBrowser first, long firstID) = await SignUp(probe, "First");
		(_, long secondID) = await SignUp(probe, "Second");

		long clanID;
		await using (AppDbContext db = probe.Open())
		{
			Database.GroupStore.ClanResult created = await Database.GroupStore.CreateClan(db, ownerID, "Sentinels", "SEN", "", 25);
			clanID = created.Group!.Group.ID;
		}
		var dbFactory = new ProbeFactory(probe);
		foreach (long friendID in new[] { firstID, secondID })
		{
			Assert.True((await SocialActions.SendFriendRequestAsync(dbFactory, ownerID, friendID)).Ok);
			Assert.True((await SocialActions.AcceptFriendRequestAsync(dbFactory, friendID, ownerID)).Ok);
			AnsweredWith(await Act(owner, "invite", ("user_id", friendID.ToString(CultureInfo.InvariantCulture))), "invited");
		}

		// an invited friend is not offered again, and the sent invites are listed with a withdraw button
		PageResponse sent = await owner.Get(AccountsController.ClanPath);
		Assert.DoesNotContain($"<option value=\"{firstID}\">", sent.Body);
		Assert.Contains($"action=\"{AccountsController.ClanPath}/revoke\"", sent.Body);

		AnsweredWith(await Act(first, "decline", ("group_id", clanID.ToString(CultureInfo.InvariantCulture))), "declined");
		AnsweredWith(await Act(first, "accept", ("group_id", clanID.ToString(CultureInfo.InvariantCulture))), "invite_gone");
		AnsweredWith(await Act(owner, "revoke", ("user_id", secondID.ToString(CultureInfo.InvariantCulture))), "revoked");

		await using (AppDbContext db = probe.Open())
		{
			Assert.Empty(await db.ChatGroupInvites.AsNoTracking().ToListAsync());
		}
		Assert.Equal([ModerationActions.GroupInvite, ModerationActions.GroupInvite, ModerationActions.GroupInviteDecline, ModerationActions.GroupInviteRevoke], await AuditActions(probe, clanID));
	}
}
