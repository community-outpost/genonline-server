using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

// The rank rules and the wire shape of clans, with the friend group chat rules they sit next to
public class ClanGroupTests
{
	private const long Owner = 1;
	private const long Officer = 2;
	private const long Member = 3;
	private const long Other = 4;
	private const long Stranger = 9;

	private static Database.GroupInfo Group(GroupKind kind, params (long User, GroupRank Rank)[] members) => new(
		new ChatGroup { ID = 7, Kind = kind, OwnerID = members.First(m => m.Rank == GroupRank.Owner).User, Name = "Group", Tag = kind == GroupKind.Clan ? "ABC" : null, CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) },
		members.Select(m => m.User).ToList(),
		members.ToDictionary(m => m.User, m => m.Rank));

	private static Database.GroupInfo Clan() => Group(GroupKind.Clan, (Owner, GroupRank.Owner), (Officer, GroupRank.Officer), (Member, GroupRank.Member), (Other, GroupRank.Member));

	private static GroupCaller Caller(long me, bool manage = false) => new(me, new Database.ModerationActor(), manage);

	[Fact]
	public void TheOwnerOfAClanKicksOfficersAndMembers()
	{
		Assert.Null(GroupService.CheckKick(Clan(), Caller(Owner), Officer));
		Assert.Null(GroupService.CheckKick(Clan(), Caller(Owner), Member));
	}

	[Fact]
	public void AnOfficerKicksMembersOnly()
	{
		Assert.Null(GroupService.CheckKick(Clan(), Caller(Officer), Member));
		Assert.Equal("group.not_owner", GroupService.CheckKick(Clan(), Caller(Officer), Owner)?.Code);
	}

	[Fact]
	public void AMemberKicksNobodyAndAStrangerIsNotInTheClan()
	{
		Assert.Equal("group.not_officer", GroupService.CheckKick(Clan(), Caller(Member), Other)?.Code);
		Assert.Equal("group.not_member", GroupService.CheckKick(Clan(), Caller(Stranger), Member)?.Code);
	}

	[Fact]
	public void ANonMemberTargetIsUnknown()
	{
		Assert.Equal("not_found", GroupService.CheckKick(Clan(), Caller(Owner), Stranger)?.Code);
	}

	[Fact]
	public void GroupsManageKicksAnyClanMemberWithoutBeingOne()
	{
		Assert.Null(GroupService.CheckKick(Clan(), Caller(Stranger, manage: true), Owner));
		Assert.Null(GroupService.CheckKick(Clan(), Caller(Officer, manage: true), Owner));
	}

	[Fact]
	public void FriendGroupChatsStillLetOnlyTheOwnerRemoveAndGroupsManageChangesNothingThere()
	{
		Database.GroupInfo chat = Group(GroupKind.Chat, (Owner, GroupRank.Owner), (Member, GroupRank.Member), (Other, GroupRank.Member));
		Assert.Null(GroupService.CheckKick(chat, Caller(Owner), Member));
		Assert.Equal("group.not_owner", GroupService.CheckKick(chat, Caller(Member), Other)?.Code);
		Assert.Equal("group.not_member", GroupService.CheckKick(chat, Caller(Stranger), Other)?.Code);
		Assert.Equal("group.not_member", GroupService.CheckKick(chat, Caller(Stranger, manage: true), Other)?.Code);
		Assert.Equal("not_found", GroupService.CheckKick(chat, Caller(Owner), Stranger)?.Code);
	}

	[Fact]
	public void FriendGroupChatInviteesStillNeedToBeFriendsWithoutBlocks()
	{
		Assert.Null(GroupService.CheckInvitees([], [Member], [Member]));
		Assert.Equal("chat.not_friends", GroupService.CheckInvitees([], [], [Member])?.Code);
		Assert.Equal("social.blocked", GroupService.CheckInvitees([Member], [Member], [Member])?.Code);
	}

	[Fact]
	public void ClanActionsNeedTheRankAndReportTheMissingOne()
	{
		Assert.Null(ClanService.CheckClan(Clan(), Caller(Officer), GroupRank.Officer, allowManage: false));
		Assert.Equal("group.not_officer", ClanService.CheckClan(Clan(), Caller(Member), GroupRank.Officer, allowManage: false)?.Code);
		Assert.Equal("group.not_owner", ClanService.CheckClan(Clan(), Caller(Officer), GroupRank.Owner, allowManage: false)?.Code);
		Assert.Equal("group.not_member", ClanService.CheckClan(Clan(), Caller(Stranger), GroupRank.Officer, allowManage: false)?.Code);
		Assert.Equal("group.not_member", ClanService.CheckClan(null, Caller(Owner), GroupRank.Owner, allowManage: false)?.Code);
		Assert.Equal("invalid_argument", ClanService.CheckClan(Group(GroupKind.Chat, (Owner, GroupRank.Owner)), Caller(Owner), GroupRank.Owner, allowManage: false)?.Code);
	}

	[Fact]
	public void GroupsManageActsOnAnyClanOnlyWhereTheActionAllowsIt()
	{
		Assert.Null(ClanService.CheckClan(Clan(), Caller(Stranger, manage: true), GroupRank.Owner, allowManage: true));
		Assert.Equal("group.not_member", ClanService.CheckClan(Clan(), Caller(Stranger, manage: true), GroupRank.Officer, allowManage: false)?.Code);
	}

	private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, RealtimeJson.Create());

	[Fact]
	public void AClanOnTheWireHasKindTagLimitAndOfficers()
	{
		Database.GroupInfo clan = Clan();
		clan.Group.Description = "We play 2v2";
		clan.Group.MemberLimit = 40;
		Group wire = RealtimeHub.ToWireGroup(ProbeServices.Cards, clan, new Dictionary<long, (string Name, int Tag)>
		{
			[Owner] = ("Alice", 1), [Officer] = ("Bob", 2), [Member] = ("Cy", 3), [Other] = ("Di", 4)
		});

		JsonElement json = Json(wire);
		Assert.Equal("clan", json.GetProperty("kind").GetString());
		Assert.Equal("ABC", json.GetProperty("tag").GetString());
		Assert.Equal("We play 2v2", json.GetProperty("description").GetString());
		Assert.Equal(40, json.GetProperty("member_limit").GetInt32());
		Assert.Equal(Owner, json.GetProperty("owner_id").GetInt64());
		Assert.Equal([Officer], json.GetProperty("officers").EnumerateArray().Select(e => e.GetInt64()).ToArray());
		Assert.False(json.TryGetProperty("roles", out _));
	}

	[Fact]
	public void AFriendGroupChatOnTheWireKeepsItsOldFieldsAndOmitsTheClanOnes()
	{
		Database.GroupInfo chat = Group(GroupKind.Chat, (Owner, GroupRank.Owner), (Member, GroupRank.Member));
		JsonElement json = Json(RealtimeHub.ToWireGroup(ProbeServices.Cards, chat, new Dictionary<long, (string Name, int Tag)> { [Owner] = ("Alice", 1), [Member] = ("Cy", 3) }));

		Assert.Equal("chat", json.GetProperty("kind").GetString());
		Assert.Equal(GroupRules.DefaultGroupMaxMembers, json.GetProperty("member_limit").GetInt32());
		Assert.Equal(Owner, json.GetProperty("owner_id").GetInt64());
		Assert.Equal(2, json.GetProperty("members").GetArrayLength());
		foreach (string omitted in new[] { "tag", "description", "officers", "roles" })
		{
			Assert.False(json.TryGetProperty(omitted, out _), omitted);
		}
	}

	[Fact]
	public void AMemberCarriesItsClanOnlyWhenItHasOne()
	{
		ProbeServices.ClanTags.Replace([new Database.GroupStore.ClanMembership(101, 7, "ABC")]);
		try
		{
			JsonElement inClan = Json(ProbeServices.Cards.Of(101, new Dictionary<long, (string Name, int Tag)> { [101] = ("Alice", 1) }));
			Assert.Equal(7, inClan.GetProperty("clan").GetProperty("id").GetInt64());
			Assert.Equal("ABC", inClan.GetProperty("clan").GetProperty("tag").GetString());

			JsonElement alone = Json(ProbeServices.Cards.Of(102, new Dictionary<long, (string Name, int Tag)> { [102] = ("Bob", 2) }));
			Assert.False(alone.TryGetProperty("clan", out _));
		}
		finally
		{
			ProbeServices.ClanTags.Replace([]);
		}
	}

	[Fact]
	public void TheDirectoryReplacesItsRowsAndAChangeAppliesAtOnce()
	{
		ProbeServices.ClanTags.Replace([new Database.GroupStore.ClanMembership(201, 1, "AAA"), new Database.GroupStore.ClanMembership(202, 1, "AAA")]);
		try
		{
			Assert.Equal("AAA", ProbeServices.ClanTags.Of(201)?.Tag);
			ProbeServices.ClanTags.Set(201, null);
			Assert.Null(ProbeServices.ClanTags.Of(201));
			ProbeServices.ClanTags.Replace([new Database.GroupStore.ClanMembership(203, 2, "BBB")]);
			Assert.Null(ProbeServices.ClanTags.Of(202));
			Assert.Equal([203L], ProbeServices.ClanTags.MembersOf(2));
		}
		finally
		{
			ProbeServices.ClanTags.Replace([]);
		}
	}

	[Fact]
	public void ConversationsCarryInvitesAndTheInviteEventsHaveTheContractShape()
	{
		DateTime expires = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
		ChatGroupInvite invite = new() { GroupID = 7, UserID = 5, InvitedBy = Officer, CreatedAt = expires.AddDays(-7), ExpiresAt = expires };
		GroupInvite wire = RealtimeHub.ToWireInvite(ProbeServices.Cards, invite, Clan().Group, new Dictionary<long, (string Name, int Tag)> { [Officer] = ("Bob", 2) });

		JsonElement json = Json(new GroupInviteCreateEvent { Invite = wire });
		JsonElement inner = json.GetProperty("invite");
		Assert.Equal(7, inner.GetProperty("group_id").GetInt64());
		Assert.Equal("Group", inner.GetProperty("name").GetString());
		Assert.Equal("ABC", inner.GetProperty("tag").GetString());
		Assert.Equal("Bob", inner.GetProperty("invited_by").GetProperty("name").GetString());
		Assert.Equal("2026-12-08T00:00:00Z", inner.GetProperty("expires_at").GetString());

		JsonElement removed = Json(new GroupInviteRemoveEvent { GroupId = 7, Reason = GroupInviteRemovedReason.Expired });
		Assert.Equal(7, removed.GetProperty("group_id").GetInt64());
		Assert.Equal("expired", removed.GetProperty("reason").GetString());
		foreach (GroupInviteRemovedReason reason in Enum.GetValues<GroupInviteRemovedReason>())
		{
			Assert.Contains(Json(new GroupInviteRemoveEvent { Reason = reason }).GetProperty("reason").GetString(), new[] { "accepted", "declined", "revoked", "expired" });
		}

		JsonElement conversations = Json(new ConversationsEvent { Invites = [wire] });
		Assert.Equal(1, conversations.GetProperty("invites").GetArrayLength());
		Assert.Equal(0, Json(new ConversationsEvent()).GetProperty("invites").GetArrayLength());
	}

	[Fact]
	public void TheRequestsReadTheContractBodies()
	{
		JsonSerializerOptions options = RealtimeJson.Create();
		CreateGroupRequest clan = JsonSerializer.Deserialize<CreateGroupRequest>("""{"kind":"clan","name":"Clan","tag":"ABC","description":"hi"}""", options)!;
		Assert.Equal(GroupKind.Clan, clan.Kind);
		Assert.Equal("ABC", clan.Tag);
		Assert.Null(JsonSerializer.Deserialize<CreateGroupRequest>("""{"user_ids":[1,2],"name":"Chat"}""", options)!.Kind);
		Assert.Equal(["admin"], JsonSerializer.Deserialize<CreateGroupRequest>("""{"kind":"staff","name":"Staff","roles":["admin"],"user_ids":[3]}""", options)!.Roles);

		Assert.Equal(GroupRank.Officer, JsonSerializer.Deserialize<SetRankRequest>("""{"rank":"officer"}""", options)!.Rank);
		Assert.Equal(12, JsonSerializer.Deserialize<TransferOwnerRequest>("""{"user_id":12}""", options)!.UserId);
		Assert.Equal(30, JsonSerializer.Deserialize<MemberLimitRequest>("""{"member_limit":30}""", options)!.MemberLimit);
		UpdateClanRequest patch = JsonSerializer.Deserialize<UpdateClanRequest>("""{"tag":"XYZ","description":null}""", options)!;
		Assert.Equal("XYZ", patch.Tag);
		Assert.True(patch.Description.HasValue);
		Assert.Null(patch.Description.Value);
		Assert.False(JsonSerializer.Deserialize<UpdateClanRequest>("""{"name":"N"}""", options)!.Description.HasValue);
	}
}
