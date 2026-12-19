using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

public class GroupRulesTests
{
	private static IReadOnlySet<string> Reserved() => GroupRules.ReservedTagKeys(RoleCatalog.Defaults.Roles.Values.Select(r => (r.Name, r.Tag)));

	private static string? TagCode(string? tag, bool unrestricted = false) => GroupRules.CheckTag(tag, Reserved(), unrestricted, _ => null)?.Code;

	[Theory]
	[InlineData("AB")]
	[InlineData("abcde")]
	[InlineData("Ab3dE")]
	[InlineData("\u00C4BC")]
	[InlineData("AB-C")]
	[InlineData("AB@C")]
	public void ATagOfTwoToFiveCharactersWithAlphanumericEdgesPasses(string tag) => Assert.Null(TagCode(tag));

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("A")]
	[InlineData("ABCDEF")]
	[InlineData("AB CD")]
	[InlineData("@ABC")]
	[InlineData("ABC@")]
	[InlineData("AB\u200B")]
	[InlineData("[GM]")]
	[InlineData("A]B")]
	public void AnyOtherShapeIsInvalid(string? tag) => Assert.Equal("clan.tag_invalid", TagCode(tag));

	[Theory]
	[InlineData("(MOD)")]
	[InlineData("MOD.")]
	[InlineData("{GM}")]
	[InlineData("G.M")]
	public void PunctuationAroundAReservedWordIsStillReserved(string tag) => Assert.Equal("clan.tag_reserved", TagCode(tag));

	[Theory]
	[InlineData("STAFF")]
	[InlineData("staff")]
	[InlineData("G0")]
	[InlineData("M0D")]
	[InlineData("MOD")]
	[InlineData("Mods")]
	[InlineData("ADMIN")]
	[InlineData("GM")]
	[InlineData("DEV")]
	[InlineData("DEVS")]
	[InlineData("GO")]
	[InlineData("OWNER")]
	public void ReservedWordsAndRoleNamesAreRefused(string tag) => Assert.Equal("clan.tag_reserved", TagCode(tag));

	[Fact]
	public void ARoleTagIsReservedWhenItIsAValidTag()
	{
		IReadOnlySet<string> reserved = GroupRules.ReservedTagKeys([("helper", "HLPR")]);
		Assert.Equal("clan.tag_reserved", GroupRules.CheckTag("hlpr", reserved, false, _ => null)?.Code);
		Assert.Null(GroupRules.CheckTag("NOPE", reserved, false, _ => null));
	}

	[Fact]
	public void TheTextRulesRefuseATagAsTheyRefuseAName()
	{
		Assert.Equal("clan.tag_reserved", GroupRules.CheckTag("BAD", Reserved(), false, tag => tag == "BAD" ? Result.Fail(ErrorCodes.NameReserved) : null)?.Code);
	}

	[Fact]
	public void TheUnrestrictedPermissionLiftsTheReservedListButNotTheShape()
	{
		Assert.Null(TagCode("STAFF", unrestricted: true));
		Assert.Null(GroupRules.CheckTag("BAD", Reserved(), true, _ => Result.Fail(ErrorCodes.NameReserved)));
		Assert.Equal("clan.tag_invalid", TagCode("A", unrestricted: true));
	}

	[Fact]
	public void LookAlikeTagsShareAKey()
	{
		Assert.Equal(GroupRules.TagKeyOf("B0B"), GroupRules.TagKeyOf("bob"));
		Assert.NotEqual(GroupRules.TagKeyOf("ABC"), GroupRules.TagKeyOf("ABD"));
		Assert.True(GroupRules.TagKeyOf("WWWWW").Length <= Database.GroupStore.TagKeyMaxLength);
	}

	[Fact]
	public void AnAccountMustBeOldEnoughAndAnEpochDateCountsAsOld()
	{
		DateTime now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
		Assert.Null(GroupRules.CheckAccountAge(now.AddDays(-7), now, 7));
		Failure? tooNew = GroupRules.CheckAccountAge(now.AddDays(-7).AddSeconds(1), now, 7);
		Assert.Equal("clan.account_too_new", tooNew?.Code);
		Assert.Equal(7, ((dynamic)tooNew!.Value.Params).Days);
		Assert.Null(GroupRules.CheckAccountAge(DateTime.UnixEpoch, now, 7));
	}

	[Fact]
	public void OfficersInviteAndMembersDoNot()
	{
		Assert.False(GroupRules.CanInvite(GroupRank.Member));
		Assert.True(GroupRules.CanInvite(GroupRank.Officer));
		Assert.True(GroupRules.CanInvite(GroupRank.Owner));
	}

	[Fact]
	public void KickRulesFollowTheRanks()
	{
		Assert.True(GroupRules.CanKick(GroupRank.Owner, GroupRank.Officer));
		Assert.True(GroupRules.CanKick(GroupRank.Owner, GroupRank.Member));
		Assert.False(GroupRules.CanKick(GroupRank.Owner, GroupRank.Owner));
		Assert.True(GroupRules.CanKick(GroupRank.Officer, GroupRank.Member));
		Assert.False(GroupRules.CanKick(GroupRank.Officer, GroupRank.Officer));
		Assert.False(GroupRules.CanKick(GroupRank.Officer, GroupRank.Owner));
		Assert.False(GroupRules.CanKick(GroupRank.Member, GroupRank.Member));
		Assert.Equal("group.not_officer", GroupRules.KickRefusal(GroupRank.Member).Code);
		Assert.Equal("group.not_owner", GroupRules.KickRefusal(GroupRank.Officer).Code);
	}

	[Fact]
	public void OnlyTheOwnerChangesRanksAndNeverTheOwnersOwn()
	{
		Assert.True(GroupRules.CanSetRank(GroupRank.Owner, GroupRank.Member));
		Assert.True(GroupRules.CanSetRank(GroupRank.Owner, GroupRank.Officer));
		Assert.False(GroupRules.CanSetRank(GroupRank.Owner, GroupRank.Owner));
		Assert.False(GroupRules.CanSetRank(GroupRank.Officer, GroupRank.Member));
	}

	[Fact]
	public void TheOldestOfficerInheritsBeforeTheOldestMember()
	{
		Assert.Equal(30, GroupRules.NextOwner([(10, GroupRank.Member, 1), (20, GroupRank.Officer, 3), (30, GroupRank.Officer, 2), (40, GroupRank.Member, 4)]));
		Assert.Equal(10, GroupRules.NextOwner([(40, GroupRank.Member, 4), (10, GroupRank.Member, 1)]));
		Assert.Null(GroupRules.NextOwner([]));
	}

	[Fact]
	public void InviteChecksReportABlockBeforeAClanAndTheLimitLast()
	{
		HashSet<long> none = [];
		HashSet<long> friends = [1, 2];
		Assert.Null(GroupRules.CheckInvites(none, friends, none, none, 0, 25, [1, 2]));
		Assert.Equal("social.blocked", GroupRules.CheckInvites(new HashSet<long> { 1 }, friends, new HashSet<long> { 1 }, none, 0, 25, [1])?.Code);
		Assert.Equal("clan.already_member", GroupRules.CheckInvites(none, friends, new HashSet<long> { 2 }, none, 0, 25, [1, 2])?.Code);
		Assert.Equal("group.invite_limit", GroupRules.CheckInvites(none, friends, none, none, 24, 25, [1, 2])?.Code);
		Assert.Null(GroupRules.CheckInvites(none, friends, none, new HashSet<long> { 1 }, 24, 25, [1, 2]));
	}

	[Fact]
	public void AClanInviteGoesToFriendsOnly()
	{
		HashSet<long> none = [];
		Assert.Equal("clan.invite_not_friends", GroupRules.CheckInvites(none, new HashSet<long> { 1 }, none, none, 0, 25, [1, 2])?.Code);
		Assert.Equal("clan.invite_not_friends", GroupRules.CheckInvites(none, none, none, none, 0, 25, [3])?.Code);
		Assert.Equal("social.blocked", GroupRules.CheckInvites(new HashSet<long> { 3 }, none, none, none, 0, 25, [3])?.Code);
	}

	[Fact]
	public void TheMemberLimitDefaultsByKindAndAStoredLimitWins()
	{
		Assert.Equal(GroupRules.DefaultClanMaxMembers, GroupRules.DefaultMemberLimit(GroupKind.Clan));
		Assert.Equal(40, GroupRules.MemberLimitOf(new ChatGroup { Kind = GroupKind.Clan, MemberLimit = 40 }));
		Assert.Equal(RealtimeHub.DefaultGroupMaxMembers, GroupRules.MemberLimitOf(new ChatGroup { Kind = GroupKind.Chat }));
		Assert.True(GroupRules.IsValidMemberLimit(25));
		Assert.False(GroupRules.IsValidMemberLimit(1));
	}

	[Fact]
	public void ADescriptionHasALimitAndNoControlCharacters()
	{
		Assert.True(GroupRules.IsValidDescription(null));
		Assert.True(GroupRules.IsValidDescription("We play 2v2 on weekends"));
		Assert.False(GroupRules.IsValidDescription(""));
		Assert.False(GroupRules.IsValidDescription(new string('a', 141)));
		Assert.False(GroupRules.IsValidDescription("two\nlines"));
	}
}
