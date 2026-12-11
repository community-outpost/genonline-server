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

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace GenOnlineService.Identity
{
	public sealed record PermissionTicketKey(string KeyId, byte[] Seed, byte[] PublicKey)
	{
		public static PermissionTicketKey FromSeed(byte[] seed)
		{
			byte[] publicKey = new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded();
			return new PermissionTicketKey(KeyIdOf(publicKey), seed, publicKey);
		}

		public static PermissionTicketKey Generate() => FromSeed(RandomNumberGenerator.GetBytes(Ed25519PrivateKeyParameters.KeySize));

		// the first 8 bytes of SHA-256 of the public key, hex
		public static string KeyIdOf(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey), 0, 8);
	}

	public sealed record PermissionTicket(string Ticket, DateTime ExpiresAt);

	// Signs the permissions and client features of an account, so the game client can trust them while it is not signed in.
	// Only the current key signs; the next key is checked at start so a rotation fails before it ships to clients.
	public sealed class PermissionTickets
	{
		public const string ConfigSection = "PermissionTickets";
		// a client signed in within the last 72 hours keeps its permissions offline
		public static readonly TimeSpan Lifetime = TimeSpan.FromHours(72);

		public PermissionTicketKey? Current { get; }
		public PermissionTicketKey? Next { get; }
		public string Environment { get; }

		public PermissionTickets(PermissionTicketKey? current, PermissionTicketKey? next, string environment)
		{
			Current = current;
			Next = next;
			Environment = environment;
		}

		// A missing current key leaves the endpoint answering 503; a malformed key stops the start
		public static PermissionTickets Read(IConfiguration config, ServiceEnvironment environment)
		{
			IConfigurationSection section = config.GetSection(ConfigSection);
			return new PermissionTickets(ReadKey(section, "current"), ReadKey(section, "next"), environment.Name);
		}

		private static PermissionTicketKey? ReadKey(IConfigurationSection section, string name)
		{
			string? seedText = section[name + "_key"];
			string? keyID = section[name + "_key_id"];
			if (String.IsNullOrWhiteSpace(seedText))
			{
				return null;
			}

			byte[] seed;
			try
			{
				seed = Convert.FromBase64String(seedText.Trim());
			}
			catch (FormatException)
			{
				throw new InvalidOperationException($"{ConfigSection}:{name}_key is not valid base64.");
			}
			if (seed.Length != Ed25519PrivateKeyParameters.KeySize)
			{
				throw new InvalidOperationException($"{ConfigSection}:{name}_key must decode to an Ed25519 seed of {Ed25519PrivateKeyParameters.KeySize} bytes.");
			}

			PermissionTicketKey key = PermissionTicketKey.FromSeed(seed);
			if (!String.Equals(keyID?.Trim(), key.KeyId, StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidOperationException($"{ConfigSection}:{name}_key_id does not match {name}_key; its key id is {key.KeyId}.");
			}
			return key;
		}

		public static byte[] Payload(string keyID, string environment, Int64 userID, DateTimeOffset issuedAt, DateTimeOffset expiresAt, IEnumerable<string> permissions, IEnumerable<string> features)
		{
			long iat = issuedAt.ToUnixTimeSeconds();
			using MemoryStream buffer = new MemoryStream();
			using (Utf8JsonWriter json = new Utf8JsonWriter(buffer))
			{
				// the client verifies these bytes, so the key order is part of the contract
				json.WriteStartObject();
				json.WriteNumber("v", 1);
				json.WriteString("kid", keyID);
				json.WriteString("env", environment);
				json.WriteNumber("uid", userID);
				json.WriteNumber("iat", iat);
				json.WriteNumber("exp", expiresAt.ToUnixTimeSeconds());
				json.WriteStartArray("permissions");
				foreach (string permission in permissions)
				{
					json.WriteStringValue(permission);
				}
				json.WriteEndArray();
				json.WriteStartArray("features");
				foreach (string feature in features)
				{
					json.WriteStringValue(feature);
				}
				json.WriteEndArray();
				json.WriteEndObject();
			}
			return buffer.ToArray();
		}

		public static byte[] SignBytes(PermissionTicketKey key, byte[] payload)
		{
			Ed25519Signer signer = new Ed25519Signer();
			signer.Init(true, new Ed25519PrivateKeyParameters(key.Seed, 0));
			signer.BlockUpdate(payload, 0, payload.Length);
			return signer.GenerateSignature();
		}

		public static bool Verify(byte[] publicKey, byte[] payload, byte[] signature)
		{
			Ed25519Signer verifier = new Ed25519Signer();
			verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
			verifier.BlockUpdate(payload, 0, payload.Length);
			return verifier.VerifySignature(signature);
		}

		// null without a current key: never an unsigned ticket
		public PermissionTicket? Issue(Int64 userID, DateTimeOffset now, IEnumerable<string> permissions, IEnumerable<string> features)
		{
			if (Current == null)
			{
				return null;
			}

			// whole seconds, so expires_at matches exp
			DateTimeOffset issuedAt = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
			byte[] payload = Payload(Current.KeyId, Environment, userID, issuedAt, issuedAt + Lifetime, permissions, features);
			string ticket = Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(SignBytes(Current, payload));
			return new PermissionTicket(ticket, (issuedAt + Lifetime).UtcDateTime);
		}

		// `GenOnlineService permission-ticket-key`: prints a new key pair for the config and the client
		public static int RunKeygen(TextWriter output)
		{
			PermissionTicketKey key = PermissionTicketKey.Generate();
			output.WriteLine($"key (seed, secret): {Convert.ToBase64String(key.Seed)}");
			output.WriteLine($"public key:         {Convert.ToBase64String(key.PublicKey)}");
			output.WriteLine($"key id:             {key.KeyId}");
			return 0;
		}
	}
}
