using System.Text.Json;
using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;
using Xunit;
using GenOnlineService.Contracts;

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
		ProbeServices.FeedbackLimiter.Reset();
		for (int i = 0; i < FeedbackRateLimiter.Reports; i++)
		{
			Assert.True(ProbeServices.FeedbackLimiter.TryConsume(7, out _));
		}
		Assert.False(ProbeServices.FeedbackLimiter.TryConsume(7, out long retryAfterMs));
		Assert.True(retryAfterMs > 0);
		Assert.True(ProbeServices.FeedbackLimiter.TryConsume(8, out _));
		ProbeServices.FeedbackLimiter.Reset();
	}

	[Fact]
	public void TheDailyCapIsLowerForASenderWhoseReportsAreOftenSpam()
	{
		Assert.Equal(20, FeedbackDailyCap.Reports);
		Assert.Equal(3, FeedbackDailyCap.OftenSpamReports);
		Assert.Equal(TimeSpan.FromHours(24), FeedbackDailyCap.Window);
		Assert.Equal(FeedbackDailyCap.Reports, FeedbackDailyCap.For(new global::Database.FeedbackSenderScore(0, 0)));
		Assert.Equal(FeedbackDailyCap.Reports, FeedbackDailyCap.For(new global::Database.FeedbackSenderScore(1, 6)));
		Assert.Equal(FeedbackDailyCap.OftenSpamReports, FeedbackDailyCap.For(new global::Database.FeedbackSenderScore(0, 6)));
	}

	[Fact]
	public void TheDailyCapWaitsForTheOldestCountedReportToLeaveTheWindow()
	{
		DateTime now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
		DateTime[] newestFirst = Enumerable.Range(0, 20).Select(i => now.AddHours(-1 - i)).ToArray();
		Assert.Equal(0, FeedbackDailyCap.RetryAfterMs(newestFirst[..19], 20, now));
		Assert.Equal((long)TimeSpan.FromHours(4).TotalMilliseconds, FeedbackDailyCap.RetryAfterMs(newestFirst, 20, now));
		// a sender over a cap that was lowered waits until the count falls under the new cap
		Assert.Equal((long)TimeSpan.FromHours(21).TotalMilliseconds, FeedbackDailyCap.RetryAfterMs(newestFirst[..3], 3, now));
		Assert.Equal(1, FeedbackDailyCap.RetryAfterMs([now - FeedbackDailyCap.Window], 1, now));
	}

	private static long RetryAfterMsOf<T>(Result<T> result) where T : class
	{
		Assert.False(result.Ok);
		Assert.Equal(ErrorCodes.RateLimited, result.Code);
		return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(result.Params, RealtimeJson.Create())).GetProperty("retry_after_ms").GetInt64();
	}

	private static async Task AddAt(AppDbContext db, long reporter, DateTime at, string status = FeedbackStatuses.Open)
	{
		FeedbackReport report = FeedbackActions.Validate(Valid()).Data!;
		report.ReporterID = reporter;
		long id = await ProbeServices.FeedbackRows.Add(db, report);
		await db.FeedbackReports.Where(r => r.ID == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, at).SetProperty(r => r.Status, status));
	}

	// The senders are ids no other test uses, because the 10 minute limiter is shared by the whole process
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task CapsTheReportsOfASenderInADay(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var factory = new MatchesLegacyHttpTests.OneContextFactory(probe);
		const long sender = 91001;
		DateTime now = DateTime.UtcNow;

		await AddAt(db, sender, now.AddHours(-25));
		for (int i = 0; i < FeedbackDailyCap.Reports; i++)
		{
			await AddAt(db, sender, now.AddHours(-23).AddMinutes(30 * i));
		}

		long retryAfterMs = RetryAfterMsOf(await ProbeServices.Feedback(factory).SubmitAsync(sender, Valid()));
		Assert.InRange(retryAfterMs, (long)TimeSpan.FromMinutes(59).TotalMilliseconds, (long)TimeSpan.FromHours(1).TotalMilliseconds);

		await db.FeedbackReports.Where(r => r.ReporterID == sender && r.CreatedAt < now.AddHours(-22.75)).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, now.AddHours(-30)));
		Assert.True((await ProbeServices.Feedback(factory).SubmitAsync(sender, Valid())).Ok);
		Assert.False((await ProbeServices.Feedback(factory).SubmitAsync(sender, Valid())).Ok);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ASenderWhoseReportsAreOftenSpamMaySendThreeADay(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var factory = new MatchesLegacyHttpTests.OneContextFactory(probe);
		const long spammer = 91002;
		const long mixed = 91003;
		DateTime now = DateTime.UtcNow;

		// six reviewed reports from last week: all spam for one sender, one kept for the other
		for (int i = 0; i < 6; i++)
		{
			await AddAt(db, spammer, now.AddDays(-7), FeedbackStatuses.Spam);
			await AddAt(db, mixed, now.AddDays(-7), i == 0 ? FeedbackStatuses.Kept : FeedbackStatuses.Spam);
		}
		Assert.Equal(global::Database.FeedbackSenderBands.OftenSpam, (await ProbeServices.FeedbackRows.SenderScores(db, [spammer]))[spammer].Band);
		Assert.Equal(global::Database.FeedbackSenderBands.Mixed, (await ProbeServices.FeedbackRows.SenderScores(db, [mixed]))[mixed].Band);

		for (int i = 0; i < FeedbackDailyCap.OftenSpamReports; i++)
		{
			await AddAt(db, spammer, now.AddHours(-2 - i));
			await AddAt(db, mixed, now.AddHours(-2 - i));
		}

		long retryAfterMs = RetryAfterMsOf(await ProbeServices.Feedback(factory).SubmitAsync(spammer, Valid()));
		Assert.InRange(retryAfterMs, (long)TimeSpan.FromHours(19).TotalMilliseconds, (long)TimeSpan.FromHours(20).TotalMilliseconds);
		Assert.True((await ProbeServices.Feedback(factory).SubmitAsync(mixed, Valid())).Ok);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheTenMinuteLimitStillAppliesUnderTheDailyCap(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		var factory = new MatchesLegacyHttpTests.OneContextFactory(probe);
		const long sender = 91004;

		for (int i = 0; i < FeedbackRateLimiter.Reports; i++)
		{
			Assert.True((await ProbeServices.Feedback(factory).SubmitAsync(sender, Valid())).Ok);
		}
		long retryAfterMs = RetryAfterMsOf(await ProbeServices.Feedback(factory).SubmitAsync(sender, Valid()));
		Assert.InRange(retryAfterMs, 1, (long)FeedbackRateLimiter.Window.TotalMilliseconds);
		await using AppDbContext db = probe.Open();
		Assert.Equal(FeedbackRateLimiter.Reports, await db.FeedbackReports.CountAsync(r => r.ReporterID == sender));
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
		long id = await ProbeServices.FeedbackRows.Add(db, cleaned);
		FeedbackReport stored = await db.FeedbackReports.AsNoTracking().SingleAsync(r => r.ID == id);
		Assert.Equal("first\nsecond", stored.Description);
		Assert.Equal("Map", stored.Map);
		Assert.Equal(600, stored.Frame);

		FeedbackReport other = FeedbackActions.Validate(Valid()).Data!;
		other.ReporterID = 6;
		long otherID = await ProbeServices.FeedbackRows.Add(db, other);

		Assert.Equal(0, await ProbeServices.FeedbackRows.PurgeExpired(db, DateTime.UtcNow));
		Assert.Equal(1, await global::Database.Feedback.DeleteUserData(db, 5));
		Assert.Equal(new[] { otherID }, await db.FeedbackReports.AsNoTracking().Select(r => r.ID).ToArrayAsync());
		Assert.Equal(1, await ProbeServices.FeedbackRows.PurgeExpired(db, DateTime.UtcNow + global::Database.Feedback.Retention + TimeSpan.FromMinutes(1)));
	}
}

