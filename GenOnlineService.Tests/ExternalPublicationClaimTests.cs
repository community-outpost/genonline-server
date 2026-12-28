using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

public class ExternalPublicationClaimTests
{
	private static readonly DateTime Now = new(2026, 12, 3, 22, 0, 0, DateTimeKind.Utc);

	// Two service instances read the same pending match, only the first claim wins, and an expired claim can be taken again
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task OnlyOneInstanceClaimsAPendingMatch(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			db.Matches.Add(new Match { Id = 77, Name = "claim", MapName = "map" });
			db.MatchPublications.Add(new MatchPublication { MatchId = 77, NextAttemptAt = Now, Attempts = 0 });
			await db.SaveChangesAsync();
		}

		Database.ExternalPublicationWorkItem item = new(77, 1);
		TimeSpan lease = TimeSpan.FromMinutes(5);
		await using (AppDbContext a = probe.Open())
		await using (AppDbContext b = probe.Open())
		{
			Assert.True(await new MatchPublicationRepository().ClaimExternalPublication(a, item, Now, lease, CancellationToken.None));
			Assert.False(await new MatchPublicationRepository().ClaimExternalPublication(b, item, Now, lease, CancellationToken.None));
		}

		await using (AppDbContext db = probe.Open())
		{
			MatchPublication row = await db.MatchPublications.AsNoTracking().SingleAsync(p => p.MatchId == 77);
			Assert.Equal(1, row.Attempts);
			Assert.Equal(Now + lease, row.NextAttemptAt);
			Assert.Null(row.PublishedAt);

			Database.ExternalPublicationWorkItem retry = new(77, 2);
			Assert.False(await new MatchPublicationRepository().ClaimExternalPublication(db, retry, Now, lease, CancellationToken.None));
			Assert.True(await new MatchPublicationRepository().ClaimExternalPublication(db, retry, Now + lease, lease, CancellationToken.None));
		}
	}

	// The backlog age counts only matches still waiting to be sent: a published one or one whose retries gave up is not waiting
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task TheBacklogAgeSkipsMatchesThatGaveUp(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using (AppDbContext db = probe.Open())
		{
			db.Matches.Add(new Match { Id = 81, Name = "gave up", MapName = "map", FinishedAt = Now.AddDays(-90) });
			db.Matches.Add(new Match { Id = 82, Name = "sent", MapName = "map", FinishedAt = Now.AddDays(-30) });
			db.Matches.Add(new Match { Id = 83, Name = "waiting", MapName = "map", FinishedAt = Now.AddMinutes(-3) });
			db.Matches.Add(new Match { Id = 84, Name = "claimed", MapName = "map", FinishedAt = Now.AddMinutes(-1) });
			db.MatchPublications.Add(new MatchPublication { MatchId = 81, NextAttemptAt = null, Attempts = 8, LastError = "gone" });
			db.MatchPublications.Add(new MatchPublication { MatchId = 82, NextAttemptAt = null, PublishedAt = Now.AddDays(-30), Attempts = 1 });
			db.MatchPublications.Add(new MatchPublication { MatchId = 83, NextAttemptAt = Now.AddSeconds(15), Attempts = 2 });
			db.MatchPublications.Add(new MatchPublication { MatchId = 84, NextAttemptAt = Now.AddMinutes(5), Attempts = 1 });
			await db.SaveChangesAsync();
		}

		await using (AppDbContext db = probe.Open())
		{
			Assert.Equal(Now.AddMinutes(-3), await new MatchPublicationRepository().GetOldestUnpublishedMatchTime(db, CancellationToken.None));
		}
	}
}
