using GenOnlineService.Api;
using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GenOnlineService.Tests;

// What a sanction does beyond its row: the audit row, who may still connect or chat, and what the player is told, in which order
[Collection(AdminAreaCollection.Name)]
public class SanctionEffectTests
{
	private sealed class OneContextFactory(ProbeDatabase probe) : IDbContextFactory<AppDbContext>
	{
		public AppDbContext CreateDbContext() => probe.Open();
	}

	private static Func<string, Task<Failure?>> Granting(params string[] permissions) =>
		permission => Task.FromResult<Failure?>(permissions.Contains(permission) ? null : Result.Forbidden(permission));

	private static readonly Func<string, Task<Failure?>> s_all = Granting(Permissions.ModerationKick, Permissions.ModerationWarn, Permissions.ModerationMute, Permissions.ModerationBan);

	private static CreateSanctionRequest Request(SanctionType type, long? durationS = null, string? reason = "spam") => new() { Type = type, DurationS = durationS, Reason = reason };

	private sealed record Scene(IDbContextFactory<AppDbContext> Factory, AppDbContext Db, long Moderator, long Player, AccessControl Access, List<(string Group, string Method, object? Event)> Sent)
	{
		public Task<Result<CreateSanctionResponse>> Create(CreateSanctionRequest request, Func<string, Task<Failure?>>? permissions = null, long? by = null, long? target = null) =>
			ProbeServices.Sanctions(Factory).CreateAsync(by ?? Moderator, target ?? Player, request, permissions ?? s_all);

		public Task<Result<Empty>> Lift(long sanctionID) => ProbeServices.Sanctions(Factory).LiftAsync(Moderator, sanctionID, "enough", s_all);

		public Task<Result<Empty>> Edit(long sanctionID, EditSanctionRequest request) => ProbeServices.Sanctions(Factory).EditAsync(SanctionActions.ApiActorOf(Moderator), sanctionID, request, s_all);

		public Task<Result<CreateSanctionResponse>> Escalate(long sanctionID, EscalateSanctionRequest request) =>
			ProbeServices.Sanctions(Factory).EscalateAsync(SanctionActions.ApiActorOf(Moderator), sanctionID, request, s_all);

		public Task<List<string>> Audited() => Db.AuditLog.AsNoTracking().OrderBy(e => e.ID).Select(e => e.Action).ToListAsync();

		public List<ModerationAction> Told()
		{
			Assert.All(Sent, s => Assert.Equal((RealtimeGroups.User(Player), nameof(IRealtimeClient.ModerationNotice)), (s.Group, s.Method)));
			return Sent.Select(s => Assert.IsType<ModerationNoticeEvent>(s.Event).Action).ToList();
		}
	}

