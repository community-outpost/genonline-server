using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace GenOnlineService.Tests;

// The probe points the process-wide configuration at its own external leaderboard, so it runs alone
[Collection(AdminAreaCollection.Name)]
public class PlayerStatsReadTests
{
	// Answers every rating lookup with 1700 and counts them
	private sealed class ExternalLeaderboard : IDisposable
	{
		private readonly HttpListener m_listener = new();
		private int m_lookups;
		public int Lookups => Volatile.Read(ref m_lookups);
		public string Url { get; }

		public ExternalLeaderboard(long userID)
		{
			using (var port = new TcpListener(IPAddress.Loopback, 0))
			{
				port.Start();
				Url = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
			}
			m_listener.Prefixes.Add(Url);
			m_listener.Start();
			_ = Task.Run(() => Serve(userID));
		}

		private async Task Serve(long userID)
		{
			byte[] body = Encoding.UTF8.GetBytes($$$$"""{"data":{"{{{{userID}}}}":{"overall":{"rating":1700,"matches":20},"season":{"rating":1650,"matches":5} } } }""");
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
				Interlocked.Increment(ref m_lookups);
				await context.Response.OutputStream.WriteAsync(body);
				context.Response.Close();
			}
		}

		public void Dispose() => m_listener.Close();
	}

	private static async Task<IActionResult> Read(ProbeDatabase probe, long userID)
	{
		var http = new DefaultHttpContext();
		http.Request.QueryString = new QueryString("?game=zerohour");
		var controller = new PlayersController(ProbeServices.Cards, ProbeServices.PlayerReads(new ProbeFactory(probe)), null!, ProbeServices.Clients) { ControllerContext = new ControllerContext { HttpContext = http } };
		return await controller.GetStats(userID);
	}

	// Parallel reads that each saved the rating queued on its row until the service lost its database (2026-12-23)
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ReadingTheStatsOfAPlayerNeitherAsksTheExternalLeaderboardNorSavesTheRating(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		User user = await ProbeServices.UserRows.Create(db, "StatsPlayer");
		await ProbeServices.RatingRows.Save(db, user.ID, ClientGames.ZeroHour, new EloData(1600, 1550, 10));

		using var external = new ExternalLeaderboard(user.ID);
		IConfiguration? before = Program.g_Config;
		Program.g_Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["ExternalLeaderboards:GetUrl"] = external.Url + "{playerId}",
			["ExternalLeaderboards:GetToken"] = "test"
		}).Build();
		try
		{
			JsonResult answer = Assert.IsType<JsonResult>(await Read(probe, user.ID));
			Assert.Equal(1600, Assert.IsType<PlayerStatsResponse>(answer.Value).EloRating);
		}
		finally
		{
			Program.g_Config = before;
		}

		Assert.Equal(0, external.Lookups);
		Assert.Equal(1600, (await ProbeServices.RatingRows.GetBulk(db, [user.ID], ClientGames.ZeroHour))[user.ID].Rating);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheStatsOfAnUnknownPlayerAreNotFound(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		Assert.Equal(StatusCodes.Status404NotFound, Assert.IsType<JsonResult>(await Read(probe, 987654321)).StatusCode);
	}
}
