using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using GenOnlineService.Playlists;
using Xunit;

namespace GenOnlineService.Tests;

public class BotOpponentTests
{
	private static UserSession Session(long id) => new(id, EUserSessionType.GameClient, "genonline_zerohour", "", "", 0, 0);

	private static PlaylistDraft Bot(int min = 2, int desired = 2, int teamSize = -1) =>
		new(7, "Bot", true, min, desired, 1, false, teamSize, false, 0, [new MapDraft("Arena (2)", "Arena", true, 2)], BotOpponent: true);

	[Theory]
	[InlineData(false, true, false, true, false)]
	[InlineData(true, false, true, false, false)]
	[InlineData(true, false, false, true, true)]
	[InlineData(false, true, true, false, true)]
	public void ABotMatchPairsOneHumanWithOneBot(bool leftBot, bool leftHuman, bool rightBot, bool rightHuman, bool pairs)
	{
		Assert.Equal(pairs, MatchmakingManager.MatchmakingBucket.BotKindsPair(leftBot, leftHuman, rightBot, rightHuman));
	}

	[Fact]
	public void TheHumanComesFirstAndHostsTheLobby()
	{
		UserSession bot = Session(1);
		UserSession human = Session(2);

		UserSession[]? pair = MatchmakingManager.MatchmakingBucket.OrderBotPair([bot, human], s => s == bot);

		Assert.Equal([human, bot], pair);
	}

	[Fact]
	public void TwoHumansOrTwoBotsNeverForm()
	{
		UserSession a = Session(1);
		UserSession b = Session(2);

		Assert.Null(MatchmakingManager.MatchmakingBucket.OrderBotPair([a, b], _ => false));
		Assert.Null(MatchmakingManager.MatchmakingBucket.OrderBotPair([a, b], _ => true));
	}

	[Theory]
	[InlineData(true, true, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	[InlineData(false, false, false)]
	public void OnlyABotRunnerOnABotPlaylistSkipsTheAnticheatCheck(bool botPlaylist, bool holdsBotsRun, bool exempt)
	{
		Assert.Equal(exempt, LobbyAnticheat.ExemptsBot(botPlaylist, holdsBotsRun));
	}

	[Theory]
	[InlineData(EKnownAnticheatID.GO_INTEGRATED_AC, false, false, false, null)]
	[InlineData(EKnownAnticheatID.EASY_ANTICHEAT, true, false, false, null)]
	[InlineData(EKnownAnticheatID.GO_INTEGRATED_AC, true, false, false, ErrorCodes.LobbyEasyAnticheatUnavailable)]
	[InlineData(EKnownAnticheatID.NONE, false, false, false, ErrorCodes.LobbyAnticheatRequired)]
	[InlineData(EKnownAnticheatID.NONE, true, true, true, null)]
	public void AnEasyAnticheatPlaylistQueuesOnlyEasyAnticheatBuilds(EKnownAnticheatID build, bool requireEasyAnticheat, bool botPlaylist, bool holdsBotsRun, string? refusal)
	{
		Assert.Equal(refusal, LobbyAnticheat.QueueRefusal(build, requireEasyAnticheat, botPlaylist, holdsBotsRun));
	}

	[Fact]
	public void ThePlaylistOffersTheEasyAnticheatRequirementToTheMatchmaker()
	{
		PlaylistSnapshot snapshot = PlaylistSnapshot.From([Bot() with { RequireEasyAnticheat = true }]);
		Assert.True(snapshot.Playlists[7].RequireEasyAnticheat);
		Assert.True(PlaylistSeed.Playlists.Single(p => p.Id == 0).RequireEasyAnticheat);
		Assert.False(PlaylistSeed.Playlists.Single(p => p.Id == 1).RequireEasyAnticheat);
		Assert.True(new PlaylistRequest { RequireEasyAnticheat = true }.ApplyTo(Bot()).RequireEasyAnticheat);
		Assert.True(new PlaylistRequest().ApplyTo(Bot() with { RequireEasyAnticheat = true }).RequireEasyAnticheat);
	}

	[Fact]
	public void ABotPlaylistIsOnePlayerAgainstOneBot()
	{
		Assert.Null(PlaylistRules.Check(Bot()));
		Assert.Equal("bot_opponent", PlaylistRules.Check(Bot(desired: 3)));
		Assert.Equal("team_size", PlaylistRules.Check(Bot(teamSize: 2)));
	}

	[Fact]
	public void ThePlaylistOffersTheFlagToTheMatchmaker()
	{
		PlaylistSnapshot snapshot = PlaylistSnapshot.From([Bot()]);

		Assert.True(snapshot.Playlists[7].BotOpponent);
	}

	[Fact]
	public void TheBotPermissionNeverReachesABuiltInRole()
	{
		Assert.True(Permissions.IsRoleAssignable(Permissions.BotsRun));
		Assert.DoesNotContain(Permissions.BotsRun, Permissions.Human);
		Assert.DoesNotContain(Permissions.BotsRun, RoleCatalog.Defaults.Roles[RoleCatalog.Owner].Permissions);
		Assert.False(Permissions.AnyNeedsTwoFactor([Permissions.BotsRun]));
	}

	private static RoleChange BotRole(string name) => new(name, "Bot", null, null, 10, new HashSet<string>([Permissions.BotsRun], StringComparer.Ordinal));

	[Fact]
	public void OnlyAnOwnerPutsBotsRunOnARole()
	{
		Assert.NotNull(RoleDefinitionRules.CheckCreate(RoleCatalog.Defaults, RoleCatalog.AdminPosition, Permissions.Human, BotRole("bot")));
		Assert.Null(RoleDefinitionRules.CheckCreate(RoleCatalog.Defaults, RoleCatalog.OwnerPosition, Permissions.Human, BotRole("bot")));
	}

	[Fact]
	public void BotsRunNeverGoesOnTheEveryoneRole()
	{
		RoleDefinition everyone = RoleCatalog.Defaults.Roles[RoleCatalog.Everyone];
		RoleChange wanted = new(everyone.Name, everyone.DisplayName, everyone.Color, everyone.Description, everyone.Position, new HashSet<string>(everyone.Permissions.Append(Permissions.BotsRun), StringComparer.Ordinal), everyone.Tag);

		Assert.NotNull(RoleDefinitionRules.CheckUpdate(RoleCatalog.Defaults, RoleCatalog.OwnerPosition, Permissions.Human, everyone, wanted));
	}
}
