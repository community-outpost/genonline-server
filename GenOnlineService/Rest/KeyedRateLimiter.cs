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

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GenOnlineService.Rest
{
	// A sliding window per caller (the token, else the signed-in account); one call may use several units
	public sealed class KeyedRateLimiter
	{
		private readonly ConcurrentDictionary<string, Queue<DateTime>> m_recent = new();
		private readonly int m_units;
		private readonly TimeSpan m_window;

		public KeyedRateLimiter(int units, TimeSpan window)
		{
			m_units = units;
			m_window = window;
		}

		public int Units => m_units;

		// the token when the caller used one, else the account behind the cookie
		public static string KeyOf(ClaimsPrincipal user) =>
			ApiTokenPrincipals.TokenID(user) is long token ? "token:" + token.ToString(CultureInfo.InvariantCulture) : CallerActors.Of(user).Name;

		// shortcut: windows are never pruned, fine for the handful of staff and tokens that call these
		public bool TryConsume(string key, int count, DateTime now, out long retryAfterMs)
		{
			Queue<DateTime> recent = m_recent.GetOrAdd(key, _ => new Queue<DateTime>());
			lock (recent)
			{
				while (recent.Count > 0 && now - recent.Peek() >= m_window)
				{
					recent.Dequeue();
				}
				if (recent.Count + count > m_units)
				{
					retryAfterMs = recent.Count == 0 ? (long)m_window.TotalMilliseconds : Math.Max(1, (long)Math.Ceiling((recent.Peek() + m_window - now).TotalMilliseconds));
					return false;
				}
				for (int i = 0; i < count; ++i)
				{
					recent.Enqueue(now);
				}
				retryAfterMs = 0;
				return true;
			}
		}
	}

	// The machine read routes a third party calls with a gopat- token: each token has its own window, and a player's session is never counted.
	// shortcut: the window is per copy of the service, so a token gets it once per copy across a failover, move it to Valkey if a partner abuses that
	[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
	public sealed class TokenRateLimitAttribute : ActionFilterAttribute
	{
		public static readonly KeyedRateLimiter Limiter = new(120, TimeSpan.FromMinutes(1));

		public override void OnActionExecuting(ActionExecutingContext context)
		{
			if (ApiTokenPrincipals.TokenID(context.HttpContext.User) is not long tokenID
				|| Limiter.TryConsume("token:" + tokenID.ToString(CultureInfo.InvariantCulture), 1, DateTime.UtcNow, out long retryAfterMs))
			{
				return;
			}

			context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (retryAfterMs + 999) / 1000).ToString(CultureInfo.InvariantCulture);
			context.Result = RestResults.Fail(Result.Fail(ErrorCodes.RateLimited, new { RetryAfterMs = retryAfterMs }));
		}
	}
}
