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

using GenOnlineService.Names;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;

// All timestamps are UTC: timestamptz refuses anything but Utc on write.
// Unspecified values are assumed to already be UTC, which is how the service has always used them.
public sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
	public UtcDateTimeConverter()
		: base(v => ToUtc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
	{
	}

	private static DateTime ToUtc(DateTime value)
	{
		return value.Kind switch
		{
			DateTimeKind.Utc => value,
			DateTimeKind.Local => value.ToUniversalTime(),
			_ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
		};
	}
}

public static class DbHelpers
{
	public static bool IsUniqueViolation(Exception? ex)
	{
		for (Exception? current = ex; current != null; current = current.InnerException)
		{
			if (current is PostgresException pgEx && pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
			{
				return true;
			}
		}

		return false;
	}

	// The database ended this transaction to break a deadlock; running it again from the start is safe
	public static bool IsDeadlock(Exception? ex)
	{
		for (Exception? current = ex; current != null; current = current.InnerException)
		{
			if (current is PostgresException pgEx && pgEx.SqlState == PostgresErrorCodes.DeadlockDetected)
			{
				return true;
			}
		}

		return false;
	}
}

// The model of the PostgreSQL database; PostgresAppDbContext in Database.Providers.cs adds the column types.
// Every model change needs a migration.
public abstract partial class AppDbContext : DbContext
{
	public DbSet<User> Users => Set<User>();
	public DbSet<UserUsernameHistory> UserUsernameHistory => Set<UserUsernameHistory>();
	public DbSet<NameReservation> NameReservations => Set<NameReservation>();
	public DbSet<UserIdentity> Identities => Set<UserIdentity>();
	public DbSet<UserRecoveryCode> UserRecoveryCodes => Set<UserRecoveryCode>();
	public DbSet<UserPasskey> UserPasskeys => Set<UserPasskey>();
	public DbSet<UserAgreement> UserAgreements => Set<UserAgreement>();
	public DbSet<ApplicationSetting> ApplicationSettings => Set<ApplicationSetting>();
	public DbSet<Client> Clients => Set<Client>();
	public DbSet<ClientBuild> ClientBuilds => Set<ClientBuild>();

	public DbSet<FlagRow> Flags => Set<FlagRow>();
	public DbSet<FlagRevision> FlagRevisions => Set<FlagRevision>();

	public DbSet<UserRole> UserRoles => Set<UserRole>();
	public DbSet<DiscordBotLink> DiscordBotLinks => Set<DiscordBotLink>();
	public DbSet<StoredRole> StoredRoles => Set<StoredRole>();
	public DbSet<StoredRolePermission> StoredRolePermissions => Set<StoredRolePermission>();
	public DbSet<Sanction> Sanctions => Set<Sanction>();
	public DbSet<SanctionOffence> SanctionOffences => Set<SanctionOffence>();
	public DbSet<SanctionTarget> SanctionTargets => Set<SanctionTarget>();
	public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
	public DbSet<SanctionEvidence> SanctionEvidence => Set<SanctionEvidence>();
	public DbSet<Appeal> Appeals => Set<Appeal>();
	public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();
	public DbSet<PlayerNote> PlayerNotes => Set<PlayerNote>();
	public DbSet<StaffNotice> StaffNotices => Set<StaffNotice>();
	public DbSet<PlayerWatch> PlayerWatches => Set<PlayerWatch>();
	public DbSet<GenOnlineService.Identity.ErasedAccount> ErasedAccounts => Set<GenOnlineService.Identity.ErasedAccount>();
	public DbSet<GenOnlineService.Identity.IdentifierHash> IdentifierHashes => Set<GenOnlineService.Identity.IdentifierHash>();

	public DbSet<Friendship> Friendships => Set<Friendship>();
	public DbSet<FriendRequest> FriendRequests => Set<FriendRequest>();
	public DbSet<UserBlock> Blocks => Set<UserBlock>();

	public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
	public DbSet<ChatReadMarker> ChatReadMarkers => Set<ChatReadMarker>();
	public DbSet<PlayerReport> PlayerReports => Set<PlayerReport>();
	public DbSet<ChatGroup> ChatGroups => Set<ChatGroup>();
	public DbSet<ChatGroupMember> ChatGroupMembers => Set<ChatGroupMember>();
	public DbSet<ChatGroupRole> ChatGroupRoles => Set<ChatGroupRole>();
	public DbSet<ChatGroupInvite> ChatGroupInvites => Set<ChatGroupInvite>();

