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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GenOnlineService.Contracts;

public class FlagRow
{
	public string Key { get; set; } = String.Empty;

	public string Definition { get; set; } = "{}";

	// Archived fields leave the next revision and can be restored
	public DateTime? ArchivedAt { get; set; }

	// Moves on every change; If-Match compares it
	public int Version { get; set; } = 1;

	public string UpdatedBy { get; set; } = String.Empty;
	public DateTime UpdatedAt { get; set; } = DateTime.UnixEpoch;
}

// Immutable; the highest number is live
public class FlagRevision
{
	public int Number { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UnixEpoch;
	public string CreatedBy { get; set; } = String.Empty;
	public string? Comment { get; set; }

	public string Document { get; set; } = "{}";

	public int? RollbackOf { get; set; }
}

public class FlagRowConfiguration : IEntityTypeConfiguration<FlagRow>
{
	public void Configure(EntityTypeBuilder<FlagRow> builder)
	{
		builder.ToTable("flags");
		builder.HasKey(e => e.Key);
		builder.Property(e => e.Key).HasColumnName("key").HasMaxLength(GenOnlineService.Flags.FlagRules.MaximumKeyLength);
		builder.Property(e => e.Definition).HasColumnName("definition");
		builder.Property(e => e.ArchivedAt).HasColumnName("archived_at");
		builder.Property(e => e.Version).HasColumnName("version").IsConcurrencyToken();
		builder.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
		builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
	}
}

public class FlagRevisionConfiguration : IEntityTypeConfiguration<FlagRevision>
{
	public void Configure(EntityTypeBuilder<FlagRevision> builder)
	{
		builder.ToTable("flag_revisions");
		builder.HasKey(e => e.Number);
		builder.Property(e => e.Number).HasColumnName("number").ValueGeneratedNever();
		builder.Property(e => e.CreatedAt).HasColumnName("created_at");
		builder.Property(e => e.CreatedBy).HasColumnName("created_by").HasMaxLength(64);
		builder.Property(e => e.Comment).HasColumnName("comment").HasMaxLength(500);
		builder.Property(e => e.Document).HasColumnName("document");
		builder.Property(e => e.RollbackOf).HasColumnName("rollback_of");
	}
}

namespace GenOnlineService.Flags
{
	public static class FlagCodes
	{
		public const string Stale = "conflict.stale";
		public const string Exists = "flag.exists";
		public const string InUse = "flag.in_use";
		public const string NoChanges = "flag.no_changes";
	}

	// Keys service code reads; staff cannot archive them
	public static class ServiceFlags
	{
		private static readonly HashSet<string> s_used = new(StringComparer.Ordinal);

		public static IReadOnlyCollection<string> Used
		{
			get
			{
				lock (s_used)
				{
					return s_used.ToArray();
				}
			}
		}

		public static void Register(string key)
		{
			lock (s_used)
			{
				s_used.Add(key);
			}
		}

		internal static void Unregister(string key)
		{
			lock (s_used)
			{
				s_used.Remove(key);
			}
		}

		public static bool IsUsed(string key)
		{
			lock (s_used)
			{
				return s_used.Contains(key);
			}
		}
	}

	public sealed record DraftFlag(FlagDefinition Flag, bool Archived, int Version, string UpdatedBy, DateTime UpdatedAt);

	// before or after is null when the flag was added or removed
	public sealed record FlagChange
	{
		public string Key { get; init; } = String.Empty;
		public string Label { get; init; } = String.Empty;

		public string Change { get; init; } = String.Empty;

		public IReadOnlyList<string> Fields { get; init; } = [];

		public FlagDefinition? Before { get; init; }
		public FlagDefinition? After { get; init; }
	}

	// The flag column's application layer: validation, transactions and audit over FlagRepository; each call is one unit of work
	public sealed class FlagService
	{
		private readonly StaffRoleMap m_staffRoles;
		public const int MaximumCommentLength = 500;

		private static readonly JsonSerializerOptions s_json = RealtimeJson.Create();
		private static readonly ILogger s_seedLog = AppLog.For(typeof(FlagSeed));

		private readonly AuditRepository m_audit;
		private readonly IDbContextFactory<AppDbContext> m_dbFactory;
		private readonly FlagRepository m_flags;
		private readonly Catalog.CatalogSignals m_signals;

