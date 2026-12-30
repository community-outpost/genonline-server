using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Names;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;
using static GenOnlineService.Tests.MatchSessionTests;

namespace GenOnlineService.Tests;

// Who hears of a new name, and of a clan tag or a hidden profile another copy changed
[Collection(AdminAreaCollection.Name)]
public class NameNoticeProbeTests
{
	private static readonly Database.ModerationActor s_console = new() { Kind = AuditActorKinds.Cli, Name = "console" };
	private const long Player = 9_710_001;
	private const long Friend = 9_710_002;
	private const long Stranger = 9_710_003;
	private static readonly string s_audience = $"{RealtimeGroups.User(Friend)},{RealtimeGroups.User(Player)}";

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ANewNameReachesThePlayerAndTheirFriendsAndARefusedOneNobody(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			await using AppDbContext db = probe.Open();
			db.Users.AddRange(User(Player, "Oldname"), User(Friend, "Buddy"), User(Stranger, "Stranger"));
			await db.SaveChangesAsync();
			PlayerNames names = Names(probe);

			Assert.False((await names.RenameSelfAsync(Player, "")).Ok);
			Assert.True((await names.RenameSelfAsync(Player, "Oldname")).Ok);
			Assert.Equal(ErrorCodes.NotFound, (await names.RenameByStaffAsync(s_console, 9_710_009, "Someone", null)).Code);
			Assert.Empty(sent);

			// the name in the member and in the session is the new one
			Assert.True((await names.RenameSelfAsync(Player, "Newname")).Ok);
			Assert.Equal([(s_audience, "MemberUpdate"), (s_audience, "Notice")], sent.Select(s => (s.Group, s.Method)));
			Assert.Equal((Player, "Newname"), (((MemberUpdateEvent)sent[0].Event!).Member.Id, ((MemberUpdateEvent)sent[0].Event!).Member.Name));
			Assert.Equal($"{{\"user_id\":{Player},\"old_name\":\"Oldname\",\"new_name\":\"Newname\"}}", JsonSerializer.Serialize(((NoticeEvent)sent[1].Event!).Params, RealtimeJson.Create()));
			Assert.Equal("Newname", ProbeServices.Sessions.GetSharedDataForUser(Player)!.m_strDisplayName);

			sent.Clear();
			Assert.True((await names.RenameByStaffAsync(s_console, Player, "Thirdname", null)).Ok);
			Assert.Equal([(s_audience, "MemberUpdate"), (s_audience, "Notice")], sent.Select(s => (s.Group, s.Method)));

			// a player who is not connected only has the stored name changed
			sent.Clear();
			Assert.True((await names.RenameSelfAsync(Stranger, "Passerby")).Ok);
			Assert.DoesNotContain(sent, s => s.Method == "MemberUpdate");

			// outside the running service a reset tells nobody
			sent.Clear();
			Assert.True((await names.ResetNameByStaffAsync(s_console, Player, null, live: false)).Ok);
			Assert.Empty(sent);
			Assert.NotEqual("Thirdname", (await db.Users.AsNoTracking().SingleAsync(u => u.ID == Player)).Username);
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AReloadTellsOfAClanAndAHiddenProfileThatChangedElsewhereOnce(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			await using AppDbContext db = probe.Open();
			await Reload(db);
			sent.Clear();

			// this copy still holds a clan the database no longer has
			ProbeServices.ClanTags.Set(Player, new ClanRef { Id = 7, Tag = "ABC" });
			ProbeServices.ClanTags.Set(Stranger, new ClanRef { Id = 7, Tag = "ABC" });
			await Reload(db);
			await Reload(db);
			(string group, string method, object? told) = Assert.Single(sent);
			Assert.Equal((s_audience, "MemberUpdate"), (group, method));
			Assert.Null(((MemberUpdateEvent)told!).Member.Clan);

			sent.Clear();
			ProbeServices.Undercover.Set(Player, true);
			await Reload(db);
			await Reload(db);
			Assert.Equal((s_audience, "MemberUpdate"), Assert.Single(sent.Select(s => (s.Group, s.Method))));
			Assert.False(ProbeServices.Undercover.Is(Player));
		});
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AnOnlinePlayerIsShownWithTheNameOfTheSessionAndAnyoneElseWithTheStoredOne(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		db.Users.AddRange(User(Player, "Storedname"), User(Stranger, "Stranger"));
		await db.SaveChangesAsync();
		using IDisposable online = AgreementGateTests.Connected(Player, "Livename");

		Dictionary<long, (string Name, int Tag)> names = await ProbeServices.LiveNames.OfAsync(db, [Player, Stranger, Player, 9_710_009]);

		Assert.Equal([(Player, "Livename"), (Stranger, "Stranger")], names.OrderBy(n => n.Key).Select(n => (n.Key, n.Value.Name)));
	}

	// A word staff add counts for the next rename, and the refused name changes and tells nothing
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARenameFollowsTheWordsStaffAdd(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Told(async sent =>
		{
			await using AppDbContext db = probe.Open();
			db.Users.AddRange(User(Player, "Oldname"), User(Friend, "Buddy"));
			await db.SaveChangesAsync();
			GenOnlineService.TextRules.TextRuleService rules = ProbeServices.TextRules(new ProbeFactory(probe));
			await rules.SeedAsync();
			await rules.ReloadAsync();
			PlayerNames names = Names(probe, rules);
			Assert.True((await names.RenameSelfAsync(Player, "Zorblax")).Ok);
			Assert.True((await names.RenameSelfAsync(Player, "Oldname")).Ok);

			Assert.True((await rules.AddTermAsync(s_console, new GenOnlineService.Rest.TextTermRequest { Term = "zorblax", Language = "en", Category = "insult", Severity = "block", Match = "word" })).Ok);
			sent.Clear();
			Assert.Equal(ErrorCodes.NameReserved, (await names.RenameSelfAsync(Player, "Zorblax")).Code);
			Assert.Empty(sent);
			Assert.Equal("Oldname", (await db.Users.AsNoTracking().SingleAsync(u => u.ID == Player)).Username);
		});
	}

	private static User User(long id, string name) => new() { ID = id, Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };

	internal static PlayerNames Names(ProbeDatabase probe, GenOnlineService.TextRules.TextRuleService? rules = null) => new(new ProbeFactory(probe), ProbeServices.StaffRoleMap, ProbeServices.Audit, new DisplayNameRepository(), ProbeServices.UserRows, new SessionRevocation(null, ProbeServices.GameSessions, ProbeServices.Control, ProbeServices.Clients), ProbeServices.Access, ProbeServices.NameNotices, rules ?? ProbeServices.TextRules(new ProbeFactory(probe)));

	private static Task Reload(AppDbContext db) => new MemberDirectories(ProbeServices.ClanTags, ProbeServices.Undercover, new GroupRepository(), ProbeServices.UserRows, ProbeServices.NameNotices).ReloadAsync(db);

	private static async Task Told(Func<List<(string Group, string Method, object? Event)>, Task> test)
	{
		List<(string Group, string Method, object? Event)> sent = new();
		using IDisposable player = AgreementGateTests.Connected(Player, "Oldname");
		ProbeServices.SocialSets.Update(Player, c => c.Friends.Add(Friend));
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			await test(sent);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
			ProbeServices.ClanTags.Set(Player, null);
			ProbeServices.ClanTags.Set(Stranger, null);
			ProbeServices.Undercover.Set(Player, false);
		}
	}
}
