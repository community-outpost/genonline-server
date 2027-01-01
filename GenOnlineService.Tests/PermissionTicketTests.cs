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

using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using System.Buffers.Text;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

public class PermissionTicketTests
{
	private const long Player = 4242;

	// The client's test vector: a fixed seed, time and lists give these exact bytes and signature
	private static readonly byte[] s_vectorSeed = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

	private static MeProfileController Controller(PermissionTickets tickets, params string[] roles)
	{
		List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, Player.ToString()), new Claim("session_type", ((int)EUserSessionType.ChatClient).ToString())];
		claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
		DefaultHttpContext http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
		// a chat client has no game registration, so the database is never read
		return new MeProfileController(null!, ProbeServices.StaffRoleMap, tickets, null!, null!, null!) { ControllerContext = new ControllerContext { HttpContext = http } };
	}

	[Fact]
	public async Task TheTicketVerifiesWithThePublicKeyAndCarriesTheReadyLists()
	{
		PermissionTicketKey key = PermissionTicketKey.Generate();
		DateTimeOffset before = DateTimeOffset.UtcNow;
		JsonResult result = Assert.IsType<JsonResult>(await Controller(new PermissionTickets(key, null, "test"), "ChatClient").GetPermissionTicket());

		Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
		PermissionTicketResponse response = Assert.IsType<PermissionTicketResponse>(result.Value);
		string[] parts = response.Ticket.Split('.');
		Assert.Equal(2, parts.Length);
		Assert.DoesNotContain('=', response.Ticket);
		byte[] payload = Base64Url.DecodeFromChars(parts[0]);
		Assert.True(PermissionTickets.Verify(key.PublicKey, payload, Base64Url.DecodeFromChars(parts[1])));

		string text = Encoding.UTF8.GetString(payload);
		Assert.StartsWith($"{{\"v\":1,\"kid\":\"{key.KeyId}\",\"env\":\"test\",\"uid\":{Player},\"iat\":", text);
		using JsonDocument json = JsonDocument.Parse(payload);
		JsonElement root = json.RootElement;
		Assert.Equal(["v", "kid", "env", "uid", "iat", "exp", "permissions", "features"], root.EnumerateObject().Select(p => p.Name));
		long iat = root.GetProperty("iat").GetInt64();
		long exp = root.GetProperty("exp").GetInt64();
		Assert.InRange(iat, before.ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		Assert.Equal(72 * 3600, exp - iat);
		Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime, response.ExpiresAt);
		Assert.Equal(DateTimeKind.Utc, response.ExpiresAt.Kind);
		Assert.Equal(RealtimeHub.ReadyPermissions(ProbeServices.StaffRoleMap, Player), root.GetProperty("permissions").EnumerateArray().Select(e => e.GetString()));
		Assert.Equal(RealtimeHub.ReadyFeatures(ProbeServices.StaffRoleMap, Player), root.GetProperty("features").EnumerateArray().Select(e => e.GetString()));

		// a signature from another key, or changed bytes, does not verify
		Assert.False(PermissionTickets.Verify(PermissionTicketKey.Generate().PublicKey, payload, Base64Url.DecodeFromChars(parts[1])));
		payload[^2] ^= 1;
		Assert.False(PermissionTickets.Verify(key.PublicKey, payload, Base64Url.DecodeFromChars(parts[1])));

		string body = JsonSerializer.Serialize(response, ApiResults.Json);
		Assert.Contains("\"expires_at\":\"", body);
		Assert.Contains("Z\"", body);
	}

	[Fact]
	public async Task WithoutASigningKeyTheEndpointAnswers503()
	{
		JsonResult result = Assert.IsType<JsonResult>(await Controller(new PermissionTickets(null, null, "test"), "ChatClient").GetPermissionTicket());
		Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
		Assert.Equal(RestCodes.PermissionTicketUnavailable, Assert.IsType<ApiError>(result.Value).Error);
	}

	[Fact]
	public async Task ACallerTheRealtimeHubRefusesIsRefusedTheSameWay()
	{
		// no game client, chat client or launcher role: the hub closes with unauthorized
		JsonResult result = Assert.IsType<JsonResult>(await Controller(new PermissionTickets(PermissionTicketKey.Generate(), null, "test")).GetPermissionTicket());
		Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
		Assert.Equal(CloseCodes.Unauthorized, Assert.IsType<ApiError>(result.Value).Error);
	}

	[Fact]
	public void TheConfigNeedsAMatchingKeyIdAndAllowsNoKey()
	{
		PermissionTicketKey key = PermissionTicketKey.Generate();
		ServiceEnvironment dev = ServiceEnvironment.Read(new ConfigurationBuilder().Build(), isDevelopment: true);
		PermissionTickets Read(params (string Key, string? Value)[] values) => PermissionTickets.Read(
			new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create("PermissionTickets:" + v.Key, v.Value))).Build(), dev);

		Assert.Null(Read().Current);
		PermissionTickets read = Read(("current_key", Convert.ToBase64String(key.Seed)), ("current_key_id", key.KeyId));
		Assert.Equal(key.PublicKey, read.Current!.PublicKey);
		Assert.Null(read.Next);
		Assert.Equal("dev", read.Environment);

		Assert.Throws<InvalidOperationException>(() => Read(("current_key", Convert.ToBase64String(key.Seed)), ("current_key_id", "0000000000000000")));
		Assert.Throws<InvalidOperationException>(() => Read(("current_key", Convert.ToBase64String(new byte[16])), ("current_key_id", key.KeyId)));
		Assert.Throws<InvalidOperationException>(() => Read(("next_key", "not base64!"), ("next_key_id", key.KeyId)));
	}

	[Fact]
	public void TheKeyIdIsTheFirstEightBytesOfTheSha256OfThePublicKey()
	{
		PermissionTicketKey key = PermissionTicketKey.FromSeed(s_vectorSeed);
		Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(key.PublicKey))[..16], key.KeyId);
		Assert.Equal(32, key.PublicKey.Length);
	}

	[Fact]
	public void TheTestVectorStaysTheSame()
	{
		PermissionTicketKey key = PermissionTicketKey.FromSeed(s_vectorSeed);
		// the vector predates the 72 hour lifetime, so it names its own exp; the client pins these bytes
		byte[] payload = PermissionTickets.Payload(key.KeyId, "test", 1234567890123, DateTimeOffset.FromUnixTimeSeconds(1797033600),
			DateTimeOffset.FromUnixTimeSeconds(1798243200), ["lobby.twelve_slots", "local_api.read"], ["local_api"]);
		string[] parts = [Base64Url.EncodeToString(payload), Base64Url.EncodeToString(PermissionTickets.SignBytes(key, payload))];

		Assert.Equal("{\"v\":1,\"kid\":\"" + key.KeyId + "\",\"env\":\"test\",\"uid\":1234567890123,\"iat\":1797033600,\"exp\":1798243200,"
			+ "\"permissions\":[\"lobby.twelve_slots\",\"local_api.read\"],\"features\":[\"local_api\"]}", Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0])));
		Assert.Equal("A6EHv/POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg=", Convert.ToBase64String(key.PublicKey));
		Assert.Equal("56475aa75463474c", key.KeyId);
		Assert.Equal("RZczWa4wyPJ-Xgm6xcu09Sitzh5quelq2Fs6HI12agqSbrY5Cc_0Ue_5zGAGfhH2uIfQsNiOSuOo9Yg8g5WyCQ", parts[1]);
	}
}
