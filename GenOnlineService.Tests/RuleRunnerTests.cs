using GenOnlineService.Identity;
using GenOnlineService.Rules;
using GenOnlineService.TextRules;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// What the automated rules record and do for each mode, and when they do nothing
[Collection(AdminAreaCollection.Name)]
public class RuleRunnerTests
{
	private static Database.ModerationActor Staff => GenOnlineService.SanctionActions.ApiActorOf(1);

	private static RuleDocument Document(string trigger, string action, RuleQuery? query = null)
	{
		var end = new RuleNode { Id = "a", Kind = RuleNodeKinds.Action, Action = action, DurationS = action is RuleActionKinds.Mute or RuleActionKinds.Ban ? 3600 : null, Reason = "test" };
		var start = new RuleNode { Id = "t", Kind = RuleNodeKinds.Trigger, Event = new RuleNodeEvent { Action = trigger } };
		return query == null
			? new RuleDocument { Nodes = [start, end], Edges = [new RuleEdge { From = "t", To = "a" }] }
			: new RuleDocument
			{
				Nodes = [start, new RuleNode { Id = "c", Kind = RuleNodeKinds.Condition, Query = query }, end],
				Edges = [new RuleEdge { From = "t", To = "c" }, new RuleEdge { From = "c", To = "a", Output = RuleOutputs.True }]
			};
	}

