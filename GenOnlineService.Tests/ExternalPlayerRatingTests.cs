using Microsoft.Extensions.Configuration;
using Xunit;

namespace GenOnlineService.Tests;

public class ExternalPlayerRatingTests
{
	// Answer of strata.gamereplays.org/api/players/90?league_id=2, 2026-12-03
	private const string WithLeague = """{"data":{"90":{"overall":{"rating":1000,"matches":0},"season":{"rating":1000,"matches":0},"stats":{"matches":0,"wins":0,"losses":0,"win_rate":0,"current_streak":0,"best_win_streak":0}}}}""";
	// Answer of strata.gamereplays.org/api/players/90 without a league
	private const string WithoutLeague = """{"data":{"90":{"stats":{"matches":0,"wins":0,"losses":0,"win_rate":0,"current_streak":0,"best_win_streak":0}}}}""";

	[Fact]
	public void ReadsTheRatingsOfThePlayerEndpoint()
	{
		EloData? elo = ExternalLeaderboardsClient.ReadPlayerRating(WithLeague.Replace("\"rating\":1000,\"matches\":0},\"season\"", "\"rating\":1234,\"matches\":7},\"season\""), 90);
		Assert.NotNull(elo);
		Assert.Equal(1234, elo.Rating);
		Assert.Equal(1000, elo.MonthlyRating);
		Assert.Equal(7, elo.NumMatches);
	}

	[Fact]
	public void AnAnswerWithoutTheLeagueOrThePlayerHasNoRating()
	{
		Assert.Null(ExternalLeaderboardsClient.ReadPlayerRating(WithoutLeague, 90));
		Assert.Null(ExternalLeaderboardsClient.ReadPlayerRating(WithLeague, 91));
	}

	[Theory]
	[InlineData("zerohour", null, null, "old")]
	[InlineData("zerohour", "", null, "old")]
	[InlineData("zerohour", "zh", null, "zh")]
	[InlineData("generals", null, "gen", "gen")]
	[InlineData("generals", "zh", null, null)]
	public void EachGameHasItsOwnRatingAddressAndZeroHourFallsBackToTheOldSetting(string game, string? zeroHour, string? generals, string? expected)
	{
		IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["ExternalLeaderboards:GetUrl"] = "old",
			["ExternalLeaderboards:GetUrls:zerohour"] = zeroHour,
			["ExternalLeaderboards:GetUrls:generals"] = generals
		}).Build();
		Assert.Equal(expected, ExternalLeaderboardsClient.GetUrlOf(config, game));
	}

	// The old path answered the same shape without stats, so the parser still reads it
	[Fact]
	public void ReadsTheOldRatingAnswer()
	{
		EloData? elo = ExternalLeaderboardsClient.ReadPlayerRating("""{"data":{"90":{"overall":{"rating":1000,"matches":0},"season":{"rating":1000,"matches":0}}}}""", 90);
		Assert.NotNull(elo);
		Assert.Equal(1000, elo.Rating);
	}

	// Strata writes an empty data object as an empty array
	[Fact]
	public void AnEmptyDataArrayMeansNoRatings()
	{
		Dictionary<long, EloRefreshEntry>? ratings = ExternalLeaderboardsClient.ReadRatings("""{"data":[]}""");
		Assert.NotNull(ratings);
		Assert.Empty(ratings);
		Assert.Null(ExternalLeaderboardsClient.ReadPlayerRating("""{"data":[]}""", 90));
	}

	[Fact]
	public void AnAnswerWithoutDataHasNoRatings()
	{
		Assert.Null(ExternalLeaderboardsClient.ReadRatings("""{"message":"ok"}"""));
		Assert.Null(ExternalLeaderboardsClient.ReadRatings("""{"data":null}"""));
	}

	[Fact]
	public void ReadsTheRatingsOfEveryPlayerInAnIngestAnswer()
	{
		Dictionary<long, EloRefreshEntry>? ratings = ExternalLeaderboardsClient.ReadRatings("""{"data":{"90":{"overall":{"rating":1010,"matches":3},"season":{"rating":1005,"matches":1}},"91":{"overall":{"rating":990,"matches":3},"season":{"rating":995,"matches":1}}}}""");
		Assert.NotNull(ratings);
		Assert.Equal(1010, ratings[90].overall.rating);
		Assert.Equal(995, ratings[91].season.rating);
	}

	[Fact]
	public void AnUnreadableAnswerThrowsAndIsLoggedByItsStart()
	{
		Assert.ThrowsAny<System.Text.Json.JsonException>(() => ExternalLeaderboardsClient.ReadRatings("<html>Bad gateway</html>"));
		Assert.ThrowsAny<System.Text.Json.JsonException>(() => ExternalLeaderboardsClient.ReadRatings("""{"data":[{"overall":{}}]}"""));
		Assert.Equal(200, ExternalLeaderboardsClient.ExcerptOf(new string('x', 500)).Length);
		Assert.Equal("short", ExternalLeaderboardsClient.ExcerptOf("short"));
	}
}
