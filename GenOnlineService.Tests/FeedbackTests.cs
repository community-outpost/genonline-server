using System.Text.Json;
using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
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

	// PostgreSQL refuses a NUL in text: control characters are dropped, the description keeps its line breaks and tabs
	[Fact]
	public void DropsControlCharactersTheDatabaseWouldRefuse()
	{
		Result<FeedbackReport> result = FeedbackActions.Validate(Valid(description: "line one\nline\0 two\t\u0007") with { MatchId = 1, Map = "Tour\0nament", Army = "\0", ClientVersion = "1.0\u001b" });
		Assert.Equal("line one\nline two", result.Data!.Description);
		Assert.Equal("Tournament", result.Data.Map);
		Assert.Null(result.Data.Army);
		Assert.Equal("1.0", result.Data.ClientVersion);
		Assert.Equal("description", FieldOf(FeedbackActions.Validate(Valid(description: "\0\0"))));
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

	// A cleaned report goes in whole, a report past the retention is purged, and an erased account takes its reports along
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task StoresPurgesAndErasesReports(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();

		FeedbackReport cleaned = FeedbackActions.Validate(Valid(description: "first\nsecond\0") with { MatchId = 9, Map = "Map\0", Frame = 600 }).Data!;
		cleaned.ReporterID = 5;
		long id = await global::Database.Feedback.Add(db, cleaned);
		FeedbackReport stored = await db.FeedbackReports.AsNoTracking().SingleAsync(r => r.ID == id);
		Assert.Equal("first\nsecond", stored.Description);
		Assert.Equal("Map", stored.Map);
		Assert.Equal(600, stored.Frame);

		FeedbackReport other = FeedbackActions.Validate(Valid()).Data!;
		other.ReporterID = 6;
		long otherID = await global::Database.Feedback.Add(db, other);

		Assert.Equal(0, await global::Database.Feedback.PurgeExpired(db, DateTime.UtcNow));
		Assert.Equal(1, await global::Database.Feedback.DeleteUserData(db, 5));
		Assert.Equal(new[] { otherID }, await db.FeedbackReports.AsNoTracking().Select(r => r.ID).ToArrayAsync());
		Assert.Equal(1, await global::Database.Feedback.PurgeExpired(db, DateTime.UtcNow + global::Database.Feedback.Retention + TimeSpan.FromMinutes(1)));
	}
}
