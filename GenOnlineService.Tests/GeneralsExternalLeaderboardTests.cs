using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Database;
using GenOnlineService.Failover;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GenOnlineService.Tests;

// The tests replace the process-wide configuration, so they run alone
[Collection(AdminAreaCollection.Name)]
public class GeneralsExternalLeaderboardTests
{
	// Stands in for the external leaderboard: league 1 rates 1700, league 12 rates 1300, and an ingest answers with league 1
	private sealed class StandIn : IDisposable
	{
		private readonly HttpListener m_listener = new();
		public ConcurrentQueue<string> Posts { get; } = new();
		public ConcurrentQueue<string> Lookups { get; } = new();
		public bool LookupsFail { get; set; }
		public string Url { get; }

		public StandIn()
		{
			using (var port = new TcpListener(IPAddress.Loopback, 0))
			{
				port.Start();
				Url = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
			}
			m_listener.Prefixes.Add(Url);
			m_listener.Start();
			_ = Task.Run(Serve);
		}

		private static string RatingOf(string player, int rating) =>
			$$$"""  "{{{player}}}":{"overall":{"rating":{{{rating}}},"matches":20},"season":{"rating":{{{rating - 50}}},"matches":5}}  """;

		private async Task Serve()
		{
			while (m_listener.IsListening)
			{
				HttpListenerContext context;
				try
				{
					context = await m_listener.GetContextAsync();
				}
				catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
				{
					return;
				}

				string ratings;
				if (context.Request.HttpMethod == "POST")
				{
					using var reader = new StreamReader(context.Request.InputStream);
					Posts.Enqueue(await reader.ReadToEndAsync());
					ratings = RatingOf("10", 1700) + "," + RatingOf("11", 1700);
				}
				else
				{
					Lookups.Enqueue(context.Request.Url!.PathAndQuery);
					context.Response.StatusCode = LookupsFail ? 500 : 200;
					ratings = RatingOf(context.Request.Url.Segments[^1], context.Request.QueryString["league_id"] == "12" ? 1300 : 1700);
				}
				await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("{\"data\":{" + ratings + "}}"));
				context.Response.Close();
			}
		}

