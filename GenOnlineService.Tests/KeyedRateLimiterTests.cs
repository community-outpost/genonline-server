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

using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests;

public class KeyedRateLimiterTests
{
	private static readonly DateTime s_start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
	private static readonly TimeSpan s_window = TimeSpan.FromMinutes(1);

	// whole seconds and milliseconds, so the expected retry times are exact
	private static DateTime At(int seconds, int milliseconds = 0) => s_start + new TimeSpan(0, 0, 0, seconds, milliseconds);

	[Fact]
	public void ACallerGetsTheUnitsOfOneWindowAndNoMore()
	{
		var limiter = new KeyedRateLimiter(3, s_window);
		Assert.Equal(3, limiter.Units);
		for (int i = 0; i < 3; ++i)
		{
			Assert.True(limiter.TryConsume("user:1", 1, At(i), out long none));
			Assert.Equal(0, none);
		}

		// until the first call leaves the window
		Assert.False(limiter.TryConsume("user:1", 1, At(3), out long retryAfterMs));
		Assert.Equal(57_000, retryAfterMs);

		// a refused call uses nothing, so asking again does not push the retry time out
		Assert.False(limiter.TryConsume("user:1", 1, At(10), out retryAfterMs));
		Assert.Equal(50_000, retryAfterMs);
	}

	[Fact]
	public void KeysDoNotAffectEachOther()
	{
		var limiter = new KeyedRateLimiter(2, s_window);
		Assert.True(limiter.TryConsume("user:1", 2, s_start, out _));
		Assert.False(limiter.TryConsume("user:1", 1, s_start, out _));

		// another account and a token of the same number each have their own window
		Assert.True(limiter.TryConsume("user:2", 1, At(1), out _));
		Assert.True(limiter.TryConsume("token:1", 2, At(1), out _));
		Assert.True(limiter.TryConsume("user:2", 1, At(30), out _));
		Assert.False(limiter.TryConsume("user:2", 1, At(31), out long second));
		Assert.Equal(30_000, second);

		// and what they used did not move the first caller's window
		Assert.False(limiter.TryConsume("user:1", 1, At(31), out long first));
		Assert.Equal(29_000, first);
		Assert.True(limiter.TryConsume("user:1", 2, At(60), out _));
	}

	[Fact]
	public void TheWindowSlidesSoTheCallerGoesOnAsCallsLeaveIt()
	{
		var limiter = new KeyedRateLimiter(3, s_window);
		Assert.True(limiter.TryConsume("user:1", 1, At(0), out _));
		Assert.True(limiter.TryConsume("user:1", 1, At(20), out _));
		Assert.True(limiter.TryConsume("user:1", 1, At(40), out _));
		Assert.False(limiter.TryConsume("user:1", 1, At(59, 999), out long retryAfterMs));
		Assert.Equal(1, retryAfterMs);

		// one unit comes back when the first call is a window old, the next with the second call
		Assert.True(limiter.TryConsume("user:1", 1, At(60), out _));
		Assert.False(limiter.TryConsume("user:1", 1, At(60), out retryAfterMs));
		Assert.Equal(20_000, retryAfterMs);
		Assert.True(limiter.TryConsume("user:1", 1, At(80), out _));

		// a caller who stays away for a window starts over
		Assert.True(limiter.TryConsume("user:1", 3, At(140), out _));
	}

	[Fact]
	public void TheRetryTimeIsPositiveAndNoLongerThanTheWindow()
	{
		var limiter = new KeyedRateLimiter(1, s_window);
		Assert.True(limiter.TryConsume("user:1", 1, s_start, out _));

		// in the same instant the whole window is left; a fraction of a millisecond before its end rounds up, never to 0
		Assert.False(limiter.TryConsume("user:1", 1, s_start, out long retryAfterMs));
		Assert.Equal(60_000, retryAfterMs);
		Assert.False(limiter.TryConsume("user:1", 1, s_start + s_window - TimeSpan.FromTicks(1), out retryAfterMs));
		Assert.Equal(1, retryAfterMs);
		foreach (TimeSpan after in new[] { TimeSpan.FromTicks(4_000), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(29_500), TimeSpan.FromSeconds(59), s_window - TimeSpan.FromTicks(4_000) })
		{
			Assert.False(limiter.TryConsume("user:1", 1, s_start + after, out retryAfterMs));
			Assert.InRange(retryAfterMs, 1, (long)s_window.TotalMilliseconds);
		}
	}

	[Fact]
	public void OneCallMayUseSeveralUnitsAndIsRefusedWhole()
	{
		var limiter = new KeyedRateLimiter(3, s_window);
		Assert.True(limiter.TryConsume("user:1", 2, s_start, out _));

		// two do not fit in the one that is left, and the refused call takes none of it
		Assert.False(limiter.TryConsume("user:1", 2, At(1), out long retryAfterMs));
		Assert.Equal(59_000, retryAfterMs);
		Assert.True(limiter.TryConsume("user:1", 1, At(1), out _));

		// more than a whole window holds never fits: the answer is still a time within the window
		Assert.False(limiter.TryConsume("user:2", 4, s_start, out retryAfterMs));
		Assert.Equal(60_000, retryAfterMs);
		Assert.True(limiter.TryConsume("user:2", 3, s_start, out _));
	}
}
