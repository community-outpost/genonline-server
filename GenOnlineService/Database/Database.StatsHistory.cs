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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

// The live counts of a game over one interval: sums over the readings for the average, and the highest reading. Players and
// lobbies are shared by both games. The same readings are kept per 5 minutes, hour and UTC day.
public class ActivityRollup
{
	public string Game { get; set; } = ClientGames.ZeroHour;
	public int IntervalSeconds { get; set; }
	public DateTime StartedAt { get; set; } = DateTime.UnixEpoch;
	public int Readings { get; set; }
	public long PlayersSum { get; set; }
	public int PlayersPeak { get; set; }
	public long LobbiesSum { get; set; }
	public int LobbiesPeak { get; set; }
	public long InMatchSum { get; set; }
	public int InMatchPeak { get; set; }
	public long InQueueSum { get; set; }
	public int InQueuePeak { get; set; }
}

public class ActivityRollupConfiguration : IEntityTypeConfiguration<ActivityRollup>
{
	public void Configure(EntityTypeBuilder<ActivityRollup> builder)
	{
		builder.ToTable("activity_rollups");
		builder.HasKey(e => new { e.Game, e.IntervalSeconds, e.StartedAt });
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(e => e.IntervalSeconds).HasColumnName("interval_seconds").ValueGeneratedNever();
		builder.Property(e => e.StartedAt).HasColumnName("started_at");
		builder.Property(e => e.Readings).HasColumnName("readings");
		builder.Property(e => e.PlayersSum).HasColumnName("players_sum");
		builder.Property(e => e.PlayersPeak).HasColumnName("players_peak");
		builder.Property(e => e.LobbiesSum).HasColumnName("lobbies_sum");
		builder.Property(e => e.LobbiesPeak).HasColumnName("lobbies_peak");
		builder.Property(e => e.InMatchSum).HasColumnName("in_match_sum");
		builder.Property(e => e.InMatchPeak).HasColumnName("in_match_peak");
		builder.Property(e => e.InQueueSum).HasColumnName("in_queue_sum");
		builder.Property(e => e.InQueuePeak).HasColumnName("in_queue_peak");
	}
}

public sealed record ActivityReading(string Game, int Players, int Lobbies, int InMatch, int InQueue);

// Matches and wins of one army on one finished UTC day; a stored day holds every army, the ones nobody played too
public class FactionDay
{
	public string Game { get; set; } = ClientGames.ZeroHour;
	public DateOnly Day { get; set; }
	public int Side { get; set; }
	public int Matches { get; set; }
	public int Wins { get; set; }
}

public class FactionDayConfiguration : IEntityTypeConfiguration<FactionDay>
{
	public void Configure(EntityTypeBuilder<FactionDay> builder)
	{
		builder.ToTable("faction_days");
		builder.HasKey(e => new { e.Game, e.Day, e.Side });
		builder.Property(e => e.Game).HasColumnName("game").HasMaxLength(16);
		builder.Property(e => e.Day).HasColumnName("day");
		builder.Property(e => e.Side).HasColumnName("side").ValueGeneratedNever();
		builder.Property(e => e.Matches).HasColumnName("matches");
		builder.Property(e => e.Wins).HasColumnName("wins");
	}
}

public sealed record ActivityPoint
{
	public DateTime At { get; init; }
	public int Players { get; init; }
	public int PlayersPeak { get; init; }
	public int Lobbies { get; init; }
	public int LobbiesPeak { get; init; }
	public int PlayersInMatch { get; init; }
	public int PlayersInMatchPeak { get; init; }
	public int PlayersInQueue { get; init; }
	public int PlayersInQueuePeak { get; init; }
}