		public void Dispose() => m_listener.Close();
	}

	private sealed class Settings : IDisposable
	{
		private readonly IConfiguration? m_before = Program.g_Config;

		public Settings(StandIn standIn, bool generals)
		{
			var values = new Dictionary<string, string?>
			{
				["ExternalLeaderboards:PostUrl"] = standIn.Url + "ingest",
				["ExternalLeaderboards:PostToken"] = "test",
				["ExternalLeaderboards:GetUrl"] = standIn.Url + "players/{playerId}?league_id=1",
				["ExternalLeaderboards:GetToken"] = "test"
			};
			if (generals)
			{
				values["ExternalLeaderboards:GetUrls:generals"] = standIn.Url + "players/{playerId}?league_id=12";
			}
			Program.g_Config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		}

		public void Dispose() => Program.g_Config = m_before;
	}

	private const long Winner = 10;
	private const long Loser = 11;

	private static async Task Seed(ProbeDatabase probe, string game = ClientGames.Generals)
	{
		await using AppDbContext db = probe.Open();
		foreach (long id in new[] { Winner, Loser })
		{
			db.Users.Add(new User { ID = id, Username = "player" + id, UsernameNormalized = "player" + id, NameTag = (int)id, CreatedAt = MatchSeed.Origin, UpdatedAt = MatchSeed.Origin });
		}
		var match = new Match { Id = 1, Name = "m", MapName = "map", RosterType = "1v1", TrackStats = true, LobbyType = ELobbyType.QuickMatch, StartedAt = MatchSeed.Origin, Game = game };
		match.Players.Add(Player(0, Winner, MatchResults.Win));
		match.Players.Add(Player(1, Loser, MatchResults.Loss));
		db.Matches.Add(match);
		await db.SaveChangesAsync();
		foreach (long id in new[] { Winner, Loser })
		{
			await ProbeServices.RatingRows.Save(db, id, ClientGames.Generals, new EloData(1500, 1500, 4));
			await ProbeServices.LeaderboardRows.CreateUserEntriesIfNotExists(db, ClientGames.Generals, id);
		}
	}

	private static MatchPlayer Player(short slot, long user, string result) =>
		new MatchPlayer { Slot = slot, UserId = user, Side = 2, Result = result, Details = MatchHistory.WriteDetails(new MatchPlayerDetails { duration = 3600 }) };

	private static async Task Finish(ProbeDatabase probe, string game = ClientGames.Generals)
	{
		Lobby lobby = ProbeServices.LobbyOf(new LobbyLive
		{
			Id = 10,
			Owner = Winner,
			Name = "lobby",
			Build = new LiveBuild { Game = game },
			CreatedAt = DateTime.UtcNow,
			Type = (int)ELobbyType.QuickMatch,
			State = (int)ELobbyState.INGAME,
			MatchId = 1,
			Slots = Enumerable.Range(0, Lobby.DefaultSlotCount).Select(index => new LobbyMemberLive { SlotIndex = index, SlotState = (int)EPlayerType.SLOT_OPEN, UserId = -1 }).ToList()
		});
		await using AppDbContext db = probe.Open();
		await ProbeServices.Results.FinishAsync(db, lobby);
	}

	private static Task<int> Publish(ProbeDatabase probe) =>
		new ExternalLeaderboardPublicationWorker(new ProbeFactory(probe), NullLogger<ExternalLeaderboardPublicationWorker>.Instance, null!, new MatchRepository(), new MatchPublicationRepository(), ProbeServices.RatingRows, ProbeServices.Ratings, new GenOnlineService.Names.DisplayNameRepository()).PublishPendingMatches(CancellationToken.None);

	private static async Task<EloData?> Stored(ProbeDatabase probe, long user, string game = ClientGames.Generals)
	{
		await using AppDbContext db = probe.Open();
		return (await ProbeServices.RatingRows.GetBulk(db, [user], game)).GetValueOrDefault(user);
	}

	private static async Task<int[]> Wins(ProbeDatabase probe, long user)
	{
		await using AppDbContext db = probe.Open();
		return await db.LeaderboardEntries.Where(e => e.UserId == user && e.Game == ClientGames.Generals).Select(e => e.Wins).ToArrayAsync();
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFinishedGeneralsMatchIsSentAndItsPlayersTakeTheGeneralsLeagueRating(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Seed(probe);
		using var standIn = new StandIn();
		using var settings = new Settings(standIn, generals: true);

		await Finish(probe);
		// The leaderboard rates the match, so the service does not rate it too; its own period standings go on
		Assert.Equal((1500, 4), ((await Stored(probe, Winner))!.Rating, (await Stored(probe, Winner))!.NumMatches));
		Assert.Equal(new[] { 1, 1, 1 }, await Wins(probe, Winner));

		Assert.Equal(1, await Publish(probe));
		Assert.Equal("generals", JsonDocument.Parse(Assert.Single(standIn.Posts)).RootElement.GetProperty("game").GetString());
		Assert.Equal(["/players/10?league_id=12", "/players/11?league_id=12"], standIn.Lookups.Order().ToArray());
		foreach (long user in new[] { Winner, Loser })
		{
			EloData? rating = await Stored(probe, user);
			Assert.Equal((1300, 1250, 20), (rating!.Rating, rating.MonthlyRating, rating.NumMatches));
			// The ingest answer does not say its league, so it never reaches the Zero Hour rating
			Assert.Null(await Stored(probe, user, ClientGames.ZeroHour));
		}
		Assert.Equal(0, await Publish(probe));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AFailedLookupKeepsTheStoredGeneralsRatingAndDoesNotSendTheMatchAgain(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Seed(probe);
		using var standIn = new StandIn { LookupsFail = true };
		using var settings = new Settings(standIn, generals: true);

		await Finish(probe);
		await Publish(probe);
		Assert.Equal(0, await Publish(probe));

		Assert.Single(standIn.Posts);
		Assert.Equal(1500, (await Stored(probe, Winner))!.Rating);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WithoutTheGeneralsAddressAGeneralsMatchIsRatedHereAndNotSent(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Seed(probe);
		using var standIn = new StandIn();
		using var settings = new Settings(standIn, generals: false);

		await Finish(probe);
		Assert.Equal(0, await Publish(probe));
		await using (AppDbContext db = probe.Open())
		{
			await ProbeServices.Ratings.LoadForSession(db, Winner, ClientGames.Generals);
		}

		Assert.Empty(standIn.Posts);
		Assert.Equal(["/players/10?league_id=1"], standIn.Lookups.ToArray());
		Assert.True((await Stored(probe, Winner))!.Rating > 1500);
		Assert.Equal(5, (await Stored(probe, Winner))!.NumMatches);
		Assert.Equal(new[] { 1, 1, 1 }, await Wins(probe, Winner));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyAGeneralsClientRefreshesTheGeneralsRatingAtSignIn(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Seed(probe);
		using var standIn = new StandIn();
		using var settings = new Settings(standIn, generals: true);
		await using AppDbContext db = probe.Open();

		Assert.Equal(1700, (await ProbeServices.Ratings.LoadForSession(db, Winner, ClientGames.ZeroHour)).EloRating);
		Assert.Equal(1500, (await Stored(probe, Winner))!.Rating);

		// The session keeps the Zero Hour rating
		Assert.Equal(1700, (await ProbeServices.Ratings.LoadForSession(db, Winner, ClientGames.Generals)).EloRating);
		Assert.Equal(1300, (await Stored(probe, Winner))!.Rating);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AZeroHourMatchIsStillSentWithoutALookup(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await Seed(probe, ClientGames.ZeroHour);
		using var standIn = new StandIn();
		using var settings = new Settings(standIn, generals: true);

		await Finish(probe, ClientGames.ZeroHour);
		await Publish(probe);

		Assert.Equal("zerohour", JsonDocument.Parse(Assert.Single(standIn.Posts)).RootElement.GetProperty("game").GetString());
		Assert.Empty(standIn.Lookups);
		Assert.Equal(1700, (await Stored(probe, Winner, ClientGames.ZeroHour))!.Rating);
		Assert.Equal(1500, (await Stored(probe, Winner))!.Rating);
	}
}