		public FlagService(IDbContextFactory<AppDbContext> dbFactory, StaffRoleMap staffRoles, AuditRepository audit, FlagRepository flags, Catalog.CatalogSignals signals)
		{
			m_staffRoles = staffRoles;
			m_audit = audit;
			m_signals = signals;
			m_dbFactory = dbFactory;
			m_flags = flags;
		}

		public static string Serialize(FlagDefinition flag) => JsonSerializer.Serialize(flag, s_json);

		public static FlagDefinition Deserialize(string json) => JsonSerializer.Deserialize<FlagDefinition>(json, s_json)!;

		public static DraftFlag ToDraft(FlagRow row) => new(Deserialize(row.Definition), row.ArchivedAt != null, row.Version, row.UpdatedBy, row.UpdatedAt);

		public static string ETagOf(int version) => "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";

		private async Task<List<DraftFlag>> ListDraft(AppDbContext db)
		{
			List<FlagRow> rows = await m_flags.RowsByKey(db);
			return rows.Select(ToDraft).ToList();
		}

		// the draft rows by key and the live revision, read in one unit of work
		public async Task<(List<FlagRow> Rows, FlagRevision? Current)> Draft()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			List<FlagRow> rows = await m_flags.RowsByKey(db);
			return (rows, await m_flags.Current(db));
		}

		// what publishing would turn into the next revision, beside the live one
		public async Task<(JsonObject Draft, FlagRevision? Current)> DraftDocument()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			FlagRevision? current = await m_flags.Current(db);
			return (DocumentOf(await m_flags.Rows(db)), current);
		}

