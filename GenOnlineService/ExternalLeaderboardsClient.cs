using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace GenOnlineService
{
    public class EloRefreshResponse
    {
        public Dictionary<long, EloRefreshEntry> data { get; set; } = null!;
    }

    public class EloRefreshEntry
    {
        public EloRefreshRating overall { get; set; } = null!;
        public EloRefreshRating season { get; set; } = null!;
    }

    public class EloRefreshRating
    {
        public int rating { get; set; }
        public int matches { get; set; }
    }

    public static class ExternalLeaderboardsClient
    {
		private static readonly ILogger s_log = AppLog.For(typeof(ExternalLeaderboardsClient));
        private static IConfigurationSection GetExternalLeaderboardsConfigSection(IConfiguration? config)
        {
            if (config == null)
                throw new Exception("Config not loaded");

            IConfigurationSection configSection = config.GetSection("ExternalLeaderboards");
            if (!configSection.Exists())
                throw new Exception("ExternalLeaderboards section missing in config");

            return configSection;
        }

        // No ExternalLeaderboards section means the environment does not use the external leaderboards: match results
        // are not queued and ratings come from the stored values. A section that is present must be complete.
        public static bool IsConfigured(IConfiguration? config) => config?.GetSection("ExternalLeaderboards").Exists() == true;

        public static bool IsConfigured() => IsConfigured(Program.g_Config);

        // Each game has its own rating address, because its league is part of it: GetUrls:<game>. Zero Hour falls back to
        // GetUrl. A game without an address is not rated by the external leaderboard.
        internal static string? GetUrlOf(IConfiguration? config, string game)
        {
            IConfigurationSection? section = config?.GetSection("ExternalLeaderboards");
            string? url = section?["GetUrls:" + game];
            return string.IsNullOrEmpty(url) && game == ClientGames.ZeroHour ? section?["GetUrl"] : url;
        }

        public static bool Rates(string game) => !string.IsNullOrEmpty(GetUrlOf(Program.g_Config, game));

        private static void GetExternalLeaderboardsPostConfig(IConfiguration? config, out string postUrl, out string postToken)
        {
            IConfigurationSection configSection = GetExternalLeaderboardsConfigSection(config);

            string? sectionPostUrl = configSection.GetValue<string>("PostUrl");
            string? sectionPostToken = configSection.GetValue<string>("PostToken");

            if (string.IsNullOrEmpty(sectionPostUrl))
                throw new Exception("ExternalLeaderboards PostUrl missing in config");

            if (string.IsNullOrEmpty(sectionPostToken))
                throw new Exception("ExternalLeaderboards PostToken missing in config");

            postUrl = sectionPostUrl;
            postToken = sectionPostToken;
        }

        private static void GetExternalLeaderboardsConfig(string game, out string getUrl, out string getToken)
        {
            IConfigurationSection configSection = GetExternalLeaderboardsConfigSection(Program.g_Config);

            string? sectionGetUrl = GetUrlOf(Program.g_Config, game);
            string? sectionGetToken = configSection.GetValue<string>("GetToken");

            if (string.IsNullOrEmpty(sectionGetUrl))
                throw new Exception($"ExternalLeaderboards GetUrls:{game} missing in config");

            if (string.IsNullOrEmpty(sectionGetToken))
                throw new Exception("ExternalLeaderboards GetToken missing in config");

            getUrl = sectionGetUrl;
            getToken = sectionGetToken;
        }

        // NOTE: A single shared HttpClient/handler is used for every call. Creating one per request re-resolves DNS,
        // prevents TCP connection reuse and leaks sockets in TIME_WAIT, which leads to port exhaustion when a lot of
        // matches finish at once. PooledConnectionLifetime keeps DNS changes from being cached forever.
        private static readonly Lazy<HttpClient> g_LeaderboardsClient = new Lazy<HttpClient>(() =>
        {
            return new HttpClient(CreateLeaderboardsHandler(Program.g_Config), disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
        }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

        // Builds the shared client at startup, so a bad client certificate stops the service instead of the first match.
        public static void InitializeAtStartup()
        {
            if (IsConfigured())
                _ = g_LeaderboardsClient.Value;
        }

        internal static SocketsHttpHandler CreateLeaderboardsHandler(IConfiguration? config)
        {
            var handler = new SocketsHttpHandler()
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    var entry = await Dns.GetHostEntryAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, cancellationToken);
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    try
                    {
                        await socket.ConnectAsync(entry.AddressList, context.DnsEndPoint.Port, cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
            };

            if (IsConfigured(config))
                LeaderboardTls.Apply(handler, GetExternalLeaderboardsConfigSection(config).GetSection("Tls"), s_log);

            return handler;
        }

        public static Task<string> PostMatchResultAsync(MatchHistory_Entry matchEntry, IReadOnlyDictionary<long, int> tags, CancellationToken cancellationToken = default)
        {
            return PostMatchResultAsync(g_LeaderboardsClient.Value, Program.g_Config, matchEntry, tags, cancellationToken);
        }

        internal static async Task<string> PostMatchResultAsync(HttpClient client, IConfiguration? config, MatchHistory_Entry matchEntry, IReadOnlyDictionary<long, int> tags, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(matchEntry);

            long matchID = matchEntry.match_id;
            if (matchID <= 0)
                throw new ArgumentOutOfRangeException(nameof(matchEntry), "Match ID must be greater than zero.");

            GetExternalLeaderboardsPostConfig(config, out string postUrl, out string postToken);

            // The external ingest endpoint must deduplicate repeated submissions by the match id.
            string payloadJson = PayloadOf(matchEntry, tags);

            string responseBody = string.Empty;

            using (var request = new HttpRequestMessage(HttpMethod.Post, postUrl))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", postToken);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                var sw = Stopwatch.StartNew();
                using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken))
                {
                    sw.Stop();

                    s_log.LogDebug("External Match Ingest POST response for match {MatchId} received in {ElapsedMilliseconds} ms with status {StatusCode}", matchID, sw.ElapsedMilliseconds, response.StatusCode);

                    responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        string errorBody = responseBody.Length <= 256 ? responseBody : responseBody[..256];
                        throw new HttpRequestException(
                            $"External Match Ingest returned {(int)response.StatusCode} ({response.StatusCode}): {errorBody}",
                            null,
                            response.StatusCode);
                    }
                }
            }

            return responseBody;
        }

        // The body is the match as GET /api/v1/matches/{matchID} answers it to a caller without players.inspect
        internal static string PayloadOf(MatchHistory_Entry matchEntry, IReadOnlyDictionary<long, int> tags) =>
            JsonSerializer.Serialize(Rest.MatchResponse.Of(matchEntry, tags), Api.ApiResults.Json);

        // Strata writes an empty data object as [], which means no ratings, and a body without data has none either
        internal static Dictionary<long, EloRefreshEntry>? ReadRatings(string responseBody)
        {
            using JsonDocument document = JsonDocument.Parse(responseBody);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 0)
            {
                return new Dictionary<long, EloRefreshEntry>();
            }
            return data.Deserialize<Dictionary<long, EloRefreshEntry>>();
        }

        // A body that cannot be read is logged by its start, which is enough to tell an error page from a changed format
        internal static string ExcerptOf(string responseBody) =>
            responseBody.Length <= 200 ? responseBody : responseBody.Substring(0, 200);

        // The player endpoint, /api/players/{playerId}?league_id=<league>, answers {"data": {"<id>": {"overall", "season", "stats"}}}.
        // Without a league it leaves out overall and season, which then count as no rating.
        internal static EloData? ReadPlayerRating(string responseBody, long playerId)
        {
            Dictionary<long, EloRefreshEntry>? ratings = ReadRatings(responseBody);
            if (ratings == null || !ratings.TryGetValue(playerId, out EloRefreshEntry? entry) || entry?.overall == null || entry.season == null)
            {
                return null;
            }
            return new EloData(entry.overall.rating, entry.season.rating, entry.overall.matches);
        }

        internal static readonly TimeSpan EloLookupTimeout = TimeSpan.FromSeconds(3);

        public static async Task<EloData?> GetEloFromApi(long playerId, string game)
        {
            if (!IsConfigured() || (game != ClientGames.ZeroHour && !Rates(game)))
                return null;

            try
            {
                GetExternalLeaderboardsConfig(game, out string getUrl, out string getToken);

                string requestUrl = getUrl.Replace("{playerId}", playerId.ToString());

                HttpClient client = g_LeaderboardsClient.Value;

                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, requestUrl))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", getToken);
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                        var sw = Stopwatch.StartNew();
                        // A player waits on this lookup, so it gives up well before the shared client timeout
                        using var timeout = new CancellationTokenSource(EloLookupTimeout);
                        using (var response = await client.SendAsync(request, timeout.Token))
                        {
                            sw.Stop();
                            s_log.LogDebug("External ELO API call for player {PlayerId} took {ElapsedMilliseconds} ms with status {StatusCode}", playerId, sw.ElapsedMilliseconds, response.StatusCode);

                            if (!response.IsSuccessStatusCode)
                            {
                                s_log.LogError("External ELO API call failed for player {PlayerId} with status {StatusCode}", playerId, response.StatusCode);
                                return null;
                            }

                            string responseBody = await response.Content.ReadAsStringAsync(timeout.Token);
                            EloData? elo = ReadPlayerRating(responseBody, playerId);
                            if (elo == null)
                            {
                                s_log.LogError("External ELO API response for player {PlayerId} did not contain the ratings of that player or could not be deserialized", playerId);
                            }
                            return elo;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                s_log.LogError(ex, "Exception during external ELO API call for player {PlayerId}", playerId);
                return null;
            }
        }
    }
}