	private static async Task<long> AddUser(AppDbContext db, string name, int tag, string? role = null)
	{
		var user = new User { Username = name, UsernameNormalized = NameNormalizer.Normalize(name), NameTag = tag, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
		db.Users.Add(user);
		await db.SaveChangesAsync();
		if (role != null)
		{
			db.UserRoles.Add(new UserRole { UserID = user.ID, Role = role, Source = AuthoritySources.Local, GrantedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();
		}
		db.ChangeTracker.Clear();
		return user.ID;
	}

	private static async Task<long> AddRule(AppDbContext db, string mode, RuleDocument document)
	{
		DateTime now = DateTime.UtcNow;
		var rule = new AutomatedRule { Name = "Rule", Mode = mode, Enabled = true, CurrentVersion = 1, CreatedBy = "user:1", UpdatedBy = "user:1", CreatedAt = now, UpdatedAt = now };
		db.AutomatedRules.Add(rule);
		await db.SaveChangesAsync();
		db.AutomatedRuleVersions.Add(new AutomatedRuleVersion { RuleID = rule.ID, Number = 1, Document = RuleDocuments.Serialize(document), CreatedBy = "user:1", CreatedAt = now });
		await db.SaveChangesAsync();
		db.ChangeTracker.Clear();
		return rule.ID;
	}

	private static RuleEvent SignIn(long user) => RuleEvent.Of(RuleTriggers.SignIn, user, "192.0.2.7", (RuleEventFields.Provider, "password"));

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task WatchAndFlagRecordTheMatchAndSanctionNobody(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		long user = await AddUser(db, "Watched", 1001);
		foreach ((string mode, string outcome, string review) in new[] { (RuleModes.Watch, RuleOutcomes.Watched, RuleReviewStates.None), (RuleModes.Flag, RuleOutcomes.Flagged, RuleReviewStates.Pending) })
		{
			RuleDocument document = Document(RuleTriggers.SignIn, RuleActionKinds.Ban);
			long id = await AddRule(db, mode, document);
			AutomatedRuleMatch match = Assert.Single(await rules.Runner.ProcessAsync(SignIn(user), [CompiledRule.Compile(id, 1, mode, document)]));
			Assert.Equal((mode, outcome, review), (match.Mode, match.Outcome, match.ReviewState));
			Assert.Null(match.Actions);

			// the same player and trigger inside the window records nothing more
			Assert.Empty(await rules.Runner.ProcessAsync(SignIn(user), [CompiledRule.Compile(id, 1, mode, document)]));
			Assert.Equal(1, await db.AutomatedRuleMatches.CountAsync(m => m.RuleID == id));
		}
		Assert.Equal(0, await db.Sanctions.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task EnforceSanctionsOnceAndLeavesStaffAlone(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		long player = await AddUser(db, "Player", 1001);
		long staff = await AddUser(db, "Staff", 1002, StaffRoles.Admin);
		long first = await AddRule(db, RuleModes.Enforce, Document(RuleTriggers.SignIn, RuleActionKinds.Mute));
		long second = await AddRule(db, RuleModes.Enforce, Document(RuleTriggers.SignIn, RuleActionKinds.Mute));
		long kick = await AddRule(db, RuleModes.Enforce, Document(RuleTriggers.SignIn, RuleActionKinds.Kick));
		CompiledRule Mute(long id) => CompiledRule.Compile(id, 1, RuleModes.Enforce, Document(RuleTriggers.SignIn, RuleActionKinds.Mute));

		AutomatedRuleMatch muted = Assert.Single(await rules.Runner.ProcessAsync(SignIn(player), [Mute(first)]));
		Assert.Equal((RuleOutcomes.Enforced, RuleActionKinds.Mute), (muted.Outcome, muted.Actions));
		Sanction sanction = await db.Sanctions.AsNoTracking().SingleAsync();
		Assert.Equal((player, SanctionTypes.Mute), (sanction.UserID, sanction.Type));

		// already muted, and a kick finds the player offline
		Assert.Equal(RuleOutcomes.NothingToDo, Assert.Single(await rules.Runner.ProcessAsync(SignIn(player), [Mute(second)])).Outcome);
		Assert.Equal(RuleOutcomes.NothingToDo, Assert.Single(await rules.Runner.ProcessAsync(SignIn(player), [CompiledRule.Compile(kick, 1, RuleModes.Enforce, Document(RuleTriggers.SignIn, RuleActionKinds.Kick))])).Outcome);

		Assert.Equal(RuleOutcomes.StaffExempt, Assert.Single(await rules.Runner.ProcessAsync(SignIn(staff), [Mute(first)])).Outcome);
		Assert.Equal(1, await db.Sanctions.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARuleOverItsHourlyLimitFallsBackToFlagWithAnAuditRow(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe), breaker: 1);
		long one = await AddUser(db, "One", 1001);
		long two = await AddUser(db, "Two", 1002);
		RuleDocument document = Document(RuleTriggers.SignIn, RuleActionKinds.Mute);
		long id = await AddRule(db, RuleModes.Enforce, document);
		CompiledRule rule = CompiledRule.Compile(id, 1, RuleModes.Enforce, document);

		Assert.Equal(RuleOutcomes.Enforced, Assert.Single(await rules.Runner.ProcessAsync(SignIn(one), [rule])).Outcome);
		AutomatedRuleMatch tripped = Assert.Single(await rules.Runner.ProcessAsync(SignIn(two), [rule]));

		Assert.Equal((RuleModes.Flag, RuleOutcomes.Flagged, RuleReviewStates.Pending), (tripped.Mode, tripped.Outcome, tripped.ReviewState));
		Assert.Equal(RuleModes.Flag, (await db.AutomatedRules.AsNoTracking().SingleAsync(r => r.ID == id)).Mode);
		Assert.Equal(1, await db.AuditLog.CountAsync(e => e.Action == RuleAudit.Breaker && e.TargetID == id));
		Assert.Equal(1, await db.Sanctions.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task RaisedEventsRunTheLiveRulesOfTheirTrigger(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		long user = await AddUser(db, "Signing", 1001);
		long signIn = await AddRule(db, RuleModes.Watch, Document(RuleTriggers.SignIn, RuleActionKinds.Flag));
		long text = await AddRule(db, RuleModes.Watch, Document(RuleTriggers.TextBlocked, RuleActionKinds.Flag,
			new RuleQuery { Match = RuleGroupMatches.All, Rules = [new RuleQuery { Field = RuleEventFields.TextRecent, Operator = RuleOperators.GreaterThan, Value = JsonSerializer.SerializeToElement(1) }] }));

		rules.Runner.Start();
		var texts = new TextRuleSet(TextRuleSeeds.Terms().Select(TextChecks.Info), [], "test", events: new RuleTextEvents(rules.Events));
		rules.Events.Raise(SignIn(user));
		await rules.Events.DrainAsync(TimeSpan.FromSeconds(20));
		Assert.Equal(0, await db.AutomatedRuleMatches.CountAsync()); // no rule is live before the reload

		await rules.Engine.ReloadAsync(db);
		rules.Events.Raise(RuleEvent.Of(RuleTriggers.LobbyJoin, user));
		rules.Events.Raise(SignIn(0));
		rules.Events.Raise(SignIn(user));
		await rules.Events.DrainAsync(TimeSpan.FromSeconds(20));
		AutomatedRuleMatch signed = await db.AutomatedRuleMatches.AsNoTracking().SingleAsync();
		Assert.Equal((signIn, user), (signed.RuleID, signed.UserID));

		// the first blocked line stays under the rule's count, the second one reaches it
		Assert.NotNull(texts.ChatRefusal("you kkk", user));
		await rules.Events.DrainAsync(TimeSpan.FromSeconds(20));
		Assert.Equal(0, await db.AutomatedRuleMatches.CountAsync(m => m.RuleID == text));
		Assert.NotNull(texts.ChatRefusal("you kkk", user));
		await rules.Events.DrainAsync(TimeSpan.FromSeconds(20));
		AutomatedRuleMatch blocked = await db.AutomatedRuleMatches.AsNoTracking().SingleAsync(m => m.RuleID == text);
		Assert.Equal(2, JsonDocument.Parse(blocked.Facts).RootElement.GetProperty(RuleEventFields.TextRecent)[0].GetInt32());
		Assert.DoesNotContain("kkk", blocked.Facts);
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task APreviewWritesNothingAndASweepRecordsEveryPlayer(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		long[] users = [await AddUser(db, "One", 1001), await AddUser(db, "Two", 1002), await AddUser(db, "Three", 1003)];
		RuleDocument document = Document(RuleTriggers.Sweep, RuleActionKinds.Flag);
		long id = await AddRule(db, RuleModes.Flag, document);

		RulePreviewResult preview = await rules.Preview.RunAsync(document);
		Assert.Equal((3, 3, true, false), (preview.Scanned, preview.Matched, preview.Complete, preview.TimedOut));
		Assert.Equal(users, preview.Players.Select(p => p.UserID));
		Assert.Equal(0, await db.AutomatedRuleMatches.CountAsync());

		Assert.True((await rules.Sweeps.StartAsync(Staff, id)).Ok);
		await rules.Sweeps.WaitAsync(id, TimeSpan.FromSeconds(20));
		RuleSweepProgress sweep = rules.Sweeps.Get(id)!;
		Assert.Equal((RuleSweepStates.Completed, 3, 3, 3), (sweep.State, sweep.Total, sweep.Scanned, sweep.Matched));
		Assert.Equal(users, await db.AutomatedRuleMatches.AsNoTracking().OrderBy(m => m.UserID).Select(m => m.UserID).ToArrayAsync());
		Assert.Equal(1, await db.AuditLog.CountAsync(e => e.Action == RuleAudit.SweepStart && e.TargetID == id));
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ASweepStopsWhenItIsCancelledOrTheCopyLosesTheLease(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		await AddUser(db, "One", 1001);
		long id = await AddRule(db, RuleModes.Flag, Document(RuleTriggers.Sweep, RuleActionKinds.Flag));

		var gate = new TaskCompletionSource();
		rules.Sweeps.BeforeBatch = _ => gate.Task;
		Assert.True((await rules.Sweeps.StartAsync(Staff, id)).Ok);
		Assert.False((await rules.Sweeps.StartAsync(Staff, id)).Ok); // one sweep of a rule at a time
		Assert.True((await rules.Sweeps.CancelAsync(Staff, id)).Ok);
		gate.SetResult();
		await rules.Sweeps.WaitAsync(id, TimeSpan.FromSeconds(20));
		Assert.Equal((RuleSweepStates.Cancelled, 0), (rules.Sweeps.Get(id)!.State, rules.Sweeps.Get(id)!.Scanned));
		Assert.Equal(1, await db.AuditLog.CountAsync(e => e.Action == RuleAudit.SweepCancel && e.TargetID == id));

		bool serving = true;
		rules.Sweeps.Serving = () => serving;
		rules.Sweeps.BeforeBatch = _ => { serving = false; return Task.CompletedTask; };
		Assert.True((await rules.Sweeps.StartAsync(Staff, id)).Ok);
		await rules.Sweeps.WaitAsync(id, TimeSpan.FromSeconds(20));
		Assert.Equal(RuleSweepStates.Interrupted, rules.Sweeps.Get(id)!.State);
		Assert.False((await rules.Sweeps.StartAsync(Staff, id)).Ok); // only the copy that holds the lease sweeps
		Assert.Equal(0, await db.AutomatedRuleMatches.CountAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ARuleThatDoesNotCompileStaysOffAndTheOthersRun(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		RuleParts rules = ProbeServices.Rules(new ProbeFactory(probe));
		await AddRule(db, RuleModes.Watch, new RuleDocument());
		long good = await AddRule(db, RuleModes.Watch, Document(RuleTriggers.SignIn, RuleActionKinds.Flag));

		await rules.Engine.ReloadAsync(db);

		Assert.Equal(good, Assert.Single(rules.Engine.Current.Rules).RuleID);
	}
}