	public DbSet<ConnectionReport> ConnectionReports => Set<ConnectionReport>();
	public DbSet<MatchEvent> MatchEvents => Set<MatchEvent>();
	public DbSet<ActivityRollup> ActivityRollups => Set<ActivityRollup>();
	public DbSet<FactionDay> FactionDays => Set<FactionDay>();
	public DbSet<FeedbackReport> FeedbackReports => Set<FeedbackReport>();
	public DbSet<LobbyIdCounter> LobbyIdCounters => Set<LobbyIdCounter>();
	public DbSet<MatchIdWorker> MatchIdWorkers => Set<MatchIdWorker>();
	public DbSet<RealtimeLease> RealtimeLeases => Set<RealtimeLease>();
	public DbSet<GameSessionRow> GameSessions => Set<GameSessionRow>();

	public DbSet<PlayerRating> PlayerRatings => Set<PlayerRating>();
	public DbSet<PlayerStat> PlayerStats => Set<PlayerStat>();
	public DbSet<PlayerGeneralStat> PlayerGeneralStats => Set<PlayerGeneralStat>();
	public DbSet<PlayerGameStat> PlayerGameStats => Set<PlayerGameStat>();
	public DbSet<PlayerPreference> PlayerPreferences => Set<PlayerPreference>();
	public DbSet<PlayerNetwork> PlayerNetwork => Set<PlayerNetwork>();
	public DbSet<Device> Devices => Set<Device>();
	public DbSet<Machine> Machines => Set<Machine>();
	public DbSet<MachineAddress> MachineAddresses => Set<MachineAddress>();
	public DbSet<SessionEvent> SessionEvents => Set<SessionEvent>();

	public DbSet<Match> Matches => Set<Match>();
	public DbSet<MatchPlayer> MatchPlayers => Set<MatchPlayer>();
	public DbSet<MatchPublication> MatchPublications => Set<MatchPublication>();
	public DbSet<LeaderboardEntry> LeaderboardEntries => Set<LeaderboardEntry>();

	public DbSet<AnticheatModuleReport> AnticheatModuleReports => Set<AnticheatModuleReport>();
	public DbSet<AnticheatProbeReport> AnticheatProbeReports => Set<AnticheatProbeReport>();
	public DbSet<AnticheatIllegalRequest> AnticheatIllegalRequests => Set<AnticheatIllegalRequest>();
	public DbSet<AnticheatEacFinding> AnticheatEacFindings => Set<AnticheatEacFinding>();
	public DbSet<AnticheatEacWitness> AnticheatEacWitnesses => Set<AnticheatEacWitness>();
	public DbSet<CaseMedia> CaseMedia => Set<CaseMedia>();

	public DbSet<ServiceAccount> ServiceAccounts => Set<ServiceAccount>();
	public DbSet<ServiceAccountPermission> ServiceAccountPermissions => Set<ServiceAccountPermission>();
	public DbSet<ServiceAccountMember> ServiceAccountMembers => Set<ServiceAccountMember>();
	public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

	public DbSet<GenOnlineService.TextRules.TextRuleTerm> TextRuleTerms => Set<GenOnlineService.TextRules.TextRuleTerm>();
	public DbSet<GenOnlineService.TextRules.TextRuleException> TextRuleExceptions => Set<GenOnlineService.TextRules.TextRuleException>();

	public DbSet<GenOnlineService.Rules.AutomatedRule> AutomatedRules => Set<GenOnlineService.Rules.AutomatedRule>();
	public DbSet<GenOnlineService.Rules.AutomatedRuleVersion> AutomatedRuleVersions => Set<GenOnlineService.Rules.AutomatedRuleVersion>();
	public DbSet<GenOnlineService.Rules.AutomatedRuleMatch> AutomatedRuleMatches => Set<GenOnlineService.Rules.AutomatedRuleMatch>();

	public DbSet<GenOnlineService.Identity.DataProtectionKeyRow> DataProtectionKeys => Set<GenOnlineService.Identity.DataProtectionKeyRow>();

	// Non-generic so the derived contexts can pass their own DbContextOptions<TDerived>
	protected AppDbContext(DbContextOptions options)
		: base(options)
	{
	}

	public override int SaveChanges(bool acceptAllChangesOnSuccess)
	{
		WriteNameKeys();
		return base.SaveChanges(acceptAllChangesOnSuccess);
	}

	public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
	{
		WriteNameKeys();
		return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
	}