public class FeedbackSenderScoreTests
{
	[Theory]
	[InlineData(0, 0, "new")]
	[InlineData(4, 4, "new")]
	[InlineData(0, 4, "new")]
	[InlineData(5, 5, "reliable")]
	[InlineData(4, 5, "mixed")]
	[InlineData(7, 8, "reliable")]
	[InlineData(6, 8, "mixed")]
	[InlineData(1, 6, "mixed")]
	[InlineData(0, 6, "often_spam")]
	[InlineData(0, 5, "often_spam")]
	[InlineData(36, 40, "reliable")]
	[InlineData(14, 50, "often_spam")]
	[InlineData(15, 50, "mixed")]
	public void BandsFollowTheScoreAndTheDecidedCount(int kept, int decided, string band)
	{
		Assert.Equal(band, new global::Database.FeedbackSenderScore(kept, decided).Band);
	}

	// The score is exactly 75 percent at 7 of 8 and exactly 30 percent at 1 of 6, and both boundaries fall on the better side
	[Fact]
	public void TheBoundariesAreExact()
	{
		Assert.Equal(0.75, new global::Database.FeedbackSenderScore(7, 8).Score);
		Assert.Equal("reliable", new global::Database.FeedbackSenderScore(7, 8).Band);
		Assert.Equal("mixed", new global::Database.FeedbackSenderScore(6, 8).Band);
		Assert.Equal(0.3, new global::Database.FeedbackSenderScore(1, 6).Score, 12);
		Assert.Equal("mixed", new global::Database.FeedbackSenderScore(1, 6).Band);
		Assert.Equal("often_spam", new global::Database.FeedbackSenderScore(0, 6).Band);
		Assert.Equal(0.5, new global::Database.FeedbackSenderScore(0, 0).Score);
		Assert.Equal(5, global::Database.FeedbackSenderScore.MinimumDecided);
	}

	[Theory]
	[InlineData("reliable", "Reliable sender")]
	[InlineData("mixed", "Mixed sender")]
	[InlineData("often_spam", "Often spam")]
	[InlineData("new", "New sender")]
	public void EveryBandHasAPlainLabel(string band, string label)
	{
		Assert.Equal(label, Portal.Client.PortalFeedback.SenderBand(band));
	}

	[Fact]
	public void OnlyTheStaffReportCarriesTheScore()
	{
		string[] carriers = typeof(Rest.FeedbackSenderScoreView).Assembly.GetTypes()
			.Where(t => t.GetProperties().Any(p => p.PropertyType == typeof(Rest.FeedbackSenderScoreView)))
			.Select(t => t.Name).Order().ToArray();
		Assert.Equal(["StaffFeedbackReport"], carriers);
	}
}
