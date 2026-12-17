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

using Microsoft.Extensions.Caching.Memory;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using System.Security.Cryptography;
using System.Text;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OidcPermissions = OpenIddict.Abstractions.OpenIddictConstants.Permissions;

namespace GenOnlineService.Identity
{
	// RFC 8628: the game shows a QR code and a short code, and the player approves the sign-in on another device
	public static class DeviceFlow
	{
		public const string AuthorizationPath = "/oauth/device";
		public const string VerificationPath = "/device";

		// Only the game's own clients: a device code is a phishing lure ("enter this code") for anything a player did not start themselves
		public static readonly IReadOnlySet<string> Clients = new HashSet<string>(StringComparer.Ordinal) { "genonline_zerohour", "genonline_generals" };

		public static readonly IReadOnlyList<string> Permissions = new[] { OidcPermissions.Endpoints.DeviceAuthorization, OidcPermissions.GrantTypes.DeviceCode };

		// The RFC 8628 section 6.1 consonant set, so a code never spells a word
		public const string Charset = "BCDFGHJKLMNPQRSTVWXZ";
		public const int CodeLength = 8;
		public const string DisplayFormat = "{0}{1}{2}{3}-{4}{5}{6}{7}";

		public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
		public const int IntervalSeconds = 5;
		// network jitter makes a client that waits five seconds arrive a little early now and then
		private static readonly TimeSpan s_leeway = TimeSpan.FromSeconds(1);
		private const int MaxIntervalSeconds = 60;

		// Typed codes arrive in any case, with or without the dash and with spaces
		public static string? Normalize(string? code)
		{
			if (code == null)
			{
				return null;
			}
			var builder = new StringBuilder(code.Length);
			foreach (char c in code.ToUpperInvariant())
			{
				if (Charset.Contains(c))
				{
					builder.Append(c);
				}
			}
			return builder.Length == CodeLength ? String.Format(System.Globalization.CultureInfo.InvariantCulture, DisplayFormat, builder.ToString().Select(c => (object)c.ToString()).ToArray()) : code.Trim();
		}

		public static void Configure(OpenIddictServerBuilder options)
		{
			options.SetDeviceAuthorizationEndpointUris(AuthorizationPath.TrimStart('/'))
				.SetEndUserVerificationEndpointUris(VerificationPath.TrimStart('/'))
				.AllowDeviceAuthorizationFlow()
				.SetDeviceCodeLifetime(Lifetime)
				.SetUserCodeLifetime(Lifetime)
				.SetUserCodeCharset(Charset.Select(c => c.ToString()).ToArray())
				.SetUserCodeLength(CodeLength)
				.SetUserCodeDisplayFormat(DisplayFormat);

			options.AddEventHandler<OpenIddictServerEvents.ExtractEndUserVerificationRequestContext>(builder => builder
				.UseInlineHandler(context =>
				{
					if (context.Request != null)
					{
						context.Request.UserCode = Normalize(context.Request.UserCode);
					}
					return default;
				})
				.SetOrder(Int32.MaxValue - 100_000)
				.SetType(OpenIddictServerHandlerType.Custom));

			// OpenIddict sends no interval, so the response states the five seconds the slow_down check enforces
			options.AddEventHandler<OpenIddictServerEvents.ApplyDeviceAuthorizationResponseContext>(builder => builder
				.UseInlineHandler(context =>
				{
					if (context.Response.DeviceCode != null)
					{
						context.Response[Parameters.Interval] = IntervalSeconds;
					}
					return default;
				})
				.SetOrder(Int32.MinValue + 100_000)
				.SetType(OpenIddictServerHandlerType.Custom));

			options.AddEventHandler<OpenIddictServerEvents.ValidateTokenRequestContext>(builder => builder
				.UseScopedHandler<SlowDown>()
				.SetOrder(OpenIddictServerHandlers.Exchange.ValidateAuthentication.Descriptor.Order - 1)
				.SetType(OpenIddictServerHandlerType.Custom));
		}

		// Any client can send device codes, so the poll times live in their own bounded cache
		public sealed class Polls
		{
			public readonly MemoryCache Cache = new(new MemoryCacheOptions { SizeLimit = 100_000 });
		}

		// RFC 8628 section 3.5 slow_down adds five seconds per early poll, counted per server copy so another copy lets one early poll through
		public sealed class SlowDown : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateTokenRequestContext>
		{
			private readonly IMemoryCache m_cache;
			private readonly TimeProvider m_time;

			public SlowDown(Polls polls, TimeProvider? time = null)
			{
				m_cache = polls.Cache;
				m_time = time ?? TimeProvider.System;
			}

			private sealed class Poll
			{
				public DateTimeOffset Last;
				public int Interval = IntervalSeconds;
			}

			public ValueTask HandleAsync(OpenIddictServerEvents.ValidateTokenRequestContext context)
			{
				if (!context.Request.IsDeviceCodeGrantType() || String.IsNullOrEmpty(context.Request.DeviceCode))
				{
					return default;
				}

				string key = "device-poll:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.DeviceCode)));
				DateTimeOffset now = m_time.GetUtcNow();
				Poll poll = m_cache.GetOrCreate(key, entry =>
				{
					entry.AbsoluteExpirationRelativeToNow = Lifetime + TimeSpan.FromMinutes(1);
					entry.Size = 1;
					return new Poll { Last = DateTimeOffset.MinValue };
				})!;

				lock (poll)
				{
					bool bEarly = poll.Last != DateTimeOffset.MinValue && now - poll.Last < TimeSpan.FromSeconds(poll.Interval) - s_leeway;
					poll.Last = now;
					if (bEarly)
					{
						poll.Interval = Math.Min(poll.Interval + 5, MaxIntervalSeconds);
						context.Reject(Errors.SlowDown, $"Poll at most every {poll.Interval} seconds.");
					}
				}
				return default;
			}
		}
	}
}
