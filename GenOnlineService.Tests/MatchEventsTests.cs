using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class MatchEventsTests
{
	private static readonly long[] s_roster = [10, 20, 30];

	private static MatchEventItem Removed(int seq = 1, long? subject = 20, string? reason = "voted_out", long? frame = 600) =>
		new() { Seq = seq, Type = "player_removed", Frame = frame, SubjectUserId = subject, Reason = reason };

	private static MatchEventItem Vote(int seq = 1, long? subject = 20, long? actor = 10) =>
		new() { Seq = seq, Type = "vote", Frame = 600, SubjectUserId = subject, ActorUserId = actor };

	private static Result<List<MatchEvent>> Check(params MatchEventItem[] events) =>
		MatchEventActions.Validate(new MatchEventsRequest { Events = events }, s_roster);

	private static string FieldOf(Result<List<MatchEvent>> result)
	{
		Assert.False(result.Ok);
		Assert.Equal(ErrorCodes.InvalidArgument, result.Code);
		return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(result.Params, RealtimeJson.Create())).GetProperty("field").GetString()!;
	}

	[Fact]
	public void TakesTheThreeTypes()
	{
		Result<List<MatchEvent>> result = Check(Vote(1), Removed(2), new MatchEventItem { Seq = 3, Type = "desync", Frame = 30417 });
		Assert.True(result.Ok);
		List<MatchEvent> rows = result.Data!;
		Assert.Equal(3, rows.Count);

		Assert.Equal(MatchEventTypes.Vote, rows[0].Type);
		Assert.Equal(20L, rows[0].SubjectUserID);
		Assert.Equal(10L, rows[0].ActorUserID);
		Assert.Null(rows[0].Reason);

		Assert.Equal(MatchEventTypes.PlayerRemoved, rows[1].Type);
		Assert.Equal(20L, rows[1].SubjectUserID);
		Assert.Null(rows[1].ActorUserID);
		Assert.Equal("voted_out", rows[1].Reason);

		Assert.Equal(MatchEventTypes.Desync, rows[2].Type);
		Assert.Equal(30417L, rows[2].Frame);
		Assert.Null(rows[2].SubjectUserID);
		Assert.Null(rows[2].ActorUserID);
		Assert.Null(rows[2].Reason);
	}

	[Theory]
	[InlineData("left")]
	[InlineData("voted_out")]
	[InlineData("connection_closed")]
	[InlineData("timed_out")]
	[InlineData("removed_by_router")]
	public void TakesEveryReasonOfTheClient(string reason)
	{
		Assert.True(Check(Removed(reason: reason)).Ok);
	}

	[Fact]
	public void APlayerMayReportItsOwnLeave()
	{
		Assert.True(Check(Removed(subject: 10, reason: "left")).Ok);
	}

	[Fact]
	public void DropsFieldsThatDoNotBelongToTheType()
	{
		Result<List<MatchEvent>> result = Check(new MatchEventItem { Seq = 1, Type = "desync", Frame = 5, SubjectUserId = 999, ActorUserId = 998, Reason = "left" });
		Assert.True(result.Ok);
		Assert.Null(result.Data![0].SubjectUserID);
		Assert.Null(result.Data[0].ActorUserID);
		Assert.Null(result.Data[0].Reason);
	}

	[Fact]
	public void RefusesAnEmptyOrOversizedList()
	{
		Assert.Equal("events", FieldOf(MatchEventActions.Validate(new MatchEventsRequest(), s_roster)));
		Assert.Equal("events", FieldOf(Check()));
		MatchEventItem[] many = Enumerable.Range(1, Database.MatchEvents.MaximumEvents + 1).Select(seq => new MatchEventItem { Seq = seq, Type = "desync", Frame = 1 }).ToArray();
		Assert.Equal("events", FieldOf(Check(many)));
		Assert.True(Check(many[..Database.MatchEvents.MaximumEvents]).Ok);
	}

	[Fact]
	public void RefusesASeqBelowOneOrTwiceInOneBody()
	{
		Assert.Equal("seq", FieldOf(Check(Removed(seq: 0))));
		Assert.Equal("seq", FieldOf(Check(new MatchEventItem { Type = "desync", Frame = 1 })));
		Assert.Equal("seq", FieldOf(Check(Vote(4), Removed(4))));
	}

	[Fact]
	public void RefusesASeqAboveTheCapSoConcurrentRequestsCannotStoreMore()
	{
		Assert.True(Check(Removed(seq: Database.MatchEvents.MaximumEvents)).Ok);
		Assert.Equal("seq", FieldOf(Check(Removed(seq: Database.MatchEvents.MaximumEvents + 1))));
	}

	[Fact]
	public void RefusesAFrameOutsideTheCounterOfTheClient()
	{
		Assert.Equal("frame", FieldOf(Check(Removed(frame: -1))));
		Assert.Equal("frame", FieldOf(Check(Removed(frame: null))));
		Assert.Equal("frame", FieldOf(Check(Removed(frame: (long)UInt32.MaxValue + 1))));
		Assert.True(Check(Removed(frame: UInt32.MaxValue)).Ok);
	}

	[Fact]
	public void RefusesPlayersOutsideTheMatch()
	{
		Assert.Equal("subject_user_id", FieldOf(Check(Removed(subject: 99))));
		Assert.Equal("subject_user_id", FieldOf(Check(Removed(subject: null))));
		Assert.Equal("subject_user_id", FieldOf(Check(Vote(subject: 99))));
		Assert.Equal("actor_user_id", FieldOf(Check(Vote(actor: 99))));
		Assert.Equal("actor_user_id", FieldOf(Check(Vote(actor: null))));
	}

	[Fact]
	public void RefusesAVoteAgainstOneself()
	{
		Assert.Equal("actor_user_id", FieldOf(Check(Vote(subject: 20, actor: 20))));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("kicked")]
	public void RefusesAnUnknownReason(string? reason)
	{
		Assert.Equal("reason", FieldOf(Check(Removed(reason: reason))));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("stall")]
	[InlineData("VOTE")]
	public void RefusesAnUnknownType(string? type)
	{
		Assert.Equal("type", FieldOf(Check(new MatchEventItem { Seq = 1, Type = type, Frame = 1 })));
	}

	private static MatchEventItem LocalApi(MatchEventLocalApi? localApi) =>
		new() { Seq = 1, Type = "local_api", Frame = 36000, LocalApi = localApi };

	[Fact]
	public void TakesTheLocalApiUseOfTheClient()
	{
		const string body = """{"events":[{"seq":4,"type":"local_api","frame":36000,"local_api":{"player_s":0,"observer_s":1520,"max_readers":1,"not_allowed":2,"uses":{"local_api.stats":9120,"local_api.query":37}}}]}""";
		MatchEventsRequest request = JsonSerializer.Deserialize<MatchEventsRequest>(body, RealtimeJson.Create())!;
		Result<List<MatchEvent>> result = MatchEventActions.Validate(request, s_roster);
		Assert.True(result.Ok);
		MatchEvent row = result.Data![0];
		Assert.Equal(MatchEventTypes.LocalApi, row.Type);
		Assert.Null(row.SubjectUserID);
		JsonElement details = JsonSerializer.Deserialize<JsonElement>(row.Details!);
		Assert.Equal(1520, details.GetProperty("observer_s").GetInt64());
		Assert.Equal(1, details.GetProperty("max_readers").GetInt64());
		Assert.Equal(2, details.GetProperty("not_allowed").GetInt64());
		Assert.Equal(9120, details.GetProperty("uses").GetProperty("local_api.stats").GetInt64());
		Assert.Equal(37, details.GetProperty("uses").GetProperty("local_api.query").GetInt64());
	}

	[Fact]
	public void RefusesALocalApiEventOutOfRange()
	{
		Assert.Equal("local_api", FieldOf(Check(LocalApi(null))));
		Assert.Equal("local_api", FieldOf(Check(LocalApi(new MatchEventLocalApi { ObserverS = -1 }))));
		Assert.Equal("local_api", FieldOf(Check(LocalApi(new MatchEventLocalApi { MaxReaders = 5 }))));
		Assert.Equal("local_api", FieldOf(Check(LocalApi(new MatchEventLocalApi { Uses = new Dictionary<string, long> { ["local_api.stats"] = -1 } }))));
		Assert.Equal("local_api", FieldOf(Check(LocalApi(new MatchEventLocalApi { Uses = new Dictionary<string, long> { ["local_api.everything"] = 1 } }))));
		Assert.Equal("local_api", FieldOf(Check(LocalApi(new MatchEventLocalApi { Uses = new Dictionary<string, long> { ["users.revoke"] = 1 } }))));
		Assert.True(Check(LocalApi(new MatchEventLocalApi { MaxReaders = 4 })).Ok);
	}

	[Fact]
	public void ARetryStoresOnlyWhatIsNotStoredYet()
	{
		List<MatchEvent> sent = [new MatchEvent { Seq = 1 }, new MatchEvent { Seq = 2 }, new MatchEvent { Seq = 3 }];
		Assert.Equal(new[] { 3 }, Database.MatchEvents.NewOf(sent, [1, 2]).Select(e => e.Seq));
		Assert.Empty(Database.MatchEvents.NewOf(sent, [1, 2, 3]));
		Assert.Equal(3, Database.MatchEvents.NewOf(sent, []).Count);
	}
}
