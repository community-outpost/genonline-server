using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class ChatTranslationTests
{
	internal sealed class FakeLibreTranslate(Func<string, string> answer) : HttpMessageHandler
	{
		public List<(string Path, JsonElement Body)> Requests { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			string path = request.RequestUri!.AbsolutePath.TrimStart('/');
			Requests.Add((path, JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone()));
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(path), Encoding.UTF8, "application/json") };
		}
	}

	public class Recorder : DispatchProxy
	{
		public IReadOnlyList<long> To = [];
		public List<(IReadOnlyList<long> To, string Method, object? Event)> Sent = null!;

		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			Sent.Add((To, targetMethod!.Name, args?.FirstOrDefault()));
			return Task.CompletedTask;
		}
	}

	internal static string French(string path) => path == "detect" ? "[{\"confidence\":92.0,\"language\":\"fr\"}]" : "{\"translatedText\":\"Good game everyone\"}";

	internal static ChatTranslator Translator(FakeLibreTranslate handler, List<(IReadOnlyList<long>, string, object?)>? sent = null, long[]? staff = null, TimeProvider? time = null, bool forPrivate = false) =>
		new(new ChatTranslator.Settings(new Uri("http://libretranslate:5000/"), "key", Private: forPrivate), new HttpClient(handler), null, new ChatRepository(), ids =>
		{
			IRealtimeClient client = DispatchProxy.Create<IRealtimeClient, Recorder>();
			((Recorder)(object)client).To = ids;
			((Recorder)(object)client).Sent = sent ?? [];
			return client;
		}, () => staff ?? [], time ?? TimeProvider.System);

	private static ChatMessage Line(string kind, string content = "Bien joué tout le monde") => new()
	{
		ID = 41,
		Kind = kind,
		ChannelID = kind == ChatMessageKinds.Channel ? 5 : null,
		LobbyID = kind == ChatMessageKinds.Lobby ? 12 : null,
		MatchID = kind == ChatMessageKinds.Match ? 9 : null,
		SenderID = 300,
		Type = ChatMessageTypes.Chat,
		Content = content
	};

	[Fact]
	public async Task EnglishIsDetectedAndNeverTranslated()
	{
		FakeLibreTranslate handler = new(_ => "[{\"confidence\":88.0,\"language\":\"en\"}]");
		Assert.Null(await Translator(handler).TranslateAsync("gg everyone"));
		Assert.Equal(["detect"], handler.Requests.Select(r => r.Path));
	}

	[Fact]
	public async Task AnotherLanguageIsTranslatedToEnglishFromTheDetectedLanguage()
	{
		FakeLibreTranslate handler = new(French);
		ChatTranslator.TranslatedText? translated = await Translator(handler).TranslateAsync("Bien joué tout le monde");

		Assert.Equal(new ChatTranslator.TranslatedText("fr", "Good game everyone"), translated);
		JsonElement body = handler.Requests[1].Body;
		Assert.Equal("translate", handler.Requests[1].Path);
		Assert.Equal("fr", body.GetProperty("source").GetString());
		Assert.Equal("en", body.GetProperty("target").GetString());
		Assert.Equal("key", body.GetProperty("api_key").GetString());
	}

	[Fact]
	public async Task ATranslationEqualToTheOriginalIsDropped()
	{
		FakeLibreTranslate handler = new(path => path == "detect" ? "[{\"confidence\":20.0,\"language\":\"de\"}]" : "{\"translatedText\":\"GG \"}");
		Assert.Null(await Translator(handler).TranslateAsync("gg"));
	}

	[Fact]
	public async Task AFailedCallPausesTranslation()
	{
		int calls = 0;
		FakeLibreTranslate handler = new(_ => { calls++; throw new HttpRequestException("down"); });
		ChatTranslator translator = Translator(handler);

		Assert.Null(await translator.TranslateAsync("Bonjour"));
		Assert.Null(await translator.TranslateAsync("Bonjour"));
		Assert.Equal(1, calls);
	}

	[Fact]
	public async Task AStaffRequestIgnoresThePauseAndReportsTheFailure()
	{
		bool down = true;
		FakeLibreTranslate handler = new(path => down ? throw new HttpRequestException("down") : French(path));
		ChatTranslator translator = Translator(handler);

		Assert.Null(await translator.TranslateAsync("Bonjour"));
		await Assert.ThrowsAsync<HttpRequestException>(() => translator.TranslateNowAsync("Bonjour"));
		down = false;
		Assert.Null(await translator.TranslateAsync("Bonjour"));
		Assert.Equal("Good game everyone", (await translator.TranslateNowAsync("Bonjour"))?.Text);
	}

	[Fact]
	public async Task AStaffRequestIsRefusedWhileTranslationIsOff()
	{
		(PortalChatLogLine? line, Failure? failure) = await ProbeServices.ChatLogs((IDbContextFactory<AppDbContext>)null!, null).TranslateAsync(new Database.ModerationActor(), 41);
		Assert.Null(line);
		Assert.Equal(RestCodes.ServiceUnavailable, failure?.Code);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AStaffRequestTranslatesAnOlderPublicLineOnceAndNeverADirectOne(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long channelLine, directLine;
		await using (AppDbContext db = probe.Open())
		{
			ChatMessage channel = new() { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = 300, Type = ChatMessageTypes.Chat, Content = "Bien joué tout le monde", CreatedAt = DateTime.UtcNow };
			ChatMessage direct = new() { Kind = ChatMessageKinds.Direct, RecipientID = 301, SenderID = 300, Type = ChatMessageTypes.Chat, Content = "Bonjour", CreatedAt = DateTime.UtcNow };
			db.ChatMessages.AddRange(channel, direct);
			await db.SaveChangesAsync();
			(channelLine, directLine) = (channel.ID, direct.ID);
		}
		FakeLibreTranslate handler = new(French);
		ChatTranslator translator = Translator(handler);
		ProbeFactory factory = new(probe);

		(PortalChatLogLine? line, Failure? failure) = await ProbeServices.ChatLogs(factory, translator).TranslateAsync(new Database.ModerationActor(), channelLine);
		Assert.Null(failure);
		Assert.Equal("[FR] Good game everyone", line?.Translation);
		Assert.Equal("[FR] Good game everyone", (await ProbeServices.ChatLogs(factory, translator).TranslateAsync(new Database.ModerationActor(), channelLine)).Line?.Translation);
		Assert.Equal(2, handler.Requests.Count);

		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.ChatLogs(factory, translator).TranslateAsync(new Database.ModerationActor(), directLine)).Failure?.Code);
		Assert.Equal(2, handler.Requests.Count);
		await using AppDbContext check = probe.Open();
		Assert.Equal(2, await check.AuditLog.CountAsync(a => a.Action == ModerationActions.ChatLogView));
	}

	private static string Snapshot(long id) =>
		"{\"id\":" + id + ",\"kind\":\"channel\",\"channel_id\":1,\"sender_id\":300,\"type\":\"chat\",\"content\":\"Bonjour\",\"created_at\":\"2026-12-01T10:00:00Z\"}";

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ACaseReviewerTranslatesOnlyReportEvidenceAsAPerson(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		long evidence, context, playerEvidence, other;
		await using (AppDbContext db = probe.Open())
		{
			ChatMessage[] lines = Enumerable.Range(0, 4).Select(_ => new ChatMessage { Kind = ChatMessageKinds.Channel, ChannelID = 1, SenderID = 300, Type = ChatMessageTypes.Chat, Content = "Bien joué tout le monde", CreatedAt = DateTime.UtcNow }).ToArray();
			db.ChatMessages.AddRange(lines);
			await db.SaveChangesAsync();
			(evidence, context, playerEvidence, other) = (lines[0].ID, lines[1].ID, lines[2].ID, lines[3].ID);
			db.PlayerReports.Add(new PlayerReport { ReporterID = 7, ReportedUserID = 300, MessageID = evidence, Evidence = "{\"message\":" + Snapshot(evidence) + ",\"before\":[" + Snapshot(context) + "],\"after\":[]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow });
			db.PlayerReports.Add(new PlayerReport { ReporterID = 7, ReportedUserID = 300, Evidence = "{\"messages\":[" + Snapshot(playerEvidence) + "]}", Status = PlayerReportStatuses.Open, CreatedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}
		ChatTranslator translator = Translator(new FakeLibreTranslate(French));
		ProbeFactory factory = new(probe);
		Database.ModerationActor reviewer = new() { Kind = AuditActorKinds.User, UserID = 21, Name = "user:21", Source = ModerationSources.Api };
		Database.ModerationActor service = new() { Kind = AuditActorKinds.ServiceAccount, UserID = 21, Name = "service_account:21", Source = ModerationSources.Api };

		foreach (long id in new[] { evidence, context, playerEvidence })
		{
			Assert.Null((await ProbeServices.ChatLogs(factory, translator).TranslateAsync(reviewer, id, evidenceOnly: true)).Failure);
		}
		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.ChatLogs(factory, translator).TranslateAsync(reviewer, other, evidenceOnly: true)).Failure?.Code);
		Assert.Equal(ErrorCodes.NotFound, (await ProbeServices.ChatLogs(factory, translator).TranslateAsync(service, evidence, evidenceOnly: true)).Failure?.Code);
		Assert.Null((await ProbeServices.ChatLogs(factory, translator).TranslateAsync(service, other)).Failure);
	}

	[Fact]
	public async Task TranslatingIsLimitedPerPerson()
	{
		TranslateRateLimiter.Reset();
		for (int i = 0; i < TranslateRateLimiter.Lines; i++)
		{
			Assert.True(TranslateRateLimiter.TryConsume(22, out _));
		}
		Assert.False(TranslateRateLimiter.TryConsume(22, out long retryAfterMs));
		Assert.True(retryAfterMs > 0);
		Assert.True(TranslateRateLimiter.TryConsume(23, out _));
		Database.ModerationActor reviewer = new() { Kind = AuditActorKinds.User, UserID = 22, Name = "user:22", Source = ModerationSources.Api };
		Assert.Equal(ErrorCodes.RateLimited, (await ProbeServices.ChatLogs((IDbContextFactory<AppDbContext>)null!, Translator(new FakeLibreTranslate(French))).TranslateAsync(reviewer, 9999)).Failure?.Code);
	}

	[Fact]
	public void OnlyStaffInTheAudienceReceiveTheTranslation()
	{
		Assert.Equal([2L], ChatTranslator.Recipients([1, 2], [2, 3, 4]));
		Assert.Equal([1L, 2L], ChatTranslator.Recipients([1, 2], null));
		Assert.Empty(ChatTranslator.Recipients([], [2, 3]));
	}

	[Fact]
	public async Task ALobbyTranslationReachesTheStaffMembersAndNoPlayer()
	{
		List<(IReadOnlyList<long> To, string Method, object? Event)> sent = [];
		await Translator(new FakeLibreTranslate(French), sent, staff: [7, 8]).ProcessAsync(Line(ChatMessageKinds.Lobby), [7, 300, 301]);

		(IReadOnlyList<long> to, string method, object? e) = Assert.Single(sent);
		Assert.Equal([7L], to);
		Assert.Equal(nameof(IRealtimeClient.MessageTranslation), method);
		MessageTranslationEvent translation = Assert.IsType<MessageTranslationEvent>(e);
		Assert.Equal("lobby:12", translation.ChannelId);
		Assert.Equal("41", translation.MessageId);
		Assert.Equal(300, translation.AuthorId);
		Assert.Equal("fr", translation.Language);
		Assert.Equal("[FR] Good game everyone", translation.Translation);
	}

	[Fact]
	public async Task NothingIsSentWithoutStaffInTheAudience()
	{
		List<(IReadOnlyList<long>, string, object?)> sent = [];
		await Translator(new FakeLibreTranslate(French), sent, staff: [7]).ProcessAsync(Line(ChatMessageKinds.Match), [300, 301]);
		Assert.Empty(sent);
	}

	[Fact]
	public async Task AMatchLineCarriesItsAuthorAndOriginalText()
	{
		List<(IReadOnlyList<long> To, string Method, object? Event)> sent = [];
		await Translator(new FakeLibreTranslate(French), sent, staff: [7]).ProcessAsync(Line(ChatMessageKinds.Match), [7]);

		MessageTranslationEvent translation = Assert.IsType<MessageTranslationEvent>(Assert.Single(sent).Event);
		Assert.Equal("match:9", translation.ChannelId);
		Assert.Equal("Bien joué tout le monde", translation.Content);
		Assert.Equal(300, translation.AuthorId);
	}

	[Fact]
	public void TheEventIsSnakeCaseOnTheWire()
	{
		string json = JsonSerializer.Serialize(new MessageTranslationEvent { ChannelId = "channel:5", MessageId = "41", AuthorId = 300, Content = "Hola", Language = "es", Translation = "Hello" }, RealtimeJson.Create());
		Assert.Equal("{\"channel_id\":\"channel:5\",\"message_id\":\"41\",\"author_id\":300,\"content\":\"Hola\",\"language\":\"es\",\"translation\":\"Hello\"}", json);
	}

	[Fact]
	public void TranslationIsOffWithoutAUrlAndRefusesARelativeOne()
	{
		Assert.Null(ChatTranslator.Load(new ConfigurationBuilder().Build()));
		IConfiguration relative = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Translation:url"] = "libretranslate" }).Build();
		Assert.Throws<InvalidOperationException>(() => ChatTranslator.Load(relative));

		IConfiguration set = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Translation:url"] = "http://libretranslate:5000" }).Build();
		Assert.Equal(new Uri("http://libretranslate:5000/"), ChatTranslator.Load(set)!.Url);
	}

	private sealed class FakeAzure(HttpStatusCode status, string answer) : HttpMessageHandler
	{
		public List<HttpRequestMessage> Requests { get; } = [];
		public List<JsonElement> Bodies { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request);
			Bodies.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone());
			return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
		}
	}

	private static ChatTranslator Azure(FakeAzure handler, string? region = "westeurope") =>
		new(new ChatTranslator.Settings(new Uri("https://api.cognitive.microsofttranslator.com/"), "azure-key", ChatTranslator.Azure, region), new HttpClient(handler), null, new ChatRepository(), _ => null!, () => [], TimeProvider.System);

	[Fact]
	public async Task AzureTranslatesInOneCallWithTheKeyAndRegionHeaders()
	{
		FakeAzure handler = new(HttpStatusCode.OK, "[{\"detectedLanguage\":{\"language\":\"fr\",\"score\":1.0},\"translations\":[{\"text\":\"Good game everyone\",\"to\":\"en\"}]}]");
		Assert.Equal(new ChatTranslator.TranslatedText("fr", "Good game everyone"), await Azure(handler).TranslateAsync("Bien joué tout le monde"));

		HttpRequestMessage request = Assert.Single(handler.Requests);
		Assert.Equal(HttpMethod.Post, request.Method);
		Assert.Equal("https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=en", request.RequestUri!.ToString());
		Assert.Equal("azure-key", request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single());
		Assert.Equal("westeurope", request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single());
		JsonElement item = Assert.Single(handler.Bodies[0].EnumerateArray());
		Assert.Equal("Bien joué tout le monde", item.GetProperty("Text").GetString());
	}

	[Fact]
	public async Task AzureSendsNoRegionHeaderForAGlobalResourceAndDropsEnglish()
	{
		FakeAzure handler = new(HttpStatusCode.OK, "[{\"detectedLanguage\":{\"language\":\"en\",\"score\":1.0},\"translations\":[{\"text\":\"gg everyone\",\"to\":\"en\"}]}]");
		Assert.Null(await Azure(handler, region: null).TranslateAsync("gg everyone"));
		Assert.False(handler.Requests[0].Headers.Contains("Ocp-Apim-Subscription-Region"));
	}

	[Fact]
	public async Task AnAzureErrorPausesTranslationAndAStaffRequestReportsIt()
	{
		FakeAzure handler = new(HttpStatusCode.Unauthorized, "{\"error\":{\"code\":401000,\"message\":\"bad key\"}}");
		ChatTranslator translator = Azure(handler);

		Assert.Null(await translator.TranslateAsync("Bonjour"));
		Assert.Null(await translator.TranslateAsync("Bonjour"));
		Assert.Single(handler.Requests);
		await Assert.ThrowsAsync<HttpRequestException>(() => translator.TranslateNowAsync("Bonjour"));
	}

	private static ChatTranslator.Settings? LoadTranslation(params (string Key, string Value)[] values) =>
		ChatTranslator.Load(new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => "Translation:" + v.Key, v => (string?)v.Value)).Build());

	[Fact]
	public void TheProviderIsChosenByConfig()
	{
		Assert.Equal(ChatTranslator.LibreTranslate, LoadTranslation(("url", "http://libretranslate:5000"))!.Provider);
		Assert.Equal(ChatTranslator.LibreTranslate, LoadTranslation(("provider", "libretranslate"), ("url", "http://libretranslate:5000"))!.Provider);

		// private text leaves the service only once an operator says so
		Assert.False(LoadTranslation(("url", "http://libretranslate:5000"))!.Private);
		Assert.True(LoadTranslation(("url", "http://libretranslate:5000"), ("private", "true"))!.Private);

		Assert.Null(LoadTranslation(("provider", "azure")));
		Assert.Equal(new ChatTranslator.Settings(new Uri("https://api.cognitive.microsofttranslator.com/"), "azure-key", ChatTranslator.Azure, "westeurope"),
			LoadTranslation(("provider", "Azure"), ("api_key", "azure-key"), ("region", "westeurope")));
		Assert.Equal(new Uri("https://example.cognitiveservices.azure.com/"),
			LoadTranslation(("provider", "azure"), ("api_key", "azure-key"), ("url", "https://example.cognitiveservices.azure.com"))!.Url);

		Assert.Throws<InvalidOperationException>(() => LoadTranslation(("provider", "deepl"), ("url", "http://deepl")));
	}

	[Fact]
	public void TheChatLogLineCarriesTheTranslation()
	{
		ChatMessage row = Line(ChatMessageKinds.Channel);
		row.Translation = "Good game everyone";
		PortalChatLogLine line = StaffChatLogs.LineOf(row, new Dictionary<long, (string, int)>());
		Assert.Equal("Bien joué tout le monde", line.Text);
		Assert.Equal("Good game everyone", line.Translation);

		Assert.Null(StaffChatLogs.LineOf(Line(ChatMessageKinds.Channel), new Dictionary<long, (string, int)>()).Translation);
	}

	[Fact]
	public void ReplayedLinesCarryTheirSavedTranslation()
	{
		ChatMessage translated = new ChatMessage { ID = 41, SenderID = 7, Content = "شو تقييم المحترف", Translation = "What is the pro rating" };
		ChatMessage english = new ChatMessage { ID = 42, SenderID = 8, Content = "gg" };

		MessageTranslationEvent only = Assert.Single(RealtimeHub.StoredTranslations("channel:3", new[] { translated, english }));
		Assert.Equal("channel:3", only.ChannelId);
		Assert.Equal("41", only.MessageId);
		Assert.Equal(7, only.AuthorId);
		Assert.Equal("شو تقييم المحترف", only.Content);
		Assert.Equal("What is the pro rating", only.Translation);
	}

	[Theory]
	[InlineData("gg wp")]
	[InlineData("gl hf!!")]
	[InlineData("lol")]
	[InlineData("no")]
	[InlineData("12345 ??? :)")]
	[InlineData("@Leo_Fan gg https://example.com/replay/41")]
	[InlineData("GLA rush lol")]
	[InlineData("я")]
	public async Task ALineOfSlangNamesLinksOrNumbersCostsNoCall(string text)
	{
		FakeLibreTranslate handler = new(French);
		Assert.False(ChatGlossary.WorthTranslating(text));
		Assert.Null(await Translator(handler).TranslateNowAsync(text));
		Assert.Empty(handler.Requests);
	}

	[Theory]
	[InlineData("Bonjour")]
	[InlineData("gg everyone")]
	[InlineData("да")]
	[InlineData("你好")]
	[InlineData("gg bien joué")]
	public void ALineWithWordsOutsideTheGlossaryIsWorthTranslating(string text)
	{
		Assert.True(ChatGlossary.WorthTranslating(text));
	}

	[Fact]
	public async Task GlossaryTermsMentionsAndLinksAreKeptOutOfDetectionAndProtectedInTheCall()
	{
		string sent = "";
		FakeLibreTranslate handler = new(path => path == "detect" ? "[{\"confidence\":92.0,\"language\":\"fr\"}]"
			: "{\"translatedText\":\"<span class=\\\"notranslate\\\" translate=\\\"no\\\">gg</span> <span class=\\\"notranslate\\\" translate=\\\"no\\\">@Leo</span>, the <span class=\\\"notranslate\\\" translate=\\\"no\\\">SCUD</span> was too strong &amp; fast\"}");
		ChatTranslator.TranslatedText? translated = await Translator(handler).TranslateNowAsync("gg @Leo, le SCUD était trop fort & rapide");

		Assert.Equal(new ChatTranslator.TranslatedText("fr", "gg @Leo, the SCUD was too strong & fast"), translated);
		Assert.Equal("le était trop fort rapide", handler.Requests[0].Body.GetProperty("q").GetString());
		JsonElement body = handler.Requests[1].Body;
		Assert.Equal("html", body.GetProperty("format").GetString());
		sent = body.GetProperty("q").GetString()!;
		Assert.Equal("<span class=\"notranslate\" translate=\"no\">gg</span> <span class=\"notranslate\" translate=\"no\">@Leo</span>, le <span class=\"notranslate\" translate=\"no\">SCUD</span> était trop fort &amp; rapide", sent);
	}

	[Fact]
	public async Task ALineWithoutGlossaryTermsStaysPlainText()
	{
		FakeLibreTranslate handler = new(French);
		await Translator(handler).TranslateNowAsync("Bien joué <3 tout le monde");
		Assert.Equal("text", handler.Requests[1].Body.GetProperty("format").GetString());
		Assert.Equal("Bien joué <3 tout le monde", handler.Requests[1].Body.GetProperty("q").GetString());
	}

	[Fact]
	public async Task AzureProtectsGlossaryTermsWithTheHtmlTextType()
	{
		FakeAzure handler = new(HttpStatusCode.OK, "[{\"detectedLanguage\":{\"language\":\"de\",\"score\":1.0},\"translations\":[{\"text\":\"The <span class=\\\"notranslate\\\" translate=\\\"no\\\">dozer</span> is dead\",\"to\":\"en\"}]}]");
		Assert.Equal(new ChatTranslator.TranslatedText("de", "The dozer is dead"), await Azure(handler).TranslateNowAsync("Der dozer ist tot"));
		Assert.Equal("https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=en&textType=html", handler.Requests[0].RequestUri!.ToString());
		Assert.Equal("Der <span class=\"notranslate\" translate=\"no\">dozer</span> ist tot", handler.Bodies[0][0].GetProperty("Text").GetString());
	}

	private sealed class Clock : TimeProvider
	{
		public DateTimeOffset Now = DateTimeOffset.UtcNow;

		public override DateTimeOffset GetUtcNow() => Now;
	}

	[Fact]
	public async Task ARepeatedLineIsAnsweredFromTheCacheUntilItExpires()
	{
		Clock time = new();
		FakeLibreTranslate handler = new(French);
		ChatTranslator translator = Translator(handler, time: time);

		Assert.Equal("Good game everyone", (await translator.TranslateAsync("Bien joué tout le monde"))?.Text);
		Assert.Equal("Good game everyone", (await translator.TranslateNowAsync("  bien JOUÉ   tout le monde "))?.Text);
		Assert.Equal(2, handler.Requests.Count);

		time.Now += ChatTranslator.CacheLifetime + TimeSpan.FromSeconds(1);
		Assert.Equal("Good game everyone", (await translator.TranslateAsync("Bien joué tout le monde"))?.Text);
		Assert.Equal(4, handler.Requests.Count);
	}

	[Fact]
	public async Task ADraftIsTranslatedHoweverShortAndRememberedByItsExactText()
	{
		FakeLibreTranslate handler = new(French);
		ChatTranslator translator = Translator(handler);
		Assert.NotNull(await translator.TranslateNowAsync("no", target: "es", draft: true));
		Assert.Equal(2, handler.Requests.Count);

		await translator.TranslateNowAsync("ouvre https://example.org/A", target: "es", draft: true);
		await translator.TranslateNowAsync("ouvre https://example.org/A", target: "es", draft: true);
		Assert.Equal(4, handler.Requests.Count);
		await translator.TranslateNowAsync("ouvre https://example.org/a", target: "es", draft: true);
		Assert.Equal(6, handler.Requests.Count);

		// names, links and game terms alone stay as they are
		Assert.Null(await translator.TranslateNowAsync("gg @Leo_Fan", target: "es", draft: true));
		Assert.Equal(6, handler.Requests.Count);
	}

	[Fact]
	public async Task AnEnglishLineIsRememberedAndAFailureIsNot()
	{
		FakeLibreTranslate english = new(_ => "[{\"confidence\":88.0,\"language\":\"en\"}]");
		ChatTranslator translator = Translator(english);
		Assert.Null(await translator.TranslateNowAsync("good game everyone"));
		Assert.Null(await translator.TranslateNowAsync("good game everyone"));
		Assert.Single(english.Requests);

		bool down = true;
		FakeLibreTranslate flaky = new(path => down ? throw new HttpRequestException("down") : French(path));
		translator = Translator(flaky);
		await Assert.ThrowsAsync<HttpRequestException>(() => translator.TranslateNowAsync("Bonjour"));
		down = false;
		Assert.Equal("Good game everyone", (await translator.TranslateNowAsync("Bonjour"))?.Text);
	}

	[Fact]
	public void TheStaffTextNamesTheLanguageAndFitsTheColumn()
	{
		Assert.Equal("[RU] Good game", ChatTranslator.Labelled(new ChatTranslator.TranslatedText("ru", "Good game")));
		Assert.Equal(Database.Chat.MaximumTranslationLength, ChatTranslator.Labelled(new ChatTranslator.TranslatedText("zh-Hans", new string('a', Database.Chat.MaximumTranslationLength))).Length);
	}
}
