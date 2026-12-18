using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GenOnlineService.Tests;

public sealed class LeaseHolderJobTests
{
	[Theory]
	[InlineData(false, 0)]
	[InlineData(true, 1)]
	public async Task ALeaseHolderOnlyJobRunsOnlyOnTheHolder(bool holder, int expectedRuns)
	{
		Func<bool> previous = Program.LeaseHolder;
		Program.LeaseHolder = () => holder;
		try
		{
			int runs = 0;
			await Program.RunObservedBackgroundJobAsync("test_job", NullLogger.Instance, () => { runs++; return Task.CompletedTask; }, leaseHolderOnly: true);
			Assert.Equal(expectedRuns, runs);
		}
		finally
		{
			Program.LeaseHolder = previous;
		}
	}

	[Fact]
	public async Task AJobWithoutTheFlagRunsOnAnyCopy()
	{
		Func<bool> previous = Program.LeaseHolder;
		Program.LeaseHolder = () => false;
		try
		{
			int runs = 0;
			await Program.RunObservedBackgroundJobAsync("test_job", NullLogger.Instance, () => { runs++; return Task.CompletedTask; });
			Assert.Equal(1, runs);
		}
		finally
		{
			Program.LeaseHolder = previous;
		}
	}

	[Theory]
	[InlineData(1, 5)]
	[InlineData(2, 10)]
	[InlineData(6, 160)]
	[InlineData(7, 300)]
	[InlineData(40, 300)]
	public void TheConnectBackoffDoublesFromFiveSecondsAndCapsAtFiveMinutes(int failures, int seconds)
	{
		Assert.Equal(TimeSpan.FromSeconds(seconds), DiscordBot.ConnectBackoff(failures));
	}

	[Fact]
	public void WithoutFailoverTheCopyIsTheHolder()
	{
		Assert.True(Program.LeaseHolder());
		Assert.True(Program.BotHolder());
	}
}