	private static async Task Play(string provider, Func<Scene, Task> act)
	{
		await using ProbeDatabase? probe = await ProbeDatabase.Create(provider);
		if (probe == null) return;
		await using AppDbContext db = probe.Open();
		long moderator = await LiveControlsRoomProbeTests.AddUser(db, "Warden", 3101, StaffRoles.Moderator);
		long player = await LiveControlsRoomProbeTests.AddUser(db, "Flooder", 3102);
		await ProbeServices.Roles.RunAsync(db);
		List<(string, string, object?)> sent = new();
		AccessControl before = AccessControl.Shared;
		var access = new AccessControl(new SessionRevocation(null, GameSessions.Shared), GameSessions.Shared, ProbeServices.UserRows, new SessionRegistry());
		AccessControl.Shared = access;
		RealtimeOut.Initialize(new LiveControlsRoomProbeTests.RecordingHub(sent));
		try
		{
			// the first reload only seeds
			await access.Reload(db);
			await act(new Scene(new OneContextFactory(probe), db, moderator, player, access, sent));
		}
		finally
		{
			AccessControl.Shared = before;
			RealtimeOut.Initialize(null!);
		}
	}

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public Task ABanHoldsAtOnceAndALiftEndsIt(string provider) => Play(provider, async scene =>
	{
		Result<CreateSanctionResponse> ban = await scene.Create(Request(SanctionType.Ban));

		Assert.True(ban.Ok, ban.Code);
		Assert.Equal(new PlayBan("spam", null), scene.Access.GetPlayBan(scene.Player));

		Assert.True((await scene.Lift(ban.Data!.SanctionId)).Ok);
		Assert.Null(scene.Access.GetPlayBan(scene.Player));
		Assert.Equal([ModerationActions.Ban, ModerationActions.Unban], await scene.Audited());
		// a connection hears of a ban as it closes, and nobody is connected here
		Assert.Empty(scene.Sent);
	});

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public Task AMuteReachesTheLobbyViewAndThePlayerAtEachStep(string provider) => Play(provider, async scene =>
	{
		Result<CreateSanctionResponse> mute = await scene.Create(Request(SanctionType.Mute, 3600));
		Assert.True(mute.Ok, mute.Code);
		DateTime first = Assert.NotNull(scene.Access.GetMute(scene.Player));

		Assert.True((await scene.Edit(mute.Data!.SanctionId, new EditSanctionRequest { ExpiresAt = DateTime.UtcNow.AddHours(5), ChangeReason = "kept going" })).Ok);
		Assert.True(scene.Access.GetMute(scene.Player) > first);

		Assert.True((await scene.Lift(mute.Data.SanctionId)).Ok);
		Assert.Null(scene.Access.GetMute(scene.Player));
		Assert.Equal([ModerationAction.Mute, ModerationAction.Mute, ModerationAction.Unmute], scene.Told());
		Assert.Equal([ModerationActions.Mute, ModerationActions.SanctionEdit, ModerationActions.Unmute], await scene.Audited());
	});

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public Task LiftingOneOfTwoMutesDoesNotUnmute(string provider) => Play(provider, async scene =>
	{
		long shorter = (await scene.Create(Request(SanctionType.Mute, 3600))).Data!.SanctionId;
		Assert.True((await scene.Create(Request(SanctionType.Mute, 7200))).Ok);

		Assert.True((await scene.Lift(shorter)).Ok);

		Assert.NotNull(scene.Access.GetMute(scene.Player));
		Assert.Equal([ModerationAction.Mute, ModerationAction.Mute], scene.Told());
	});

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public Task AnEscalatedMuteBecomesABanAtOnce(string provider) => Play(provider, async scene =>
	{
		long mute = (await scene.Create(Request(SanctionType.Mute, 3600))).Data!.SanctionId;

		Result<CreateSanctionResponse> ban = await scene.Escalate(mute, new EscalateSanctionRequest { Permanent = true, Reason = "worse", ChangeReason = "went on" });

		Assert.True(ban.Ok, ban.Code);
		Assert.Null(scene.Access.GetMute(scene.Player));
		Assert.Equal(new PlayBan("worse", null), scene.Access.GetPlayBan(scene.Player));
		Assert.Equal([ModerationAction.Mute], scene.Told());
		Assert.Equal([ModerationActions.Mute, ModerationActions.SanctionEscalate], await scene.Audited());
	});

	[ProbeTheory]
	[MemberData(nameof(ProbeDatabase.Providers), MemberType = typeof(ProbeDatabase))]
	public Task ARefusedSanctionStoresAuditsAndSendsNothing(string provider) => Play(provider, async scene =>
	{
		foreach (SanctionType type in new[] { SanctionType.Kick, SanctionType.Warn, SanctionType.Mute, SanctionType.Ban })
		{
			CreateSanctionRequest request = Request(type, type == SanctionType.Mute ? 3600 : null);
			Assert.Equal(ErrorCodes.Forbidden, (await scene.Create(request, Granting())).Code);
			Assert.Equal(ErrorCodes.ModerationTargetOutranks, (await scene.Create(request, by: scene.Player, target: scene.Moderator)).Code);
			Assert.Equal(ErrorCodes.InvalidArgument, (await scene.Create(request, target: scene.Moderator)).Code);
			Assert.Equal(ErrorCodes.NotFound, (await scene.Create(request, target: scene.Player + 1000)).Code);
		}
		Assert.Equal(ErrorCodes.InvalidArgument, (await scene.Create(Request(SanctionType.Mute, 90))).Code);
		Assert.Equal(ErrorCodes.InvalidArgument, (await scene.Create(Request(SanctionType.Ban, reason: " "))).Code);
		// nobody is connected, so a kick has nobody to reach
		Assert.Equal(ErrorCodes.ModerationTargetOffline, (await scene.Create(Request(SanctionType.Kick))).Code);

		Assert.False(await scene.Db.Sanctions.AnyAsync());
		Assert.Empty(await scene.Audited());
		Assert.Empty(scene.Sent);
		Assert.Null(scene.Access.GetPlayBan(scene.Player));
		Assert.Null(scene.Access.GetMute(scene.Player));
	});
}
