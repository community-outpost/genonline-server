/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using GenOnlineService.Identity;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace GenOnlineService.Tests;

internal sealed record RuleParts(GenOnlineService.Rules.RuleEngine Engine, GenOnlineService.Rules.RuleEvents Events, GenOnlineService.Rules.RuleService Service, GenOnlineService.Rules.RuleRunner Runner, GenOnlineService.Rules.RulePreview Preview, GenOnlineService.Rules.RuleSweeps Sweeps);

internal sealed class ProbeFactory : IDbContextFactory<AppDbContext>
{
	private readonly ProbeDatabase m_probe;

	public ProbeFactory(ProbeDatabase probe)
	{
		m_probe = probe;
	}

	public AppDbContext CreateDbContext() => m_probe.Open();
}

internal sealed record PageResponse(int Status, string Body, string? Location, List<string> SetCookies, string FrameOptions)
{
	public Microsoft.AspNetCore.Http.IHeaderDictionary? Headers { get; init; }

	// the body as sent, for a file
	public byte[] Raw { get; init; } = [];
}

internal sealed class AccountsBrowser
{
	private readonly RequestDelegate m_pipeline;
	private readonly IServiceProvider m_services;
	private readonly Dictionary<string, string> m_cookies = new();

	public AccountsBrowser(ProbeDatabase probe, Dictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
	{
		Dictionary<string, string?> values = new(settings) { ["Accounts:ephemeral_keys"] = "true", ["Core:enforce_https"] = "false" };
		IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		AccountsSettings accounts = AccountsSettings.Read(configuration);
		Settings = accounts;

		ServiceCollection services = new();
		services.AddLogging();
		var diagnostics = new System.Diagnostics.DiagnosticListener("PasswordPagesTests");
		services.AddSingleton(diagnostics);
		services.AddSingleton<System.Diagnostics.DiagnosticSource>(diagnostics);
		services.AddSingleton<IDbContextFactory<AppDbContext>>(new ProbeFactory(probe));
		services.AddSingleton(configuration);
		services.AddSingleton(ProbeServices.TokenCache);
		services.AddSingleton(ProbeServices.StaffRoleMap);
		services.AddIntegrations();
		services.AddAccountSupport();
		configure?.Invoke(services);
		services.AddSingleton(accounts);
		services.AddGenOnlineIdentity(accounts, development: true);
		services.AddRouting();
		services.AddSingleton(ProbeServices.Sessions);
		services.AddSingleton<PlayerPresence>();
		services.AddSingleton(ProbeServices.Queue);
		GenOnlineService.Settings.SettingWiring.AddSettings(services);
		services.AddControllers().AddApplicationPart(typeof(AccountsController).Assembly);
		m_services = services.BuildServiceProvider();

		var app = new ApplicationBuilder(m_services);
		app.UseRouting();
		app.UseAuthentication();
		app.UseEndpoints(endpoints => endpoints.MapControllers());
		m_pipeline = app.Build();
	}

	private AccountsBrowser(RequestDelegate pipeline, IServiceProvider services, AccountsSettings settings)
	{
		m_pipeline = pipeline;
		m_services = services;
		Settings = settings;
	}

	// Another browser on the same host: the same services (and in-memory limits), its own cookie jar (a copy of this
	// one's with keepCookies, as a second tab of the same browser)
	public AccountsBrowser Fork(bool keepCookies = false)
	{
		var fork = new AccountsBrowser(m_pipeline, m_services, Settings) { Host = Host, Ip = Ip };
		if (keepCookies)
		{
			foreach ((string name, string value) in m_cookies)
			{
				fork.m_cookies[name] = value;
			}
		}
		return fork;
	}

	public string Host { get; set; } = "accounts.test";

	public IPAddress? Ip { get; set; }

	public IServiceProvider Services => m_services;

	public AccountsSettings Settings { get; }

	public Task<PageResponse> Get(string pathAndQuery) => Send("GET", pathAndQuery, null);

	public Task<PageResponse> Post(string pathAndQuery, Dictionary<string, string> form) => Send("POST", pathAndQuery, form);

	private async Task<PageResponse> Send(string method, string pathAndQuery, Dictionary<string, string>? form)
	{
		using IServiceScope scope = m_services.CreateScope();
		var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
		scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
		context.Request.Method = method;
		context.Request.Scheme = "http";
		context.Request.Host = new HostString(Host);
		context.Connection.RemoteIpAddress = Ip;
		int query = pathAndQuery.IndexOf('?');
		context.Request.Path = query < 0 ? pathAndQuery : pathAndQuery.Substring(0, query);
		context.Request.QueryString = query < 0 ? QueryString.Empty : new QueryString(pathAndQuery.Substring(query));
		foreach ((string name, string value) in Headers)
		{
			context.Request.Headers[name] = value;
		}
		if (m_cookies.Count > 0)
		{
			context.Request.Headers.Cookie = String.Join("; ", m_cookies.Select(c => $"{c.Key}={c.Value}"));
		}
		if (form != null)
		{
			byte[] body = Encoding.UTF8.GetBytes(String.Join("&", form.Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}")));
			context.Request.ContentType = "application/x-www-form-urlencoded";
			context.Request.ContentLength = body.Length;
			context.Request.Body = new MemoryStream(body);
		}
		var responseBody = new MemoryStream();
		context.Response.Body = responseBody;

		await m_pipeline(context);

		List<string> setCookies = context.Response.Headers.SetCookie.Select(c => c!).ToList();
		foreach (string cookie in setCookies)
		{
			string pair = cookie.Split(';')[0];
			int equals = pair.IndexOf('=');
			string name = pair.Substring(0, equals);
			string value = pair.Substring(equals + 1);
			if (value.Length == 0 || cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
			{
				m_cookies.Remove(name);
			}
			else
			{
				m_cookies[name] = value;
			}
		}

		return new PageResponse(context.Response.StatusCode, Encoding.UTF8.GetString(responseBody.ToArray()), context.Response.Headers.Location.ToString() is { Length: > 0 } l ? l : null, setCookies, context.Response.Headers.XFrameOptions.ToString()) { Headers = context.Response.Headers };
	}

	public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

	public string? Cookie(string name) => m_cookies.TryGetValue(name, out string? value) ? value : null;

	public bool SignedIn => m_cookies.ContainsKey("go_session");

	public void SignOutLocally() => m_cookies.Remove("go_session");

	public void SetCookie(string name, string value) => m_cookies[name] = value;

	public static string Token(PageResponse page)
	{
		System.Text.RegularExpressions.Match match = Regex.Match(page.Body, "name=\"__go_consent_token\" value=\"([^\"]+)\"");
		Assert.True(match.Success, "the page has no antiforgery field: " + page.Body);
		return WebUtility.HtmlDecode(match.Groups[1].Value);
	}
}

// The services of a probe database for a test that calls them without a host
internal static class ProbeServices
{
	public static readonly StaffRoleMap StaffRoleMap = new();
	public static readonly ClanDirectory ClanTags = new();
	public static readonly UndercoverDirectory Undercover = new();
	public static readonly PlayerCards Cards = new(ClanTags, Undercover, StaffRoleMap);
	public static readonly SessionRegistry Sessions = new();
	public static readonly GameSessions GameSessions = new(null);
	public static readonly ClientRegistry Clients = new(null); // knows no client
	public static readonly AuditRepository Audit = new();
	public static readonly GenOnlineService.Rules.RuleRepository RuleRows = new();
	public static readonly GenOnlineService.Rules.RuleEvents RuleEvents = new(new GenOnlineService.Rules.RuleEngine(RuleRows)); // no rule is ever live
	public static readonly ApiTokenCache TokenCache = new(ProbeServices.StaffRoleMap, new TokenRepository(), new IntegrationRepository());
	public static readonly SanctionRepository SanctionRows = new(new SanctionEvidenceRepository());
	public static readonly GenOnlineService.Names.DisplayNameRepository NameRows = new();
	public static readonly SocialRepository SocialRows = new();
	public static readonly GenOnlineService.Realtime.SocialSets SocialSets = new(ProbeServices.Sessions, SocialRows, null);
	public static readonly GenOnlineService.Names.LiveNames LiveNames = new(ProbeServices.Sessions, NameRows);
	public static readonly GenOnlineService.Realtime.RealtimeControl Control = new(ProbeServices.Sessions);
	public static readonly PlayerPresence Online = new(ProbeServices.Sessions);
	public static readonly GenOnlineService.Realtime.RealtimePresence Presence = new(ProbeServices.Sessions, SocialSets);
	public static readonly GenOnlineService.Realtime.RoomMembers RoomMembers = new(ProbeServices.Cards, ProbeServices.Sessions, Presence);
	public static readonly GenOnlineService.Realtime.RealtimeNameNotices NameNotices = new(ProbeServices.Cards, ProbeServices.Sessions, SocialSets);
	public static readonly GenOnlineService.Realtime.RealtimeBroadcastNotices Broadcasts = new(ProbeServices.Sessions, RoomMembers);
	public static readonly GenOnlineService.Realtime.RealtimeLobbyClients LobbyClients = new(ProbeServices.Sessions, RoomMembers, Presence);

	internal static Lobby LobbyOf(GenOnlineService.Failover.LobbyLive live, LobbyRecords? records = null) => Lobby.FromLive(live, ProbeServices.Sessions, LobbyClients, records ?? NoRecords);
	public static readonly UserRepository UserRows = new(NameRows, SanctionRows);
	public static readonly AccessControl Access = new(new SessionRevocation(null, GameSessions, Control, Clients), GameSessions, UserRows, Sessions);
	public static readonly DeviceRepository DeviceRows = new(new AntiCheatRepository(ProbeServices.RuleEvents));

	public static GenOnlineService.Rest.ChatLogService ChatLogs(ProbeDatabase probe, ChatTranslator? translator = null, LobbyManager? lobbies = null) => ChatLogs(new ProbeFactory(probe), translator, lobbies);

	public static GenOnlineService.Rest.ChatLogService ChatLogs(Microsoft.EntityFrameworkCore.IDbContextFactory<AppDbContext> factory, ChatTranslator? translator = null, LobbyManager? lobbies = null) =>
		new(factory, Audit, LiveNames, new ChatLogRepository(), new ChatRepository(), new ReportRepository(), new GenOnlineService.Rooms.RoomRepository(), new MatchRepository(), new ChatTranslation(translator), lobbies);

	public static GenOnlineService.Rest.StaffWebChatService WebChat(ProbeDatabase probe, LobbyManager? lobbies = null, GenOnlineService.Rooms.RoomService? rooms = null, ChatTranslator? translator = null, GenOnlineService.Rest.ChatLogService? logs = null) =>
		WebChat(new ProbeFactory(probe), lobbies, rooms, translator, logs);

	public static GenOnlineService.Rest.StaffWebChatService WebChat(Microsoft.EntityFrameworkCore.IDbContextFactory<AppDbContext> factory, LobbyManager? lobbies = null, GenOnlineService.Rooms.RoomService? rooms = null, ChatTranslator? translator = null, GenOnlineService.Rest.ChatLogService? logs = null)
	{
		rooms ??= new(factory, StaffRoleMap, Audit, new GenOnlineService.Rooms.RoomRepository(), new ChatRepository(), new GenOnlineService.Realtime.RealtimeMessageNotices(), Broadcasts, Online, Signals);
		return new(factory, ProbeServices.Cards, StaffRoleMap, Audit, LiveNames, new ChatRepository(), new ChatLogRepository(), new SocialRepository(), new GroupRepository(), rooms, logs ?? ChatLogs(factory, translator, lobbies), Sending(factory, rooms, translator), ProbeServices.Sessions, new GenOnlineService.Realtime.RealtimeMessageNotices(), SanctionRows, TextRules(factory), lobbies);
	}

	public static GenOnlineService.TextRules.TextRuleService TextRules(Microsoft.EntityFrameworkCore.IDbContextFactory<AppDbContext> factory) => new(factory, new GenOnlineService.TextRules.TextRuleRepository(Audit), Broadcasts, new GenOnlineService.Rules.RuleTextEvents(RuleEvents));

	public static GenOnlineService.Realtime.ChatSending Sending(Microsoft.EntityFrameworkCore.IDbContextFactory<AppDbContext> factory, GenOnlineService.Rooms.RoomService rooms, ChatTranslator? translator = null)
	{
		return new GenOnlineService.Realtime.ChatSending(factory, ProbeServices.Cards, ProbeServices.StaffRoleMap, Audit, LiveNames, new ChatRepository(), new SocialRepository(), new GroupRepository(), rooms, TextRules(factory),
			new ChatTranslation(translator), new GenOnlineService.Realtime.RealtimeChatDelivery(ProbeServices.Sessions, SocialSets, Presence, Microsoft.Extensions.Logging.Abstractions.NullLogger<GenOnlineService.Realtime.RealtimeChatDelivery>.Instance), SanctionRows, UserRows);
	}

	public static SanctionService Sanctions(IDbContextFactory<AppDbContext> factory, AccessControl? access = null) =>
		new(factory, ProbeServices.Cards, ProbeServices.StaffRoleMap, Audit, LiveNames, SanctionRows, new OffenceRepository(), UserRows, new InspectionRepository(), new GenOnlineService.Rooms.RoomRepository(), access ?? Access, new GenOnlineService.Realtime.RealtimeSanctionNotices(factory, ProbeServices.Sessions, Control, LiveNames), RoleRows, DeviceRows);

	public static GenOnlineService.Rest.StaffLookupService StaffLookup(IDbContextFactory<AppDbContext> factory, SessionRegistry? registry = null) =>
		new(factory, new StaffPlayerRepository(ProbeServices.StaffRoleMap), new StaffMatchRepository(new GenOnlineService.Names.DisplayNameRepository()), new PlayerPresence(registry ?? ProbeServices.Sessions));

	public static GenOnlineService.Rest.StaffPlayerService StaffPlayers(IDbContextFactory<AppDbContext> factory, SessionRegistry? registry = null) =>
		new(factory, ProbeServices.Cards, ProbeServices.StaffRoleMap, Audit, new StaffPlayerRepository(ProbeServices.StaffRoleMap), new InspectionRepository(), Sanctions(factory), SanctionRows, new OffenceRepository(), UserRows, new GenOnlineService.Names.DisplayNameRepository(),
			new GameSessions(null), registry ?? ProbeServices.Sessions, new PlayerPresence(registry ?? ProbeServices.Sessions), RatingRows, new DiscordLinkRepository(), RoleRows);

	public static GenOnlineService.Rest.StaffInvestigationService Investigation(IDbContextFactory<AppDbContext> factory) =>
		new(factory, Audit, new IdentifierRepository(), new InspectionRepository(), SanctionRows, new PlayerPresence(ProbeServices.Sessions));

	public static OffenceService Offences(IDbContextFactory<AppDbContext> factory) => new(factory, Audit, new OffenceRepository(), UserRows);

	public static EvasionCheck Evasion(IDbContextFactory<AppDbContext> factory) => new(factory, Sanctions(factory), SanctionRows, CaseRows, UserRows, DeviceRows);

	public static readonly CaseMediaRepository CaseMediaRows = new(new AntiCheatRepository(ProbeServices.RuleEvents));
	public static readonly CaseRepository CaseRows = new(CaseMediaRows, new AntiCheatRepository(ProbeServices.RuleEvents));
	public static readonly ReporterRepository ReporterRows = new();

	public static GenOnlineService.Rest.CaseService Cases(IDbContextFactory<AppDbContext> factory) =>
		new(factory, ProbeServices.Cards, Audit, CaseRows, CaseMediaRows, ReporterRows, SanctionRows, Sanctions(factory), UserRows, new GenOnlineService.Names.DisplayNameRepository(), new ChatLogRepository(),
			new GenOnlineService.Realtime.RealtimeCaseNotices(), AppealRows, new AntiCheatRepository(ProbeServices.RuleEvents), new MatchRepository(), RuleRows);

	public static readonly AppealRepository AppealRows = new();

	public static GenOnlineService.Rest.StaffOverviewService Overview(ProbeDatabase probe) =>
		new(new ProbeFactory(probe), ProbeServices.Cards, ProbeServices.StaffRoleMap, Cases(new ProbeFactory(probe)), CaseRows, AppealRows, SanctionRows, new StaffNoticeRepository(), new GenOnlineService.Names.DisplayNameRepository(), WebChat(probe), new MatchRepository());

	public static GenOnlineService.Rest.AppealService Appeals(IDbContextFactory<AppDbContext> factory) =>
		new(factory, ProbeServices.Cards, LiveNames, AppealRows, SanctionRows, CaseRows, Sanctions(factory), ProbeServices.Access);

	public static readonly PublicPlayerRepository PublicPlayers = new();
	public static readonly LeaderboardRepository LeaderboardRows = new();
	public static readonly RatingRepository RatingRows = new();
	public static readonly PlayerStatsRepository StatRows = new(RatingRows);
	public static readonly PlayerRatingService Ratings = new(RatingRows, StatRows);

	public static PlayerReadService PlayerReads(IDbContextFactory<AppDbContext> factory) => new(factory, PublicPlayers, RatingRows, StatRows);

	public static readonly FactionStatsRepository FactionRows = new();
	public static readonly StatsHistoryRepository HistoryRows = new(FactionRows);

	public static GlobalStatsService GlobalStats(IDbContextFactory<AppDbContext> factory, Microsoft.Extensions.Caching.Memory.IMemoryCache? cache = null) =>
		new(factory, FactionRows, HistoryRows, new ActivityRecorder(HistoryRows), cache ?? new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), Microsoft.Extensions.Logging.Abstractions.NullLogger<GlobalStatsService>.Instance);

	public static readonly MatchResultService Results = new MatchResultService(new MatchRepository(), new MatchPublicationRepository(), StatRows, RatingRows, LeaderboardRows);

	public static MatchReadService MatchReads(IDbContextFactory<AppDbContext> factory) =>
		new(factory, Audit, new MatchRepository(), UserRows, new GenOnlineService.Names.DisplayNameRepository(), new AntiCheatRepository(ProbeServices.RuleEvents), new InspectionRepository(), new StaffMatchRepository(new GenOnlineService.Names.DisplayNameRepository()));

	// The rules on their own live set, so a test that makes one live reaches no other test
	public static RuleParts Rules(IDbContextFactory<AppDbContext> factory, int breaker = 20)
	{
		var engine = new GenOnlineService.Rules.RuleEngine(RuleRows);
		var events = new GenOnlineService.Rules.RuleEvents(engine);
		var board = new GenOnlineService.Rules.RuleSweepBoard();
		var sources = new GenOnlineService.Rules.RuleFactSources(null!, null!);
		var service = new GenOnlineService.Rules.RuleService(factory, Audit, Signals, RuleRows, board);
		var runner = new GenOnlineService.Rules.RuleRunner(factory, events, engine, RuleRows, service, sources, Sanctions(factory), SanctionRows, RoleRows, new GenOnlineService.Rules.RuleLimits(TimeSpan.FromMinutes(10), breaker));
		return new RuleParts(engine, events, service, runner, new GenOnlineService.Rules.RulePreview(factory, RuleRows, sources), new GenOnlineService.Rules.RuleSweeps(factory, Audit, RuleRows, board, runner) { Serving = () => true });
	}

	public static readonly FeedbackRepository FeedbackRows = new();
	public static readonly FeedbackRateLimiter FeedbackLimiter = new();

	public static FeedbackService Feedback(IDbContextFactory<AppDbContext> factory) => new(factory, ProbeServices.Cards, LiveNames, FeedbackRows, FeedbackLimiter);

	public static GenOnlineService.Rest.CaseMediaService CaseMedia(IDbContextFactory<AppDbContext> factory) =>
		new(factory, ProbeServices.Cards, Audit, CaseMediaRows, CaseRows, SanctionRows, UserRows, new GenOnlineService.Names.DisplayNameRepository());

	// The records of lobbies that write nothing
	public static readonly LobbyRecords NoRecords = new(null!, StaffRoleMap, Cards, new MatchRepository(), new AntiCheatRepository(ProbeServices.RuleEvents), UserRows, NameRows, SocialRows, SocialSets, null!, new GenOnlineService.Service.MatchFileService(null!, new MatchRepository(), new MatchFileRepository()), Access, () => [], Clients);

	public static readonly GenOnlineService.Catalog.CatalogSignals Signals = new(null!);

	public static readonly GenOnlineService.Settings.ApplicationSettingRepository SettingRows = new();

	public static GenOnlineService.Settings.MotdImageService MotdImages(IDbContextFactory<AppDbContext> factory) => new(factory, SettingRows);
	public static readonly GenOnlineService.Playlists.PlaylistCatalog Playlists = new(new GenOnlineService.Playlists.PlaylistRepository());

	// A queue that forms no match, so it needs no database
	public static MatchmakingQueue NewQueue() => new(LobbyClients, null!, StaffRoleMap, new LeaderboardRepository(), SocialSets, Playlists);
	public static readonly MatchmakingQueue Queue = NewQueue();

	public static readonly RoleRepository RoleRows = new(ProbeServices.StaffRoleMap);
	public static readonly GroupRepository GroupRows = new();
	public static readonly GenOnlineService.Realtime.StaffGroupLinks GroupLinks = new();
	public static readonly StaffRoleReload Roles = new(ProbeServices.StaffRoleMap, RoleRows,
		new GenOnlineService.Realtime.RealtimeRoleNotices(ProbeServices.Cards, ProbeServices.Sessions, LiveNames, GroupRows, GroupLinks, Microsoft.Extensions.Logging.Abstractions.NullLogger<GenOnlineService.Realtime.RealtimeRoleNotices>.Instance),
		Microsoft.Extensions.Logging.Abstractions.NullLogger<StaffRoleReload>.Instance);
	public static readonly GroupChanges GroupChanges = new(GroupRows);

	public static readonly AccountDataDeletion DataDeletion = new(new ChatRepository(), new ReportRepository(), FeedbackRows, GroupRows, GroupChanges, new MatchEventRepository(), new ConnectionReportRepository(Audit));

	public static (ClanService Clans, GroupService Groups, StaffGroupService StaffGroups) GroupServices(IDbContextFactory<AppDbContext> factory)
	{
		var rows = new GroupRepository();
		var social = new SocialRepository();
		var names = new GenOnlineService.Names.DisplayNameRepository();
		GenOnlineService.TextRules.TextRuleService textRules = TextRules(factory);
		var locks = new GroupLocks();
		var notices = new GenOnlineService.Realtime.RealtimeGroupNotices(ProbeServices.ClanTags, ProbeServices.Cards, GroupLinks, NameNotices);
		var clans = new ClanService(factory, ProbeServices.StaffRoleMap, Audit, LiveNames, rows, GroupChanges, UserRows, names, social, textRules, locks, notices, SanctionRows);
		var staffGroups = new StaffGroupService(factory, ProbeServices.StaffRoleMap, Audit, LiveNames, rows, GroupChanges, names, locks, notices);
		return (clans, new GroupService(factory, ProbeServices.StaffRoleMap, Audit, LiveNames, rows, GroupChanges, social, textRules, clans, staffGroups, locks, notices), staffGroups);
	}

	public static TokenService Tokens(ProbeDatabase probe) => new TokenService(new ProbeFactory(probe), ProbeServices.StaffRoleMap, Audit, new TokenRepository(), new IntegrationRepository(), RoleRows, TokenCache);

	public static AccountSupportService AccountSupport(ProbeDatabase probe) => new AccountSupportService(new ProbeFactory(probe), ProbeServices.ClanTags, ProbeServices.Undercover, Audit, UserRows, new GenOnlineService.Names.DisplayNameRepository(), Tokens(probe), TokenCache, new SessionRevocation(null, ProbeServices.GameSessions, ProbeServices.Control, Clients), ProbeServices.Access, CaseMediaRows, DataDeletion, new MatchRepository(), Roles, DeviceRows);
}