	// A new user or a changed name gets its key here, so sign-up, rename and upstream copy never write a stale one
	private void WriteNameKeys()
	{
		foreach (EntityEntry<User> entry in ChangeTracker.Entries<User>())
		{
			if (entry.State == EntityState.Added || entry.State == EntityState.Modified && entry.Property(u => u.Username).IsModified)
			{
				entry.Entity.NameKey = NameKey.Of(entry.Entity.Username);
			}
		}
		foreach (EntityEntry<NameReservation> entry in ChangeTracker.Entries<NameReservation>())
		{
			if (entry.State == EntityState.Added || entry.State == EntityState.Modified && entry.Property(r => r.Name).IsModified)
			{
				entry.Entity.NameKey = NameKey.Of(entry.Entity.Name);
			}
		}
	}

	protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
	{
		base.ConfigureConventions(configurationBuilder);

		configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

		// Unsigned types are never stored; each widens to the next signed type.
		configurationBuilder.Properties<ulong>().HaveConversion<long>();
		configurationBuilder.Properties<uint>().HaveConversion<long>();
		configurationBuilder.Properties<ushort>().HaveConversion<int>();
	}

	protected static void ConfigureJsonColumns(ModelBuilder modelBuilder, Action<PropertyBuilder> configure)
	{
		configure(modelBuilder.Entity<PlayerStat>().Property(e => e.Stats));
		configure(modelBuilder.Entity<MatchPlayer>().Property(e => e.Details));
		configure(modelBuilder.Entity<MatchEvent>().Property(e => e.Details));
		configure(modelBuilder.Entity<AuditLogEntry>().Property(e => e.Details));
		configure(modelBuilder.Entity<SanctionOffence>().Property(e => e.Ladder));
		configure(modelBuilder.Entity<ApplicationSetting>().Property(e => e.Value));
		configure(modelBuilder.Entity<PlayerReport>().Property(e => e.Evidence));
		configure(modelBuilder.Entity<FlagRow>().Property(e => e.Definition));
		configure(modelBuilder.Entity<FlagRevision>().Property(e => e.Document));
		configure(modelBuilder.Entity<GenOnlineService.Rules.AutomatedRuleVersion>().Property(e => e.Document));
		configure(modelBuilder.Entity<GenOnlineService.Rules.AutomatedRuleMatch>().Property(e => e.Facts));
		ConfigurePlaylistJson(modelBuilder, configure);
		ConfigureChannelJson(modelBuilder, configure);
		ConfigureBroadcastJson(modelBuilder, configure);
	}

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		// Fluent configuration here
		base.OnModelCreating(modelBuilder);

