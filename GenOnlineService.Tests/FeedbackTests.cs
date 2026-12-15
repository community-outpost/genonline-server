using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Xunit;

namespace GenOnlineService.Tests;

public class FeedbackTests
{
	private static FeedbackRequest Valid(string category = "bug", string? faction = "gla", string? description = "The Battle Bus loses its passengers.") => new()
	{
		Category = category,
		Faction = faction,
		Description = description,
		ClientVersion = "2026.12.4",
		Game = "zerohour",
		ExeCrc = 0x7165B2A5,
		IniCrc = 0x37971BE8,
	};

	private static string FieldOf(Result<FeedbackReport> result)
	{
		Assert.False(result.Ok);
		Assert.Equal(ErrorCodes.InvalidArgument, result.Code);
		return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(result.Params, RealtimeJson.Create())).GetProperty("field").GetString()!;
	}

	[Fact]
	public void TakesAReportOutsideAMatch()
	{
		Result<FeedbackReport> result = FeedbackActions.Validate(Valid());
		Assert.True(result.Ok);
		FeedbackReport row = result.Data!;
		Assert.Equal("bug", row.Category);
		Assert.Equal("gla", row.Faction);
		Assert.Equal("zerohour", row.Game);
		Assert.Equal(0x7165B2A5L, row.ExeCrc);
		Assert.Equal(0x37971BE8L, row.IniCrc);
		Assert.Null(row.MatchID);
		Assert.Null(row.Frame);
	}

	[Fact]
	public void KeepsTheMatchContext()
	{
		Result<FeedbackReport> result = FeedbackActions.Validate(Valid() with { MatchId = 42, Map = "Defcon 12 v3", Army = "GLA Toxin", Frame = 54000 });
		Assert.True(result.Ok);
		Assert.Equal(42L, result.Data!.MatchID);
		Assert.Equal("Defcon 12 v3", result.Data.Map);
		Assert.Equal("GLA Toxin", result.Data.Army);
		Assert.Equal(54000L, result.Data.Frame);
	}

	[Fact]
	public void DropsAFrameWithoutAMatch()
	{
		Assert.Null(FeedbackActions.Validate(Valid() with { Frame = 54000 }).Data!.Frame);
	}

	[Fact]
	public void FactionDefaultsToNone()
	{
		Assert.Equal("none", FeedbackActions.Validate(Valid(faction: null)).Data!.Faction);
	}

	[Fact]
	public void TrimsTheDescriptionAndClipsTheOptionalText()
	{
		Result<FeedbackReport> result = FeedbackActions.Validate(Valid(description: "  text  ") with { MatchId = 1, Map = new string('m', 300) });
		Assert.Equal("text", result.Data!.Description);
		Assert.Equal(128, result.Data.Map!.Length);
	}

	[Theory]
	[InlineData("bug")]
	[InlineData("balance")]
	[InlineData("feature")]
	[InlineData("feedback")]
	public void TakesEveryCategory(string category)
	{
		Assert.True(FeedbackActions.Validate(Valid(category)).Ok);
	}

	[Fact]
	public void RefusesBadFields()
	{
		Assert.Equal("category", FieldOf(FeedbackActions.Validate(Valid("praise"))));
		Assert.Equal("faction", FieldOf(FeedbackActions.Validate(Valid(faction: "soviet"))));
		Assert.Equal("description", FieldOf(FeedbackActions.Validate(Valid(description: "   "))));
		Assert.Equal("description", FieldOf(FeedbackActions.Validate(Valid(description: new string('x', 2001)))));
		Assert.Equal("game", FieldOf(FeedbackActions.Validate(Valid() with { Game = "none" })));
		Assert.Equal("exe_crc", FieldOf(FeedbackActions.Validate(Valid() with { ExeCrc = null })));
		Assert.Equal("ini_crc", FieldOf(FeedbackActions.Validate(Valid() with { IniCrc = 0x1_0000_0000 })));
		Assert.Equal("match_id", FieldOf(FeedbackActions.Validate(Valid() with { MatchId = 0 })));
		Assert.Equal("frame", FieldOf(FeedbackActions.Validate(Valid() with { MatchId = 1, Frame = -1 })));
	}

	[Fact]
	public void LimitsReportsPerPlayer()
	{
		FeedbackRateLimiter.Reset();
		for (int i = 0; i < FeedbackRateLimiter.Reports; i++)
		{
			Assert.True(FeedbackRateLimiter.TryConsume(7, out _));
		}
		Assert.False(FeedbackRateLimiter.TryConsume(7, out long retryAfterMs));
		Assert.True(retryAfterMs > 0);
		Assert.True(FeedbackRateLimiter.TryConsume(8, out _));
		FeedbackRateLimiter.Reset();
	}
}
