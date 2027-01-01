using GenOnlineService.Service;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;
using Xunit;

namespace GenOnlineService.Tests;

public sealed class LeaseHolderJobTests
{
	[Fact]
	public async Task ALeaseHolderJobRunsOnlyWhileTheCopyHoldsTheLease()
	{
		Func<bool> previous = Program.LeaseHolder;
		bool holder = false;
		int asked = 0;
		int holderRuns = 0;
		int otherRuns = 0;
		Program.LeaseHolder = () => { Interlocked.Increment(ref asked); return Volatile.Read(ref holder); };
		using CancellationTokenSource stopping = new();
		try
		{
			SelfRestartingTimer.Start(5, JobScope.LeaseHolder, stopping.Token, NullLogger.Instance, "failed", () => { Interlocked.Increment(ref holderRuns); return Task.CompletedTask; });
			SelfRestartingTimer.Start(5, JobScope.EveryCopy, stopping.Token, NullLogger.Instance, "failed", () => { Interlocked.Increment(ref otherRuns); return Task.CompletedTask; });
			await Until(() => Volatile.Read(ref asked) >= 3 && Volatile.Read(ref otherRuns) >= 3);
			Assert.Equal(0, Volatile.Read(ref holderRuns));

			// The copy takes over: the same timer starts to run its job
			Volatile.Write(ref holder, true);
			await Until(() => Volatile.Read(ref holderRuns) >= 2);
		}
		finally
		{
			stopping.Cancel();
			Program.LeaseHolder = previous;
		}
	}

	[Fact]
	public void ACancellationIsAShutdownFaultOnlyOnceTheServiceStops()
	{
		using CancellationTokenSource stopping = new();
		Assert.False(SelfRestartingTimer.IsShutdownFault(new TaskCanceledException(), stopping.Token));

		stopping.Cancel();
		Assert.True(SelfRestartingTimer.IsShutdownFault(new TaskCanceledException(), stopping.Token));
		Assert.True(SelfRestartingTimer.IsShutdownFault(new ObjectDisposedException("db"), stopping.Token));
		Assert.False(SelfRestartingTimer.IsShutdownFault(new InvalidOperationException(), stopping.Token));
	}

	private static async Task Until(Func<bool> done)
	{
		DateTime end = DateTime.UtcNow.AddSeconds(30);
		while (!done())
		{
			Assert.True(DateTime.UtcNow < end, "the timer did not run in time");
			await Task.Delay(5);
		}
	}

	// A job moved to another scope starts or stops running on the standby, so a change here is a decision
	[Fact]
	public void EveryTimerKeepsItsScope()
	{
		DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
		{
			dir = dir.Parent;
		}
		Assert.NotNull(dir);
		string program = File.ReadAllText(Path.Combine(dir!.FullName, "GenOnlineService", "Program.cs"));

		Assert.Equal(
		[
			"BotConnection: Staff alert",
			"EveryCopy: Access control reload",
			"EveryCopy: Activity write",
			"EveryCopy: Discord bot lease",
			"EveryCopy: Faction stats",
			"LeaseHolder: Activity reading",
			"LeaseHolder: Faction days",
			"LeaseHolder: Match file check",
			"LeaseHolder: OAuth prune",
			"LeaseHolder: Retention purge",
			"OwnedState: Lobby tick",
			"OwnedState: Matchmaking tick",
			"OwnedState: Service cleanup"
		], Regex.Matches(program, @"JobScope\.(\w+), stopping, app\.Logger, ""(.+?) timer failed""").Select(m => $"{m.Groups[1].Value}: {m.Groups[2].Value}").Order(StringComparer.Ordinal));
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
