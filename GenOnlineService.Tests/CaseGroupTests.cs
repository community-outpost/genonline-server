using GenOnlineService.Portal.Client;
using Xunit;

namespace GenOnlineService.Tests;

public class CaseGroupTests
{
	private static readonly DateTime s_at = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

	private static PortalCaseSignal Device(long id, string reason, int minutes) => new() { Kind = "devices", Id = id, Reason = reason, At = s_at.AddMinutes(minutes) };

	[Fact]
	public void RepeatedSignalsOfOneKindAndTextShareARowInTheOrderTheyCame()
	{
		PortalCaseSignal[] signals =
		[
			Device(9, "Logged in with potentially spoofed HWID 0/1", 30),
			new() { Kind = "eac", Id = 4, EacKind = "integrity_violation", At = s_at.AddMinutes(20) },
			Device(8, "Logged in with potentially spoofed HWID 0/1", 10),
			Device(7, "Logged in with another HWID", 5),
			Device(6, "Logged in with potentially spoofed HWID 0/1", 0)
		];

		IReadOnlyList<PortalCaseGroup> groups = PortalCaseGroups.Of(signals);

		Assert.Equal([[9L, 8, 6], [4], [7]], groups.Select(g => g.Signals.Select(s => s.Id).ToArray()));
		Assert.Equal(s_at, groups[0].FirstAt);
		Assert.Equal(s_at.AddMinutes(30), groups[0].LastAt);
		// every signal stays in exactly one row, so ticking every row decides the same ids as before
		Assert.Equal(signals.Select(s => s.Id).Order(), groups.SelectMany(g => g.Signals).Select(s => s.Id).Order());
	}

	[Fact]
	public void ReportsAndAntiCheatFindingsKeepARowEachEvenWithTheSameText()
	{
		PortalCaseSignal[] signals =
		[
			new() { Kind = PortalCaseKinds.Report, Id = 1, Reason = "cheater" },
			new() { Kind = PortalCaseKinds.Report, Id = 2, Reason = "cheater" },
			new() { Kind = "eac", Id = 1, EacKind = "integrity_violation" },
			new() { Kind = "eac", Id = 2, EacKind = "integrity_violation" },
			new() { Kind = "epic", Id = 1 },
			new() { Kind = "epic", Id = 2 }
		];

		Assert.Equal(6, PortalCaseGroups.Of(signals).Count);
	}

	[Fact]
	public void RuleHitsGroupByRuleAndVersion()
	{
		PortalCaseSignal[] signals =
		[
			new() { Kind = PortalCaseKinds.RuleMatch, Id = 1, RuleId = 5, RuleVersion = 2 },
			new() { Kind = PortalCaseKinds.RuleMatch, Id = 2, RuleId = 5, RuleVersion = 2 },
			new() { Kind = PortalCaseKinds.RuleMatch, Id = 3, RuleId = 5, RuleVersion = 3 }
		];

		Assert.Equal([2, 1], PortalCaseGroups.Of(signals).Select(g => g.Signals.Count));
	}

	[Fact]
	public void UnrecognizedModulesGroupByTheMatchTheyWereReportedIn()
	{
		PortalCaseSignal[] signals =
		[
			new() { Kind = "modules", Id = 1, MatchId = 10, ModuleName = "a.dll" },
			new() { Kind = "modules", Id = 2, MatchId = 10, ModuleName = "b.dll" },
			new() { Kind = "modules", Id = 3, MatchId = 11, ModuleName = "a.dll" }
		];

		Assert.Equal([[1L, 2], [3]], PortalCaseGroups.Of(signals).Select(g => g.Signals.Select(s => s.Id).ToArray()));
	}
}