		modelBuilder.ApplyConfiguration(new UserConfiguration());
		modelBuilder.ApplyConfiguration(new UserUsernameHistoryConfiguration());
		modelBuilder.ApplyConfiguration(new NameReservationConfiguration());
		modelBuilder.ApplyConfiguration(new UserIdentityConfiguration());
		modelBuilder.ApplyConfiguration(new UserRecoveryCodeConfiguration());
		modelBuilder.ApplyConfiguration(new UserPasskeyConfiguration());
		modelBuilder.ApplyConfiguration(new UserAgreementConfiguration());
		modelBuilder.ApplyConfiguration(new ApplicationSettingConfiguration());
		modelBuilder.ApplyConfiguration(new ClientConfiguration());
		modelBuilder.ApplyConfiguration(new ClientBuildConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Identity.DataProtectionKeyConfiguration());
		modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
		modelBuilder.ApplyConfiguration(new StoredRoleConfiguration());
		modelBuilder.ApplyConfiguration(new StoredRolePermissionConfiguration());
		modelBuilder.ApplyConfiguration(new SanctionConfiguration());
		modelBuilder.ApplyConfiguration(new SanctionOffenceConfiguration());
		modelBuilder.ApplyConfiguration(new SanctionTargetConfiguration());
		modelBuilder.ApplyConfiguration(new DiscordBotLinkConfiguration());
		modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
		modelBuilder.ApplyConfiguration(new SanctionEvidenceConfiguration());
		modelBuilder.ApplyConfiguration(new AppealConfiguration());
		modelBuilder.ApplyConfiguration(new ModerationCaseConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerNoteConfiguration());
		modelBuilder.ApplyConfiguration(new StaffNoticeConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerWatchConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Identity.ErasedAccountConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Identity.IdentifierHashConfiguration());
		modelBuilder.ApplyConfiguration(new FriendshipConfiguration());
		modelBuilder.ApplyConfiguration(new FriendRequestConfiguration());
		modelBuilder.ApplyConfiguration(new UserBlockConfiguration());
		modelBuilder.ApplyConfiguration(new ChatMessageConfiguration());
		modelBuilder.ApplyConfiguration(new ChatReadMarkerConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerReportConfiguration());
		modelBuilder.ApplyConfiguration(new ChatGroupConfiguration());
		modelBuilder.ApplyConfiguration(new ChatGroupMemberConfiguration());
		modelBuilder.ApplyConfiguration(new ChatGroupRoleConfiguration());
		modelBuilder.ApplyConfiguration(new ChatGroupInviteConfiguration());
		modelBuilder.ApplyConfiguration(new ConnectionReportConfiguration());
		modelBuilder.ApplyConfiguration(new MatchEventConfiguration());
		modelBuilder.ApplyConfiguration(new ActivityRollupConfiguration());
		modelBuilder.ApplyConfiguration(new FactionDayConfiguration());
		modelBuilder.ApplyConfiguration(new FeedbackReportConfiguration());
		modelBuilder.ApplyConfiguration(new LobbyIdCounterConfiguration());
		modelBuilder.ApplyConfiguration(new MatchIdWorkerConfiguration());
		modelBuilder.ApplyConfiguration(new RealtimeLeaseConfiguration());
		modelBuilder.ApplyConfiguration(new GameSessionRowConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerRatingConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerStatConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerGeneralStatConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerGameStatConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerPreferenceConfiguration());
		modelBuilder.ApplyConfiguration(new PlayerNetworkConfiguration());
		modelBuilder.ApplyConfiguration(new DeviceConfiguration());
		modelBuilder.ApplyConfiguration(new MachineConfiguration());
		modelBuilder.ApplyConfiguration(new MachineAddressConfiguration());
		modelBuilder.ApplyConfiguration(new SessionEventConfiguration());
		modelBuilder.ApplyConfiguration(new MatchConfiguration());
		modelBuilder.ApplyConfiguration(new MatchPlayerConfiguration());
		modelBuilder.ApplyConfiguration(new MatchPublicationConfiguration());
		modelBuilder.ApplyConfiguration(new LeaderboardEntryConfiguration());
		modelBuilder.ApplyConfiguration(new AnticheatModuleReportConfiguration());
		modelBuilder.ApplyConfiguration(new AnticheatProbeReportConfiguration());
		modelBuilder.ApplyConfiguration(new AnticheatIllegalRequestConfiguration());
		modelBuilder.ApplyConfiguration(new AnticheatEacFindingConfiguration());
		modelBuilder.ApplyConfiguration(new AnticheatEacWitnessConfiguration());
		modelBuilder.ApplyConfiguration(new CaseMediaConfiguration());
		modelBuilder.ApplyConfiguration(new ServiceAccountConfiguration());
		modelBuilder.ApplyConfiguration(new ServiceAccountPermissionConfiguration());
		modelBuilder.ApplyConfiguration(new ServiceAccountMemberConfiguration());
		modelBuilder.ApplyConfiguration(new ApiTokenConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.TextRules.TextRuleTermConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.TextRules.TextRuleExceptionConfiguration());
		modelBuilder.ApplyConfiguration(new FlagRowConfiguration());
		modelBuilder.ApplyConfiguration(new FlagRevisionConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Rules.AutomatedRuleConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Rules.AutomatedRuleVersionConfiguration());
		modelBuilder.ApplyConfiguration(new GenOnlineService.Rules.AutomatedRuleMatchConfiguration());
		ConfigurePlaylists(modelBuilder);
		ConfigureChannels(modelBuilder);
		ConfigureBroadcasts(modelBuilder);
		OpenIddictModel.Configure(modelBuilder);
	}
}

// Each catalog area (Catalog/*) implements its own hooks in its own file
public abstract partial class AppDbContext
{
	partial void ConfigurePlaylists(ModelBuilder modelBuilder);
	partial void ConfigureChannels(ModelBuilder modelBuilder);
	partial void ConfigureBroadcasts(ModelBuilder modelBuilder);
	static partial void ConfigurePlaylistJson(ModelBuilder modelBuilder, Action<PropertyBuilder> configure);
	static partial void ConfigureChannelJson(ModelBuilder modelBuilder, Action<PropertyBuilder> configure);
	static partial void ConfigureBroadcastJson(ModelBuilder modelBuilder, Action<PropertyBuilder> configure);
}
