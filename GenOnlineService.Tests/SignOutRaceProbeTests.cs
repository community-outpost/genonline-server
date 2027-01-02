using System.IO.Pipelines;
using System.Security.Claims;
using System.Text;
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OpenIddict.Abstractions;

using Xunit;

namespace GenOnlineService.Tests;

// A sign-out that runs after a connection was admitted and before its session exists finds nothing to close,
// so the connection has to notice on its own that its sign-in ended
[Collection(AdminAreaCollection.Name)]
public sealed class SignOutRaceProbeTests : IDisposable
{
	private const string ClientID = "race_test";

	private readonly IConfiguration? m_previousConfig = Program.g_Config;

	// A release build reads the TURN settings when a session ends. They are process-wide, so this class runs alone
	public SignOutRaceProbeTests()
	{
		Program.g_Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			["TURN:key"] = "test", ["TURN:token"] = "test"
		}).Build();
	}

	public void Dispose() => Program.g_Config = m_previousConfig;

	private sealed class Caller(string connectionID, ClaimsPrincipal user) : HubCallerContext
	{
		public override string ConnectionId => connectionID;
		public override string? UserIdentifier => null;
		public override ClaimsPrincipal? User => user;
		public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
		public override IFeatureCollection Features { get; } = new FeatureCollection();
		public override CancellationToken ConnectionAborted => CancellationToken.None;
		public override void Abort() { }
	}

	private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;

	// Runs the hook before the hub gets its nth database context
	private sealed class HookedFactory(ProbeDatabase probe, int nth, Func<Task> hook) : IDbContextFactory<AppDbContext>
	{
		private int m_opened;
		public AppDbContext CreateDbContext() => probe.Open();

		public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
		{
			if (++m_opened == nth)
			{
				await hook();
			}
			return probe.Open();
		}
	}

	public static IEnumerable<object[]> Cases() =>
		from provider in ProbeDatabase.Providers()
		from type in new[] { EUserSessionType.GameClient, EUserSessionType.ChatClient }
		from here in new[] { true, false }
		select new object[] { provider[0], type, here };

	[ProbeTheory]
	[MemberData(nameof(Cases))]
	public async Task AConnectionWhoseSignInEndedWhileItOpenedIsClosedAndLeavesNoSession(string provider, EUserSessionType type, bool signedOutOnThisCopy)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		var player = new User { Username = "Racer", UsernameNormalized = "racer", NameTag = 1 };
		db.Users.Add(player);
		db.Clients.Add(new Client { ClientID = ClientID, Kind = ClientKinds.Game, Game = ClientGames.ZeroHour, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
		await db.SaveChangesAsync();

		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IDbContextFactory<AppDbContext>>(new ProbeFactory(probe));
		services.AddSingleton<SessionRegistry>();
		services.AddOpenIddictCore();
		await using ServiceProvider provided = services.BuildServiceProvider();
		var sessions = provided.GetRequiredService<SessionRegistry>();
		var gameSessions = provided.GetRequiredService<GameSessions>();
		var clients = provided.GetRequiredService<ClientRegistry>();
		await clients.Reload(db);
		LobbyManager lobbies = Lobbies(probe, sessions, clients);
		sessions.Lobbies = lobbies;

		string authorizationID;
		await using (AsyncServiceScope scope = provided.CreateAsyncScope())
		{
			var signIns = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
			object signIn = await signIns.CreateAsync(new OpenIddictAuthorizationDescriptor
			{
				Subject = player.ID.ToString(),
				Status = OpenIddictConstants.Statuses.Valid,
				Type = OpenIddictConstants.AuthorizationTypes.Permanent
			});
			authorizationID = (await signIns.GetIdAsync(signIn))!;
		}
		await gameSessions.RegisterAsync(db, player.ID, type, new GameSessionRegistration(authorizationID, ClientID, ClientGames.ZeroHour, DateTime.UtcNow, null, null, 0));

		bool signedOut = false;
		async Task SignOut()
		{
			Assert.Null(sessions.GetSessionFromUser(player.ID, type));
			if (signedOutOnThisCopy)
			{
				await using AsyncServiceScope scope = provided.CreateAsyncScope();
				var signIns = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
				Assert.True(await signIns.TryRevokeAsync((await signIns.FindByIdAsync(authorizationID))!));
			}
			else
			{
				// another copy revoked it, this one only finds out from the database
				await using AppDbContext other = probe.Open();
				Assert.Equal(1, await SignInRevocation.RevokeStored(other, player.ID));
			}
			signedOut = true;
		}

		var output = new Pipe();
		var transport = new HubConnectionContext(
			new DefaultConnectionContext($"race-{Guid.NewGuid():N}", new Duplex(new Pipe().Reader, output.Writer), new Duplex(output.Reader, new Pipe().Writer)),
			new HubConnectionContextOptions { KeepAliveInterval = TimeSpan.FromMinutes(1) }, NullLoggerFactory.Instance) { Protocol = new JsonHubProtocol() };
		using var lifetime = new RealtimeLifetimeManager(new DefaultHubLifetimeManager<RealtimeHub>(NullLogger<DefaultHubLifetimeManager<RealtimeHub>>.Instance));
		await lifetime.OnConnectedAsync(transport);

		await using AsyncServiceScope hubScope = provided.CreateAsyncScope();
		// a game client's registration takes the first context, the session takes the next one
		var factory = new HookedFactory(probe, type == EUserSessionType.GameClient ? 2 : 1, SignOut);
		using RealtimeHub hub = Hub(factory, lobbies, hubScope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>(), sessions, gameSessions, provided.GetRequiredService<SignInRevocation>(), clients);
		hub.Context = new Caller(transport.ConnectionId, new ClaimsPrincipal(new ClaimsIdentity(
		[
			new Claim(ClaimTypes.NameIdentifier, player.ID.ToString()),
			new Claim(ClaimTypes.Role, type.ToString()),
			new Claim(SessionTokenHandler.SessionTypeClaim, ((int)type).ToString()),
			new Claim(SessionTokenHandler.ClientIDClaim, ClientID),
			new Claim(SessionTokenHandler.AuthorizationIDClaim, authorizationID)
		], SessionTokenHandler.AuthenticationType)));

		Exception? failure = await Record.ExceptionAsync(hub.OnConnectedAsync);
		await lifetime.OnDisconnectedAsync(transport);

		Assert.True(signedOut);
		Assert.Null(sessions.GetSessionFromUser(player.ID, type));
		Assert.Null(failure);
		await output.Writer.CompleteAsync();
		string sent = Encoding.UTF8.GetString((await output.Reader.ReadAtLeastAsync(int.MaxValue)).Buffer);
		Assert.Contains(CloseCodes.AuthRevoked, sent);
		Assert.DoesNotContain("allowReconnect\":true", sent);
		Assert.DoesNotContain(nameof(IRealtimeClient.Ready), sent);
	}

	private static LobbyManager Lobbies(ProbeDatabase probe, SessionRegistry sessions, ClientRegistry clients)
	{
		var factory = new ProbeFactory(probe);
		var sets = new SocialSets(sessions, ProbeServices.SocialRows, factory);
		var presence = new RealtimePresence(sessions, sets);
		var records = new LobbyRecords(factory, ProbeServices.StaffRoleMap, ProbeServices.Cards, new MatchRepository(), new AntiCheatRepository(ProbeServices.RuleEvents), ProbeServices.UserRows, ProbeServices.NameRows, ProbeServices.SocialRows, sets, null!, null!, ProbeServices.Access, () => [], clients);
		return new LobbyManager(records, factory, new LobbyMembershipConnections(sessions), null!, NullLogger<LobbyManager>.Instance, sessions, ProbeServices.NewQueue(), null!, ProbeServices.Ratings, new RealtimeLobbyClients(sessions, new RoomMembers(ProbeServices.Cards, sessions, presence), presence), null!);
	}

	// Only what the connect path up to the sign-in check uses; a connection that gets past it fails on a missing service
	private static RealtimeHub Hub(IDbContextFactory<AppDbContext> factory, LobbyManager lobbies, IOpenIddictAuthorizationManager signIns, SessionRegistry sessions, GameSessions gameSessions, SignInRevocation ended, ClientRegistry clients) =>
		new(factory, ProbeServices.Cards, ProbeServices.Undercover, ProbeServices.StaffRoleMap, ProbeServices.LiveNames, lobbies, null!, signIns, NullLogger<RealtimeHub>.Instance, null!, sessions, null!, gameSessions, ended,
			null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, clients, null!);
}
