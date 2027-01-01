using GenOnlineService.Contracts;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests;

// What a connected player hears when staff change their roles or the roles themselves, and that a refused change does and sends nothing
[Collection(AdminAreaCollection.Name)]
public class RoleChangeProbeTests
{
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task AGrantedRoleReachesItsPlayerAndARefusedOneChangesNothing(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser owner, Dictionary<string, string> csrf, long player) = await Staffed(probe);
		await BroadcastNoticeProbeTests.Told(async sent =>
		{
			PageResponse refused = await owner.SendJson("PUT", $"/api/v1/players/{player}/roles/owner", new { }, csrf);
			Assert.Equal((403, RestCodes.RoleRank), (refused.Status, AdminArea.ErrorOf(refused)));
			Assert.Equal(400, (await owner.SendJson("PUT", $"/api/v1/players/{player}/roles/nonsense", new { }, csrf)).Status);
			Assert.Equal(404, (await owner.SendJson("PUT", "/api/v1/players/99999999/roles/admin", new { }, csrf)).Status);
			Assert.Equal(404, (await owner.SendJson("DELETE", $"/api/v1/players/{player}/roles/admin", new { }, csrf)).Status);
			Assert.Empty(Mine(sent, player));
			Assert.Empty(await RolesOf(probe, player));

			PageResponse granted = await owner.SendJson("PUT", $"/api/v1/players/{player}/roles/admin", new { }, csrf);
			Assert.Equal(200, granted.Status);
			Assert.Equal("admin", JsonDocument.Parse(granted.Body).RootElement.GetProperty("roles")[0].GetString());
			Assert.Equal([nameof(IRealtimeClient.FeaturesUpdate), nameof(IRealtimeClient.PermissionsUpdate), nameof(IRealtimeClient.GroupCreate)], Mine(sent, player));
			Assert.True(ProbeServices.StaffRoleMap.HasPermission(player, Permissions.RolesManage));

			sent.Clear();
			Assert.Equal(200, (await owner.SendJson("PUT", $"/api/v1/players/{player}/roles/admin", new { }, csrf)).Status);
			Assert.Empty(sent);

			Assert.Equal(204, (await owner.SendJson("DELETE", $"/api/v1/players/{player}/roles/admin", new { }, csrf)).Status);
			Assert.Equal([nameof(IRealtimeClient.FeaturesUpdate), nameof(IRealtimeClient.PermissionsUpdate), nameof(IRealtimeClient.GroupRemoved)], Mine(sent, player));
			Assert.False(ProbeServices.StaffRoleMap.HasPermission(player, Permissions.RolesManage));
		}, player);