		public async Task<DraftFlag?> GetDraft(string key)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			FlagRow? row = await m_flags.Get(db, key);
			return row == null ? null : ToDraft(row);
		}

		// One tag over the whole draft, so publish only goes ahead on the draft the caller reviewed
		public static string DraftETag(IEnumerable<FlagRow> rows)
		{
			var text = new StringBuilder();
			foreach (FlagRow row in rows.OrderBy(r => r.Key, StringComparer.Ordinal))
			{
				text.Append(row.Key).Append(':').Append(row.Version).Append(row.ArchivedAt == null ? '+' : '-').Append('\n');
			}
			return "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())), 0, 16).ToLowerInvariant() + "\"";
		}

		public async Task<(DraftFlag? Flag, Failure? Failure)> Create(FlagDefinition flag, Database.ModerationActor actor)
		{
			string? field = FlagRules.Check(m_staffRoles, flag);
			if (field != null)
			{
				return (null, Result.Invalid(field));
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			var row = new FlagRow { Key = flag.Key, Definition = Serialize(flag), Version = 1, UpdatedBy = actor.Name, UpdatedAt = DateTime.UtcNow };
			m_flags.Add(db, row);
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				return (null, Result.Fail(FlagCodes.Exists, new { flag.Key }));
			}
			db.ChangeTracker.Clear();
			await m_audit.AddAuditEntry(db, actor, FlagActions.Create, AuditTargetKinds.Flag, null, null, new { key = flag.Key, after = JsonNode.Parse(row.Definition) });
			await tx.CommitAsync();
			return (ToDraft(row), null);
		}

		public async Task<(DraftFlag? Flag, Failure? Failure)> Update(string key, FlagDefinition flag, int? expectedVersion, Database.ModerationActor actor)
		{
			if (flag.Key != key)
			{
				return (null, Result.Invalid("key"));
			}
			string? field = FlagRules.Check(m_staffRoles, flag);
			if (field != null)
			{
				return (null, Result.Invalid(field));
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await Change(db, key, expectedVersion, actor, FlagActions.Update, row =>
			{
				FlagDefinition before = Deserialize(row.Definition);
				if (before.Scope == FlagScopes.Service && flag.Scope != FlagScopes.Service && ServiceFlags.IsUsed(key))
				{
					return Result.Fail(FlagCodes.InUse, new { Key = key });
				}
				row.Definition = Serialize(flag);
				return null;
			});
		}

		public async Task<(DraftFlag? Flag, Failure? Failure)> Archive(string key, int? expectedVersion, Database.ModerationActor actor)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await Change(db, key, expectedVersion, actor, FlagActions.Archive, row =>
			{
				if (ServiceFlags.IsUsed(key))
				{
					return Result.Fail(FlagCodes.InUse, new { Key = key });
				}
				row.ArchivedAt ??= DateTime.UtcNow;
				return null;
			});
		}

		public async Task<(DraftFlag? Flag, Failure? Failure)> Restore(string key, int? expectedVersion, Database.ModerationActor actor)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await Change(db, key, expectedVersion, actor, FlagActions.Restore, row =>
			{
				row.ArchivedAt = null;
				return null;
			});
		}

		private async Task<(DraftFlag? Flag, Failure? Failure)> Change(AppDbContext db, string key, int? expectedVersion, Database.ModerationActor actor, string action, Func<FlagRow, Failure?> apply)
		{
			await using var tx = await db.Database.BeginTransactionAsync();
			FlagRow? row = await m_flags.GetTracked(db, key);
			if (row == null)
			{
				return (null, Result.NotFound("flag"));
			}
			if (expectedVersion != null && row.Version != expectedVersion)
			{
				return (null, Result.Fail(FlagCodes.Stale, new { Version = row.Version }));
			}

			string beforeDefinition = row.Definition;
			bool beforeArchived = row.ArchivedAt != null;
			Failure? failure = apply(row);
			if (failure != null)
			{
				return (null, failure);
			}

			row.Version++;
			row.UpdatedBy = actor.Name;
			row.UpdatedAt = DateTime.UtcNow;
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateConcurrencyException)
			{
				return (null, Result.Fail(FlagCodes.Stale, new { Version = (int?)null }));
			}
			db.ChangeTracker.Clear();

			await m_audit.AddAuditEntry(db, actor, action, AuditTargetKinds.Flag, null, null, new
			{
				key,
				before = JsonNode.Parse(beforeDefinition),
				after = JsonNode.Parse(row.Definition),
				archived_before = beforeArchived,
				archived_after = row.ArchivedAt != null
			});
			await tx.CommitAsync();
			return (ToDraft(row), null);
		}

		public async Task<FlagRevision?> Current()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_flags.Current(db);
		}

		public async Task<FlagRevision?> GetRevision(int number)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_flags.GetRevision(db, number);
		}

		public async Task<(List<FlagRevision> Page, int Total)> ListRevisions(int skip, int take)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			return await m_flags.RevisionPage(db, skip, take);
		}

		// tells every copy a new revision is live, once its unit of work has committed
		public async Task Announce(int revision)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await m_signals.ChangedAsync(db, Catalog.CatalogResources.Flags, revision);
		}

		public static JsonObject DocumentOf(IEnumerable<FlagRow> rows) => Flagd.ToDocument(rows.Where(r => r.ArchivedAt == null).Select(r => Deserialize(r.Definition)));

		public async Task<(FlagRevision? Revision, Failure? Failure)> Publish(string? comment, string? expectedDraftETag, Database.ModerationActor actor)
		{
			if (comment != null && comment.Length > MaximumCommentLength)
			{
				return (null, Result.Invalid("comment"));
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			List<FlagRow> rows = await m_flags.Rows(db);
			if (expectedDraftETag != null && expectedDraftETag != DraftETag(rows))
			{
				return (null, Result.Fail(FlagCodes.Stale, new { Version = (int?)null }));
			}

			JsonObject document = DocumentOf(rows);
			FlagRevision? current = await m_flags.Current(db);
			if (current != null && JsonNode.DeepEquals(JsonNode.Parse(current.Document), document))
			{
				return (null, Result.Fail(FlagCodes.NoChanges));
			}

			(FlagRevision? revision, Failure? failure) = await Insert(db, document, comment, null, current, actor, FlagActions.Publish);
			if (failure == null)
			{
				await tx.CommitAsync();
			}
			return (revision, failure);
		}

		// Publishes a document built by the caller as the next revision, for the system to add settings without touching the draft
		private Task<(FlagRevision? Revision, Failure? Failure)> PublishDocument(AppDbContext db, JsonObject document, string? comment, FlagRevision? current, Database.ModerationActor actor) => Insert(db, document, comment, null, current, actor, FlagActions.Publish);

		public async Task<(FlagRevision? Revision, Failure? Failure)> Rollback(int number, string? comment, Database.ModerationActor actor)
		{
			if (comment != null && comment.Length > MaximumCommentLength)
			{
				return (null, Result.Invalid("comment"));
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			FlagRevision? target = await m_flags.GetRevision(db, number);
			if (target == null)
			{
				return (null, Result.NotFound("revision"));
			}
			(List<FlagDefinition>? flags, Failure? read) = ReadDocument(JsonNode.Parse(target.Document));
			if (read != null)
			{
				return (null, read);
			}

			Failure? replaced = await ReplaceDraft(db, flags!, actor);
			if (replaced != null)
			{
				return (null, replaced);
			}

			FlagRevision? current = await m_flags.Current(db);
			(FlagRevision? revision, Failure? failure) = await Insert(db, Flagd.ToDocument(flags!), comment, number, current, actor, FlagActions.Rollback);
			if (failure == null)
			{
				await tx.CommitAsync();
			}
			return (revision, failure);
		}

		public async Task<(List<DraftFlag>? Draft, Failure? Failure)> Import(JsonNode? document, Database.ModerationActor actor)
		{
			(List<FlagDefinition>? flags, Failure? read) = ReadDocument(document);
			if (read != null)
			{
				return (null, read);
			}

			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			Failure? failure = await ReplaceDraft(db, flags!, actor);
			if (failure != null)
			{
				return (null, failure);
			}
			await m_audit.AddAuditEntry(db, actor, FlagActions.Import, AuditTargetKinds.Flag, null, null, new { keys = flags!.Select(f => f.Key).ToArray() });
			await tx.CommitAsync();
			return (await ListDraft(db), null);
		}

		public async Task<(List<DraftFlag>? Draft, Failure? Failure)> ResetDraft(Database.ModerationActor actor)
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			await using var tx = await db.Database.BeginTransactionAsync();
			FlagRevision? current = await m_flags.Current(db);
			List<FlagDefinition> flags = [];
			if (current != null)
			{
				(List<FlagDefinition>? read, Failure? failure) = ReadDocument(JsonNode.Parse(current.Document));
				if (failure != null)
				{
					return (null, failure);
				}
				flags = read!;
			}
			Failure? replaced = await ReplaceDraft(db, flags, actor);
			if (replaced != null)
			{
				return (null, replaced);
			}
			await m_audit.AddAuditEntry(db, actor, FlagActions.Reset, AuditTargetKinds.Flag, null, null, new { revision = current?.Number });
			await tx.CommitAsync();
			return (await ListDraft(db), null);
		}

		public (List<FlagDefinition>? Flags, Failure? Failure) ReadDocument(JsonNode? document)
		{
			if (document is not JsonObject root || root["flags"] is not JsonObject map)
			{
				return (null, Result.Invalid("flags"));
			}

			var flags = new List<FlagDefinition>();
			foreach ((string key, JsonNode? node) in map)
			{
				if (!FlagRules.IsValidKey(key))
				{
					return (null, Result.Invalid("flags." + key));
				}
				(FlagDefinition? flag, string? field) = Flagd.FromFlag(key, node);
				if (flag == null)
				{
					return (null, Result.Invalid(field!));
				}
				string? invalid = FlagRules.Check(m_staffRoles, flag);
				if (invalid != null)
				{
					return (null, Result.Invalid("flags." + key + "." + invalid));
				}
				flags.Add(flag);
			}
			return (flags, null);
		}

		// Fields in the list are written and restored, other fields are archived; a service flag in use cannot be archived
		private async Task<Failure?> ReplaceDraft(AppDbContext db, List<FlagDefinition> flags, Database.ModerationActor actor)
		{
			DateTime now = DateTime.UtcNow;
			Dictionary<string, FlagDefinition> wanted = flags.ToDictionary(f => f.Key, StringComparer.Ordinal);
			string? missing = ServiceFlags.Used.Where(k => !wanted.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
			if (missing != null)
			{
				return Result.Fail(FlagCodes.InUse, new { Key = missing });
			}

			List<FlagRow> rows = await m_flags.TrackedRows(db);
			foreach (FlagRow row in rows)
			{
				if (wanted.Remove(row.Key, out FlagDefinition? flag))
				{
					string definition = Serialize(flag);
					if (row.Definition != definition || row.ArchivedAt != null)
					{
						row.Definition = definition;
						row.ArchivedAt = null;
						Touch(row, actor, now);
					}
				}
				else if (row.ArchivedAt == null)
				{
					row.ArchivedAt = now;
					Touch(row, actor, now);
				}
			}
			foreach (FlagDefinition flag in wanted.Values)
			{
				m_flags.Add(db, new FlagRow { Key = flag.Key, Definition = Serialize(flag), Version = 1, UpdatedBy = actor.Name, UpdatedAt = now });
			}

			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateConcurrencyException)
			{
				return Result.Fail(FlagCodes.Stale, new { Version = (int?)null });
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
			return null;
		}

		// Adds the catalog settings a database lacks as one new revision of the live document plus those keys, and fills empty metadata of rows nobody edited in the draft only
		public async Task TopUpAsync()
		{
			await using AppDbContext db = await m_dbFactory.CreateDbContextAsync();
			var actor = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = FlagSeed.Actor, Source = ModerationSources.Cli };
			try
			{
				List<FlagDefinition> wanted = FlagSeed.FromGroupedConfig((JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!);
				await using var tx = await db.Database.BeginTransactionAsync();
				List<FlagRow> rows = await m_flags.TrackedRows(db);
				FlagRevision? live = await m_flags.Current(db);
				if (rows.Count == 0 && live == null)
				{
					return;
				}

				Dictionary<string, FlagRow> byKey = rows.ToDictionary(r => r.Key);
				DateTime now = DateTime.UtcNow;
				var added = new List<FlagDefinition>();
				var filled = new List<string>();
				foreach (FlagDefinition flag in wanted)
				{
					try
					{
						if (!byKey.TryGetValue(flag.Key, out FlagRow? row))
						{
							m_flags.Add(db, new FlagRow { Key = flag.Key, Definition = Serialize(flag), Version = 1, UpdatedBy = FlagSeed.Actor, UpdatedAt = now });
							added.Add(flag);
						}
						else if (row.UpdatedBy == FlagSeed.Actor && FlagSeed.Complete(m_staffRoles, (FlagDefinition?)Deserialize(row.Definition) ?? throw new JsonException("The stored flag definition is null"), flag) is FlagDefinition next)
						{
							row.Definition = Serialize(next);
							row.Version++;
							row.UpdatedAt = now;
							filled.Add(flag.Key);
						}
					}
					catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
					{
						s_seedLog.LogWarning(ex, "Topping up the flag {Key} was skipped", flag.Key);
					}
				}
				if (added.Count == 0 && filled.Count == 0)
				{
					return;
				}
				await db.SaveChangesAsync();

				// built from the live document, so unpublished draft changes stay unpublished
				FlagRevision? revision = null;
				if (added.Count > 0 && live != null && JsonNode.Parse(live.Document) is JsonObject document && document["flags"] is JsonObject map)
				{
					foreach (FlagDefinition flag in added.Where(f => !map.ContainsKey(f.Key)))
					{
						map[flag.Key] = Flagd.ToDocument([flag])["flags"]![flag.Key]!.DeepClone();
					}
					(revision, Failure? failure) = await PublishDocument(db, document, FlagSeed.TopUpComment, live, actor);
					if (failure != null)
					{
						return;
					}
				}
				await m_audit.AddAuditEntry(db, actor, FlagActions.Import, AuditTargetKinds.Flag, revision?.Number, FlagSeed.TopUpComment, new
				{
					top_up = true,
					revision = revision?.Number,
					added = added.Select(f => f.Key).Order(StringComparer.Ordinal).ToArray(),
					filled = filled.Order(StringComparer.Ordinal).ToArray()
				});
				await tx.CommitAsync();
				if (revision != null)
				{
					await m_signals.ChangedAsync(db, Catalog.CatalogResources.Flags, revision.Number);
				}
			}
			catch (Exception ex)
			{
				s_seedLog.LogWarning(ex, "Topping up the flags failed");
			}
			finally
			{
				db.ChangeTracker.Clear();
			}
		}

		// seeds the catalog as the first revision of an empty database
		public async Task SeedAsync()
		{
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				if (await m_flags.IsSeeded(db))
				{
					return;
				}
			}

			var actor = new Database.ModerationActor { Kind = AuditActorKinds.Cli, Name = FlagSeed.Actor, Source = ModerationSources.Cli };
			List<FlagDefinition> flags = FlagSeed.FromGroupedConfig((JsonObject)JsonNode.Parse(FlagSeed.ServiceConfig)!);
			JsonObject document = Flagd.ToDocument(flags);
			try
			{
				(_, Failure? failure) = await Import(document, actor);
				if (failure == null)
				{
					(_, failure) = await Publish(FlagSeed.Comment, null, actor);
				}
				if (failure != null)
				{
					s_seedLog.LogError("Seeding the flags failed: {Code}", failure.Value.Code);
				}
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another copy seeded at the same moment
			}
		}

		private static void Touch(FlagRow row, Database.ModerationActor actor, DateTime now)
		{
			row.Version++;
			row.UpdatedBy = actor.Name;
			row.UpdatedAt = now;
		}

		private async Task<(FlagRevision? Revision, Failure? Failure)> Insert(AppDbContext db, JsonObject document, string? comment, int? rollbackOf, FlagRevision? current, Database.ModerationActor actor, string action)
		{
			var revision = new FlagRevision
			{
				Number = (current?.Number ?? 0) + 1,
				CreatedAt = DateTime.UtcNow,
				CreatedBy = actor.Name,
				Comment = String.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
				Document = document.ToJsonString(),
				RollbackOf = rollbackOf
			};
			m_flags.AddRevision(db, revision);
			try
			{
				await db.SaveChangesAsync();
			}
			catch (DbUpdateException ex) when (DbHelpers.IsUniqueViolation(ex))
			{
				// another publish took this number first
				return (null, Result.Fail(FlagCodes.Stale, new { Version = (int?)null }));
			}
			finally
			{
				db.ChangeTracker.Clear();
			}

			List<FlagChange> changes = Diff(current == null ? null : JsonNode.Parse(current.Document), document);
			await m_audit.AddAuditEntry(db, actor, action, AuditTargetKinds.FlagRevision, revision.Number, revision.Comment, new
			{
				rollback_of = rollbackOf,
				changes = changes.Select(c => new { c.Key, c.Change, c.Fields }).ToArray()
			});
			return (revision, null);
		}

		public static List<FlagChange> Diff(JsonNode? before, JsonNode? after)
		{
			Dictionary<string, FlagDefinition> old = Definitions(before);
			Dictionary<string, FlagDefinition> now = Definitions(after);
			var changes = new List<FlagChange>();
			foreach (string key in old.Keys.Union(now.Keys).OrderBy(k => k, StringComparer.Ordinal))
			{
				old.TryGetValue(key, out FlagDefinition? a);
				now.TryGetValue(key, out FlagDefinition? b);
				if (a == null)
				{
					changes.Add(new FlagChange { Key = key, Label = b!.Label, Change = "added", After = b });
				}
				else if (b == null)
				{
					changes.Add(new FlagChange { Key = key, Label = a.Label, Change = "removed", Before = a });
				}
				else
				{
					string[] fields = ChangedFields(a, b);
					if (fields.Length > 0)
					{
						changes.Add(new FlagChange { Key = key, Label = b.Label, Change = "changed", Fields = fields, Before = a, After = b });
					}
				}
			}
			return changes;
		}

		private static Dictionary<string, FlagDefinition> Definitions(JsonNode? document)
		{
			var result = new Dictionary<string, FlagDefinition>(StringComparer.Ordinal);
			if (document?["flags"] is JsonObject map)
			{
				foreach ((string key, JsonNode? node) in map)
				{
					(FlagDefinition? flag, _) = Flagd.FromFlag(key, node);
					if (flag != null)
					{
						result[key] = flag;
					}
				}
			}
			return result;
		}

		private static string[] ChangedFields(FlagDefinition a, FlagDefinition b)
		{
			JsonObject left = (JsonObject)JsonNode.Parse(Serialize(a))!;
			JsonObject right = (JsonObject)JsonNode.Parse(Serialize(b))!;
			return left.Select(p => p.Key).Union(right.Select(p => p.Key))
				.Where(name => !JsonNode.DeepEquals(left[name], right[name]))
				.OrderBy(name => name, StringComparer.Ordinal)
				.ToArray();
		}
	}

	public static class FlagActions
	{
		public const string Create = "flag_create";
		public const string Update = "flag_update";
		public const string Archive = "flag_archive";
		public const string Restore = "flag_restore";
		public const string Publish = "flags_publish";
		public const string Rollback = "flags_rollback";
		public const string Import = "flags_import";
		public const string Reset = "flags_reset";
	}
}
