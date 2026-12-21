using System.Text.Json;
using GenOnlineService.Portal.Client;
using GenOnlineService.Rest;
using GenOnlineService.TextRules;
using Xunit;
using GenOnlineService.Contracts;

namespace GenOnlineService.Tests;

public class PortalTextDecisionsTests
{
	// The portal reads the view the host sends and sends back a table the host accepts unchanged
	[Fact]
	public void TheDecisionTableRoundTripsThroughThePortal()
	{
		string sent = JsonSerializer.Serialize(new TextDecisionTableView(), RealtimeJson.Create());
		PortalTextDecisions read = JsonSerializer.Deserialize<PortalTextDecisions>(sent, PortalJson.Options)!;
		Assert.Equal(TextWordClasses.All, read.Classes);
		Assert.Equal(TextOutcomes.Block, read.Table.Kinds[TextKinds.LobbyName].Cells[TextWordClasses.BlockWords]);

		string back = JsonSerializer.Serialize(read.Table, PortalJson.Options);
		(TextDecisionTable? table, string? error) = TextDecisionTable.Parse(back);
		Assert.Null(error);
		Assert.Equal(TextDecisionTable.Serialize(TextDecisionTable.Defaults), TextDecisionTable.Serialize(table!));
	}
}
