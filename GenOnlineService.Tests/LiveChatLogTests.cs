using GenOnlineService.Api;
using GenOnlineService.Portal.Client;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Xunit;

namespace GenOnlineService.Tests;

public class LiveChatLogTests
{
	private static PortalChatLogLine Line(long id, string text = "gg") => new PortalChatLogLine
	{
		Id = id,
		Conversation = "channel:1",
		Sender = new PortalChatLogSender { Id = 5, Name = "Sniper", Tag = "1234" },
		Text = text,
		CreatedAt = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc)
	};

	[Fact]
	public void TheLiveLogNeedsNoFilterAndStillRefusesPrivateConversations()
	{
		(ChatLogFilter? open, Failure? none) = StaffChatLogs.ReadFilter(null, null, null, null, null, null);
		Assert.Null(none);
		Assert.Null(open!.Kind);
		Assert.Null(open.UserID);

		(_, Failure? direct) = StaffChatLogs.ReadFilter("dm:4", null, null, null, null, null);
		Assert.Equal(ErrorCodes.InvalidArgument, direct!.Value.Code);
	}

	[Fact]
	public void AStreamedLineReadsBackAsTheSameLine()
	{
		var feed = new PortalChatFeed();
		foreach (string part in StaffChatLogs.EventOf(Line(42, "hello\nthere")).Split('\n'))
		{
			feed.Read(part, PortalJson.Options);
		}
		PortalChatLogLine read = Assert.Single(feed.Lines);
		Assert.Equal(42, read.Id);
		Assert.Equal("hello\nthere", read.Text);
		Assert.Equal("Sniper", read.Sender.Name);
		Assert.Equal(42, feed.LastId);
	}

	[Fact]
	public void AnIdLineMovesTheResumePointWithoutAddingALine()
	{
		var feed = new PortalChatFeed();
		feed.Read("id: 900", PortalJson.Options);
		feed.Read(": ping", PortalJson.Options);
		Assert.Empty(feed.Lines);
		Assert.Equal(900, feed.LastId);
	}

	[Fact]
	public void NewLinesGoOnTopAndTheListKeepsOnlyTheCap()
	{
		var feed = new PortalChatFeed();
		for (long id = 1; id <= PortalChatFeed.Cap + 20; id++)
		{
			feed.Add(Line(id));
		}
		Assert.Equal(PortalChatFeed.Cap, feed.Lines.Count);
		Assert.Equal(PortalChatFeed.Cap + 20, feed.Lines[0].Id);
		Assert.Equal(21, feed.Lines[^1].Id);
	}

	[Fact]
	public void ALineSentTwiceShowsOnce()
	{
		var feed = new PortalChatFeed();
		feed.Seed([Line(3), Line(2)]);
		feed.Add(Line(3));
		feed.Add(Line(4));
		Assert.Equal([4L, 3L, 2L], feed.Lines.Select(l => l.Id));
	}

	[Fact]
	public void PausedLinesWaitAndJoinTheListOnResume()
	{
		var feed = new PortalChatFeed();
		feed.Add(Line(1));
		feed.Pause();
		feed.Add(Line(2));
		feed.Add(Line(3));
		Assert.Equal([1L], feed.Lines.Select(l => l.Id));
		Assert.Equal(2, feed.Held);
		Assert.Equal(3, feed.LastId);

		feed.Resume();
		Assert.False(feed.Paused);
		Assert.Equal(0, feed.Held);
		Assert.Equal([3L, 2L, 1L], feed.Lines.Select(l => l.Id));
	}

	[Fact]
	public void TheHeldLinesAreCappedToo()
	{
		var feed = new PortalChatFeed();
		feed.Pause();
		for (long id = 1; id <= PortalChatFeed.Cap * 2; id++)
		{
			feed.Add(Line(id));
		}
		Assert.Equal(PortalChatFeed.Cap, feed.Held);
		feed.Resume();
		Assert.Equal(PortalChatFeed.Cap, feed.Lines.Count);
		Assert.Equal(PortalChatFeed.Cap * 2, feed.Lines[0].Id);
	}
}