		await using AppDbContext db = probe.Open();
		Assert.Equal([ModerationActions.RoleGrant, ModerationActions.RoleRevoke],
			await db.AuditLog.AsNoTracking().Where(e => e.TargetID == player && e.ActorKind == AuditActorKinds.User).OrderBy(e => e.ID).Select(e => e.Action).ToListAsync());
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ACustomRoleIsMadeRecolouredHeldAndDeleted(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser owner, Dictionary<string, string> csrf, long player) = await Staffed(probe);
		await BroadcastNoticeProbeTests.Told(async sent =>
		{
			var wanted = new { name = "Helper", display_name = "Helper", position = 150, permissions = new[] { Permissions.ServerStats } };
			PageResponse made = await owner.SendJson("POST", "/api/v1/roles", wanted, csrf);
			Assert.Equal(201, made.Status);
			Assert.Equal("helper", JsonDocument.Parse(made.Body).RootElement.GetProperty("name").GetString());
			Assert.NotEqual(201, (await owner.SendJson("POST", "/api/v1/roles", wanted, csrf)).Status);
			Assert.Empty(sent);

			Assert.Equal(200, (await owner.Patch("/api/v1/roles/helper", new { color = "#112233" }, csrf)).Status);
			Assert.Equal([nameof(IRealtimeClient.BadgesUpdate)], Mine(sent, player));
			sent.Clear();
			Assert.Equal(200, (await owner.Patch("/api/v1/roles/helper", new { color = "#112233" }, csrf)).Status);
			Assert.Empty(sent);

			Assert.Equal(200, (await owner.SendJson("PUT", $"/api/v1/players/{player}/roles/helper", new { }, csrf)).Status);
			Assert.Equal([nameof(IRealtimeClient.PermissionsUpdate)], Mine(sent, player));
			JsonElement members = JsonDocument.Parse((await owner.Get("/api/v1/roles/helper/members")).Body).RootElement;
			Assert.Equal((1, player, "Target"), (members.GetProperty("total").GetInt32(), members.GetProperty("members")[0].GetProperty("user_id").GetInt64(), members.GetProperty("members")[0].GetProperty("name").GetString()));
			JsonElement listed = JsonDocument.Parse((await owner.Get("/api/v1/roles")).Body).RootElement.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "helper");
			Assert.Equal((1, true, "#112233"), (listed.GetProperty("member_count").GetInt32(), listed.GetProperty("manageable").GetBoolean(), listed.GetProperty("color").GetString()));

			sent.Clear();
			Assert.Equal(204, (await owner.SendJson("DELETE", "/api/v1/roles/helper", new { }, csrf)).Status);
			Assert.Equal([nameof(IRealtimeClient.PermissionsUpdate), nameof(IRealtimeClient.BadgesUpdate)], Mine(sent, player));
			Assert.Empty(await RolesOf(probe, player));
			Assert.Equal(404, (await owner.Get("/api/v1/roles/helper/members")).Status);
		}, player);
	}

	// The route that replaces every role takes tokens only, so this goes to the service
	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public async Task ReplacingTheRolesKeepsThoseOfASignInProviderAndIsRefusedWhole(string provider)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		(AdminBrowser owner, _, long player) = await Staffed(probe);
		RoleService roles = owner.Services.GetRequiredService<RoleService>();
		await using (AppDbContext db = probe.Open())
		{
			long founder = await db.Users.Where(u => u.Email == "founder@example.org").Select(u => u.ID).SingleAsync();
			Database.ModerationActor actor = SanctionActions.ApiActorOf(founder);
			db.UserRoles.Add(new UserRole { UserID = player, Role = "caster", Source = "upstream:probe", GrantedBy = "probe", GrantedAt = DateTime.UtcNow });
			await db.SaveChangesAsync();

			Assert.Equal(["admin", "caster"], (await roles.SetAsync(actor, player, ["admin"])).Data!.Roles);
			Assert.Equal(["caster", "moderator"], (await roles.SetAsync(actor, player, ["moderator"])).Data!.Roles);

			Assert.Equal(RestCodes.RoleRank, (await roles.SetAsync(actor, player, ["admin", "owner"])).Code);
			Assert.Equal(["caster", "moderator"], (await roles.RolesOfAsync(player)).Data!.Roles);
			Assert.Equal(RestCodes.RoleUpstream, (await roles.RevokeAsync(actor, player, "caster")).Code);
			Assert.Equal(ErrorCodes.NotFound, (await roles.SetAsync(actor, 99_999_999, [])).Code);
			Assert.Equal(["caster"], (await roles.SetAsync(actor, player, [])).Data!.Roles);
		}
	}

	private static List<string> Mine(List<(string Group, string Method, object? Event)> sent, long player) =>
		sent.Where(s => s.Group == RealtimeGroups.UserGame(player)).Select(s => s.Method).ToList();

	private static async Task<List<string>> RolesOf(ProbeDatabase probe, long player)
	{
		await using AppDbContext db = probe.Open();
		return await db.UserRoles.AsNoTracking().Where(r => r.UserID == player).Select(r => r.Role).ToListAsync();
	}

	private static async Task<(AdminBrowser Owner, Dictionary<string, string> Csrf, long Player)> Staffed(ProbeDatabase probe)
	{
		var target = new AdminBrowser(probe);
		await target.SignUp("Target", "target@example.org");
		var owner = new AdminBrowser(probe);
		await owner.SignUp("Founder", "founder@example.org");
		await AdminArea.Grant(probe, "founder@example.org", StaffRoles.Owner);
		await using AppDbContext db = probe.Open();
		await ProbeServices.RoleRows.EnsureSeedAsync(db, DateTime.UtcNow);
		await ProbeServices.Roles.RunAsync(db);
		return (owner, await owner.Csrf(), await db.Users.Where(u => u.Email == "target@example.org").Select(u => u.ID).SingleAsync());
	}
}
