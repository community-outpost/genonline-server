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

using GenOnlineService;
using GenOnlineService.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text.Json;
using System.Text.Json.Serialization;

// A behaviour staff sanction for, with the reason the player reads and the ladder of outcomes for repeat offences.
// A disabled offence is no longer offered but still counts in the history of the players it was given to.
public class SanctionOffence
{
	public Int64 ID { get; set; }
	public string Code { get; set; } = String.Empty;
	public string Title { get; set; } = String.Empty;
	public string PlayerText { get; set; } = String.Empty;

	// The steps as JSON, read through Database.Offences.LadderOf
	public string Ladder { get; set; } = "[]";

	public int LookbackDays { get; set; }
	public int Position { get; set; }
	public bool Enabled { get; set; } = true;
}

public class SanctionOffenceConfiguration : IEntityTypeConfiguration<SanctionOffence>
{
	public void Configure(EntityTypeBuilder<SanctionOffence> builder)
	{
		builder.ToTable("sanction_offences");

		builder.HasKey(e => e.ID);
		builder.HasIndex(e => e.Code).IsUnique().HasDatabaseName("ux_sanction_offences_code");

		builder.Property(e => e.ID).HasColumnName("id").ValueGeneratedOnAdd();
		builder.Property(e => e.Code).HasColumnName("code").HasMaxLength(Database.Offences.CodeMaxLength);
		builder.Property(e => e.Title).HasColumnName("title").HasMaxLength(Database.Offences.TitleMaxLength);
		builder.Property(e => e.PlayerText).HasColumnName("player_text").HasMaxLength(ModerationManager.MaximumReasonLength);
		builder.Property(e => e.Ladder).HasColumnName("ladder");
		builder.Property(e => e.LookbackDays).HasColumnName("lookback_days");
		builder.Property(e => e.Position).HasColumnName("position");
		builder.Property(e => e.Enabled).HasColumnName("enabled");
	}
}

// One outcome of a ladder: a kick, a warning, a mute for a duration, or a ban for a duration or for good
public sealed record OffenceStep
{
	public SanctionType Type { get; init; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public long? DurationS { get; init; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? Permanent { get; init; }

	// The same outcome as a sanction of this type and duration, where a ban without a duration is permanent
	public bool Matches(SanctionType type, long? durationS) => Type == type && Type switch
	{
		SanctionType.Kick or SanctionType.Warn => true,
		SanctionType.Ban when Permanent == true => durationS == null,
		_ => durationS == DurationS
	};
}

// The history behind a suggestion: Count earlier offences inside the lookback lead to the step at Step
public readonly record struct OffenceSuggestion(int Step, int Count);

// The staff choice of an offence that a new sanction carries into its row and its audit details
public sealed record OffenceChoice(Int64 OffenceID, object Details);

namespace Database
{
	public static class Offences
	{
		public static Task<Dictionary<Int64, string>> TitlesByID(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.SanctionOffences.AsNoTracking().ToDictionaryAsync(o => o.ID, o => o.Title, cancellationToken);

		public static Task<SanctionOffence?> GetEnabled(AppDbContext db, Int64 offenceID) => db.SanctionOffences.AsNoTracking().FirstOrDefaultAsync(o => o.ID == offenceID && o.Enabled);

		public const int CodeMaxLength = 32;
		public const int TitleMaxLength = 64;
		public const int MaxSteps = 10;
		public const int MaxLookbackDays = 730;

		private static readonly JsonSerializerOptions s_json = ApiResults.Json;

		public static IReadOnlyList<OffenceStep> LadderOf(SanctionOffence offence) =>
			JsonSerializer.Deserialize<List<OffenceStep>>(offence.Ladder, s_json) ?? [];

		public static string LadderText(IReadOnlyList<OffenceStep> ladder) => JsonSerializer.Serialize(ladder, s_json);

		// The step is the number of earlier sanctions for the offence created inside the lookback, leaving out what no longer
		// stands: a lift other than an escalation, which is no overturn, and an appeal that lifted or shortened it. A deleted
		// sanction has no row. A ban that replaces a counted mute is the same offence once. Past the last step the last step repeats.
		public static OffenceSuggestion Suggest(int steps, int lookbackDays, Int64 offenceID, IEnumerable<(Sanction Sanction, string? AppealStatus)> history, DateTime now)
		{
			DateTime since = now.AddDays(-lookbackDays);
			List<Sanction> standing = history.Where(h => h.Sanction.OffenceID == offenceID
					&& h.Sanction.CreatedAt >= since
					&& h.Sanction.CreatedAt <= now
					&& (h.Sanction.LiftedAt == null || h.Sanction.LiftReason == Moderation.EscalatedLiftReason)
					&& h.AppealStatus is not (AppealStatuses.Lifted or AppealStatuses.Shortened))
				.Select(h => h.Sanction)
				.ToList();
			HashSet<Int64> counted = standing.Select(s => s.ID).ToHashSet();
			int count = standing.Count(s => s.ReplacesID is not Int64 replaced || !counted.Contains(replaced));
			return new OffenceSuggestion(Math.Min(count, steps - 1), count);
		}

		public static async Task<OffenceSuggestion> SuggestAsync(AppDbContext db, SanctionOffence offence, Int64 userID, DateTime now, CancellationToken cancellationToken = default)
		{
			DateTime since = now.AddDays(-offence.LookbackDays);
			var rows = await db.Sanctions.AsNoTracking()
				.Where(s => s.UserID == userID && s.OffenceID == offence.ID && s.CreatedAt >= since)
				.Select(s => new { Sanction = s, Appeal = db.Appeals.Where(a => a.SanctionID == s.ID).Select(a => a.Status).FirstOrDefault() })
				.ToListAsync(cancellationToken);
			return Suggest(LadderOf(offence).Count, offence.LookbackDays, offence.ID, rows.Select(r => (r.Sanction, (string?)r.Appeal)), now);
		}

		public static Task<List<SanctionOffence>> ListAsync(AppDbContext db, CancellationToken cancellationToken = default) =>
			db.SanctionOffences.AsNoTracking().OrderBy(o => o.Position).ThenBy(o => o.ID).ToListAsync(cancellationToken);
	}
}
