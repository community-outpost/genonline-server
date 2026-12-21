using System.Text.Json;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

[Collection(AdminAreaCollection.Name)]
public class RatingChangeTests
{
	[Fact]
	public void TheEventCarriesTheMatchTheGameAndBothRatings()
	{
		string json = JsonSerializer.Serialize(new RatingChangeEvent { MatchId = 77, Game = ClientGames.Generals, Before = 1500, After = 1516 }, RealtimeJson.Create());
		Assert.Equal("{\"match_id\":77,\"game\":\"generals\",\"before\":1500,\"after\":1516}", json);
	}

	[Fact]
	public void EachPlayerHearsOnlyTheirOwnRatingOnTheirGameClient()
	{
		List<(string Group, string Method, object? Event)> sent = new();
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			RatingChangeEvent.Publish(77, ClientGames.ZeroHour, [(10, 1500, 1516), (11, 1480, 1464)]);
		}
		finally
		{
			RealtimeOut.Initialize(null!);
		}

		Assert.Equal(
			[(RealtimeGroups.UserGame(10), nameof(IRealtimeClient.RatingChange), new RatingChangeEvent { MatchId = 77, Game = ClientGames.ZeroHour, Before = 1500, After = 1516 }),
			 (RealtimeGroups.UserGame(11), nameof(IRealtimeClient.RatingChange), new RatingChangeEvent { MatchId = 77, Game = ClientGames.ZeroHour, Before = 1480, After = 1464 })],
			sent.Select(s => (s.Group, s.Method, Assert.IsType<RatingChangeEvent>(s.Event))).ToArray());
	}
}
